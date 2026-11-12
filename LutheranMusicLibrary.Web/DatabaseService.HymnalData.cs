using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

// Three admin imports for hymnal data, all previewed before anything is written:
//  1. Cross-reference from the LCMS Commission on Worship's 2022 Lutheran Hymn Index
//     (import-data/hymn_crossref_lcms_index_2022.csv): adds missing hymnal numbers (including ELH, CW'21, CWS, CW'93,
//     LBW, WOV) to text_hymnal_numbers and the index's key Scripture text to scripture_refs. Never changes or removes
//     an existing number; only fills hymnals where the text has none yet, and never adds a number that is already on
//     another text (that is usually a sibling translation of the same hymn).
//  2. Number fixes: hymnal numbers that sit on the wrong text (two different texts that share a tune).
//  3. TLH index corrections (import-data/tlh_index_corrections.csv): a review list; confirmed hymn dates can be
//     applied to texts.year, everything else is edited by hand.

public class CrossrefPlanRow
{
    public string IndexTitle { get; set; } = "";
    public int TextId { get; set; }
    public string DbTitle { get; set; } = "";
    public string Status { get; set; } = "";              // matcher status
    public List<(string Code, string Number)> AddNumbers { get; set; } = new();
    public string AddScripture { get; set; } = "";
}

public class CrossrefPreview
{
    public bool FileFound { get; set; }
    public string FilePath { get; set; } = "";
    public string? SchemaProblem { get; set; }
    public List<CrossrefPlanRow> Rows { get; set; } = new();
    public List<string> NewHymnals { get; set; } = new();
    public int NumbersToAdd => Rows.Sum(r => r.AddNumbers.Count);
    public int ScriptureToAdd => Rows.Count(r => r.AddScripture.Length > 0);
}

public class NumberFix
{
    public string Title { get; set; } = "";
    public string Code { get; set; } = "";
    public string Number { get; set; } = "";
    public string Reason { get; set; } = "";
    public List<int> TextIds { get; set; } = new();   // texts with this title that carry the wrong number
}

public class CorrectionRow
{
    public string TlhNumber { get; set; } = "";
    public string Title { get; set; } = "";
    public string Field { get; set; } = "";
    public string CurrentValue { get; set; } = "";
    public string CorrectedValue { get; set; } = "";
    public string Confidence { get; set; } = "";
    public string Source { get; set; } = "";
    public string Note { get; set; } = "";
    public int TextId { get; set; }
    public string DbTitle { get; set; } = "";
    public int DbYear { get; set; }
    public int NewYear { get; set; }                  // > 0 when the correction can be applied to texts.year
}

public partial class DatabaseService
{
    // Hymnals the LCMS index adds, with the codes tried when looking for an existing row.
    private static readonly (string Col, string[] Codes, string Name, int Year)[] IndexHymnals =
    {
        ("LSB", new[] { "LSB" }, "Lutheran Service Book", 2006),
        ("TLH", new[] { "TLH" }, "The Lutheran Hymnal", 1941),
        ("LW", new[] { "LW" }, "Lutheran Worship", 1982),
        ("HS98", new[] { "HS98", "HS'98", "HS" }, "Hymnal Supplement 98", 1998),
        ("ELH", new[] { "ELH" }, "Evangelical Lutheran Hymnary", 1996),
        ("CW21", new[] { "CW21", "CW'21", "CW2021" }, "Christian Worship: Hymnal", 2021),
        ("CWS", new[] { "CWS" }, "Christian Worship: Supplement", 2008),
        ("CW93", new[] { "CW93", "CW'93", "CW1993" }, "Christian Worship", 1993),
        ("LBW", new[] { "LBW" }, "Lutheran Book of Worship", 1978),
        ("WOV", new[] { "WOV" }, "With One Voice", 1995),
    };

    private record ColInfo(string Name, bool NotNull, bool HasDefault, bool Pk);

    private static List<ColInfo> ColumnsOf(SqliteConnection conn, string table)
    {
        var list = new List<ColInfo>();
        var c = conn.CreateCommand();
        c.CommandText = $"PRAGMA table_info(\"{table}\")";
        using var r = c.ExecuteReader();
        while (r.Read())
            list.Add(new ColInfo(r.GetString(1), r.GetInt32(3) == 1, !r.IsDBNull(4), r.GetInt32(5) > 0));
        return list;
    }

    // Required columns (NOT NULL, no default, not the key) that the insert would leave empty.
    private static List<string> MissingRequired(List<ColInfo> cols, params string[] supplied)
        => cols.Where(c => c.NotNull && !c.HasDefault && !c.Pk && !supplied.Contains(c.Name, StringComparer.OrdinalIgnoreCase))
               .Select(c => c.Name).ToList();

    private static List<string> NumbersIn(string? s)
    {
        var list = new List<string>();
        foreach (Match m in Regex.Matches(s ?? "", @"(\d+)(?:\s*-\s*(\d+))?"))
        {
            list.Add(m.Groups[1].Value);
            if (m.Groups[2].Success && int.TryParse(m.Groups[1].Value, out var a) && int.TryParse(m.Groups[2].Value, out var b) && b > a && b - a < 5)
                for (int i = a + 1; i <= b; i++) list.Add(i.ToString());
        }
        return list;
    }

    // hymnal code (upper) -> id, for the codes in IndexHymnals; missing ones are listed.
    private static Dictionary<string, int> IndexHymnalIds(SqliteConnection conn, List<string> missing)
    {
        var have = new Dictionary<string, int>();
        var c = conn.CreateCommand();
        c.CommandText = "SELECT id, UPPER(code) FROM hymnals";
        using (var r = c.ExecuteReader())
            while (r.Read()) if (!r.IsDBNull(1)) have[r.GetString(1)] = r.GetInt32(0);
        var ids = new Dictionary<string, int>();
        foreach (var h in IndexHymnals)
        {
            var hit = h.Codes.FirstOrDefault(code => have.ContainsKey(code.ToUpperInvariant()));
            if (hit != null) ids[h.Col] = have[hit.ToUpperInvariant()];
            else missing.Add(h.Col);
        }
        return ids;
    }

    public CrossrefPreview PreviewCrossref(string path)
    {
        var p = new CrossrefPreview { FilePath = path, FileFound = File.Exists(path) };
        if (!p.FileFound) return p;
        using var conn = GetConnection();

        var problems = new List<string>();
        var thnMissing = MissingRequired(ColumnsOf(conn, "text_hymnal_numbers"), "text_id", "hymnal_id", "number");
        if (thnMissing.Count > 0) problems.Add("text_hymnal_numbers needs values for: " + string.Join(", ", thnMissing));
        var srCols = ColumnsOf(conn, "scripture_refs");
        var srMissing = MissingRequired(srCols, "entity_type", "entity_id", "reference", "source");
        if (srMissing.Count > 0) problems.Add("scripture_refs needs values for: " + string.Join(", ", srMissing) + " (Scripture will be skipped)");
        var hyMissing = MissingRequired(ColumnsOf(conn, "hymnals"), "code", "name", "year");
        if (hyMissing.Count > 0) problems.Add("hymnals needs values for: " + string.Join(", ", hyMissing));
        if (problems.Count > 0) p.SchemaProblem = string.Join(". ", problems);

        var newHymnals = new List<string>();
        var hymnalIds = IndexHymnalIds(conn, newHymnals);
        p.NewHymnals = newHymnals;

        // What each text already has: (text_id, hymnal_id) pairs and scripture references.
        // Also which numbers exist anywhere: in hymnals you already track, a number that is already on some text is
        // left alone (it usually sits on a sibling translation of the same hymn), so only truly missing numbers are added.
        var hasNumber = new HashSet<(int, int)>();
        var numberInUse = new HashSet<(int, string)>();
        var hc = conn.CreateCommand();
        hc.CommandText = "SELECT text_id, hymnal_id, CAST(number AS TEXT) FROM text_hymnal_numbers";
        using (var r = hc.ExecuteReader())
            while (r.Read())
            {
                if (r.IsDBNull(0) || r.IsDBNull(1)) continue;
                hasNumber.Add((r.GetInt32(0), r.GetInt32(1)));
                if (!r.IsDBNull(2)) foreach (var n in NumbersIn(r.GetString(2))) numberInUse.Add((r.GetInt32(1), n));
            }
        var hasRef = new HashSet<(int, string)>();
        var sc = conn.CreateCommand();
        sc.CommandText = "SELECT entity_id, reference FROM scripture_refs WHERE entity_type = 'text'";
        using (var r = sc.ExecuteReader()) while (r.Read()) if (!r.IsDBNull(0) && !r.IsDBNull(1)) hasRef.Add((r.GetInt32(0), NormRef(r.GetString(1))));

        var matcher = new HymnMatcher(conn);
        foreach (var row in ReadCsv(path))
        {
            var title = Csv(row, "index_title");
            (string Code, string Number)? primary = null;
            var others = new List<(string, string)>();
            foreach (var col in new[] { "LSB", "TLH", "LW", "HS98" })
                foreach (var n in NumbersIn(Csv(row, col)))
                {
                    if (primary == null) primary = (col, n); else others.Add((col, n));
                }
            var m = primary == null ? matcher.Match(0, title, "", "", "", others)
                                    : matcher.Match(0, title, "", primary.Value.Code, primary.Value.Number, others);
            var plan = new CrossrefPlanRow { IndexTitle = title, TextId = m.TextId, DbTitle = m.DbTitle, Status = m.Status };
            if (m.Status is "tlh" or "title" or "tlhauthor")
            {
                foreach (var h in IndexHymnals)
                {
                    var nums = NumbersIn(Csv(row, h.Col));
                    if (nums.Count == 0) continue;
                    // only fill a hymnal the text has no number in yet (a new hymnal row counts as empty)
                    var tracked = hymnalIds.TryGetValue(h.Col, out var hid);
                    var key = tracked ? hid : -Array.FindIndex(IndexHymnals, x => x.Col == h.Col) - 1;   // new hymnals get a placeholder id
                    // One number per hymn per hymnal (the table allows only one): skip if the text already has one,
                    // including one planned earlier in this run from another index line.
                    if (hasNumber.Contains((m.TextId, key))) continue;
                    var fresh = nums.FirstOrDefault(n => !numberInUse.Contains((key, n)));
                    if (fresh == null) continue;
                    plan.AddNumbers.Add((h.Col, fresh));
                    numberInUse.Add((key, fresh));
                    hasNumber.Add((m.TextId, key));
                }
                var refText = Csv(row, "scripture").Trim();
                if (refText.Length > 0 && srMissing.Count == 0 && hasRef.Add((m.TextId, NormRef(refText))))
                    plan.AddScripture = refText;
            }
            p.Rows.Add(plan);
        }
        return p;
    }

    private static string NormRef(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9:]", "");

    public (int Numbers, int Scripture, int Hymnals) RunCrossref(string path)
    {
        var preview = PreviewCrossref(path);
        if (preview.SchemaProblem != null && preview.SchemaProblem.Contains("text_hymnal_numbers needs"))
            throw new InvalidOperationException(preview.SchemaProblem);
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();

        // add the hymnals that don't exist yet
        int hymnalsAdded = 0;
        var hyCols = ColumnsOf(conn, "hymnals").Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var col in preview.NewHymnals)
        {
            var h = IndexHymnals.First(x => x.Col == col);
            var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = hyCols.Contains("year")
                ? "INSERT INTO hymnals (code, name, year) VALUES ($c, $n, $y)"
                : "INSERT INTO hymnals (code, name) VALUES ($c, $n)";
            ins.Parameters.AddWithValue("$c", h.Codes[0]);
            ins.Parameters.AddWithValue("$n", h.Name);
            ins.Parameters.AddWithValue("$y", h.Year);
            ins.ExecuteNonQuery();
            hymnalsAdded++;
        }
        var ids = new Dictionary<string, int>();
        var idc = conn.CreateCommand();
        idc.Transaction = tx;
        idc.CommandText = "SELECT id, UPPER(code) FROM hymnals";
        using (var r = idc.ExecuteReader())
            while (r.Read())
                foreach (var h in IndexHymnals)
                    if (!r.IsDBNull(1) && h.Codes.Any(c => c.ToUpperInvariant() == r.GetString(1)) && !ids.ContainsKey(h.Col))
                        ids[h.Col] = r.GetInt32(0);

        int nums = 0, refs = 0;
        var addNum = conn.CreateCommand();
        addNum.Transaction = tx;
        addNum.CommandText = "INSERT OR IGNORE INTO text_hymnal_numbers (text_id, hymnal_id, number) VALUES ($t, $h, $n)";
        var srHasSource = ColumnsOf(conn, "scripture_refs").Any(c => c.Name.Equals("source", StringComparison.OrdinalIgnoreCase));
        var addRef = conn.CreateCommand();
        addRef.Transaction = tx;
        addRef.CommandText = srHasSource
            ? "INSERT INTO scripture_refs (entity_type, entity_id, reference, source) VALUES ('text', $t, $r, 'LCMS Lutheran Hymn Index 2022')"
            : "INSERT INTO scripture_refs (entity_type, entity_id, reference) VALUES ('text', $t, $r)";
        foreach (var row in preview.Rows)
        {
            foreach (var (code, number) in row.AddNumbers)
            {
                if (!ids.TryGetValue(code, out var hid)) continue;
                addNum.Parameters.Clear();
                addNum.Parameters.AddWithValue("$t", row.TextId);
                addNum.Parameters.AddWithValue("$h", hid);
                addNum.Parameters.AddWithValue("$n", number);
                nums += addNum.ExecuteNonQuery();
            }
            if (row.AddScripture.Length > 0)
            {
                addRef.Parameters.Clear();
                addRef.Parameters.AddWithValue("$t", row.TextId);
                addRef.Parameters.AddWithValue("$r", row.AddScripture);
                addRef.ExecuteNonQuery();
                refs++;
            }
        }
        tx.Commit();
        return (nums, refs, hymnalsAdded);
    }

    // ── Hymnal numbers on the wrong text ─────────────────────────────────────
    // Found by matching against the LCMS index: Hymn Desk groups each of these pairs under one hymn because they
    // share a tune, and each text picked up the other's hymnal number.
    private static readonly (string Title, string Code, string Number, string Reason)[] WrongNumbers =
    {
        ("Preach You the Word", "TLH", "43", "TLH 43 is \"We Sing the Almighty Power of God\" (Watts)."),
        ("We Sing the Almighty Power of God", "LSB", "586", "LSB 586 is \"Preach You the Word\" (Franzmann)."),
        ("O God, O Lord of Heaven and Earth", "TLH", "443", "TLH 443 is \"O Lord of Heaven and Earth and Sea\" (Wordsworth)."),
        ("O Lord of Heaven and Earth and Sea", "LSB", "834", "LSB 834 is \"O God, O Lord of Heaven and Earth\" (Franzmann)."),
        ("Preach You the Word", "LW", "441", "LW 441 is \"We Sing the Almighty Power of God\"; the LCMS index gives LW 259 for this hymn."),
        ("O Lord of Heaven and Earth and Sea", "LW", "319", "LW 319 is \"O God, O Lord of Heaven and Earth\" (Franzmann); Wordsworth's hymn is not in LW."),
    };

    public List<NumberFix> PreviewNumberFixes()
    {
        var list = new List<NumberFix>();
        using var conn = GetConnection();
        foreach (var w in WrongNumbers)
        {
            var fix = new NumberFix { Title = w.Title, Code = w.Code, Number = w.Number, Reason = w.Reason };
            var c = conn.CreateCommand();
            c.CommandText = @"SELECT t.id, t.title FROM texts t
                              JOIN text_hymnal_numbers thn ON thn.text_id = t.id
                              JOIN hymnals h ON h.id = thn.hymnal_id
                              WHERE UPPER(h.code) = $c AND CAST(thn.number AS TEXT) = $n";
            c.Parameters.AddWithValue("$c", w.Code);
            c.Parameters.AddWithValue("$n", w.Number);
            using var r = c.ExecuteReader();
            while (r.Read())
                if (NormTitle(r.IsDBNull(1) ? "" : r.GetString(1)) == NormTitle(w.Title)) fix.TextIds.Add(r.GetInt32(0));
            list.Add(fix);
        }
        return list;
    }

    public int RunNumberFixes()
    {
        var fixes = PreviewNumberFixes();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var f in fixes)
            foreach (var tid in f.TextIds)
            {
                var d = conn.CreateCommand();
                d.Transaction = tx;
                d.CommandText = @"DELETE FROM text_hymnal_numbers WHERE text_id = $t AND CAST(number AS TEXT) = $n
                                  AND hymnal_id IN (SELECT id FROM hymnals WHERE UPPER(code) = $c)";
                d.Parameters.AddWithValue("$t", tid);
                d.Parameters.AddWithValue("$n", f.Number);
                d.Parameters.AddWithValue("$c", f.Code);
                n += d.ExecuteNonQuery();
            }
        tx.Commit();
        return n;
    }

    // ── TLH index corrections ────────────────────────────────────────────────

    public List<CorrectionRow> PreviewCorrections(string path)
    {
        var list = new List<CorrectionRow>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        var matcher = new HymnMatcher(conn);
        var years = new Dictionary<int, int>();
        var yc = conn.CreateCommand();
        yc.CommandText = "SELECT id, year FROM texts";
        using (var r = yc.ExecuteReader())
            while (r.Read()) years[r.GetInt32(0)] = r.IsDBNull(1) ? 0 : (int.TryParse(Convert.ToString(r.GetValue(1)), out var y) ? y : 0);

        foreach (var row in ReadCsv(path))
        {
            var c = new CorrectionRow
            {
                TlhNumber = Csv(row, "tlh_number"), Title = Csv(row, "title"), Field = Csv(row, "field"),
                CurrentValue = Csv(row, "current_value"), CorrectedValue = Csv(row, "corrected_value"),
                Confidence = Csv(row, "confidence"), Source = Csv(row, "source"), Note = Csv(row, "note"),
            };
            var m = matcher.Match(0, c.Title, "", "TLH", c.TlhNumber, new());
            if (m.Status is "tlh" or "title" or "tlhauthor")
            {
                c.TextId = m.TextId; c.DbTitle = m.DbTitle; c.DbYear = years.GetValueOrDefault(m.TextId);
                // A confirmed hymn date whose old value matches what the database shows can be applied directly.
                var oldY = Regex.Match(c.CurrentValue, @"\d{4}");
                var newY = Regex.Match(c.CorrectedValue, @"^\s*(?:c\.\s*)?(\d{4})");
                if (c.Field == "date" && c.Confidence == "confirmed" && oldY.Success && newY.Success
                    && c.DbYear.ToString() == oldY.Value)
                    c.NewYear = int.Parse(newY.Groups[1].Value);
            }
            list.Add(c);
        }
        return list;
    }

    public int ApplyCorrectionYears(string path)
    {
        var rows = PreviewCorrections(path).Where(r => r.NewYear > 0).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var r in rows)
        {
            var u = conn.CreateCommand();
            u.Transaction = tx;
            u.CommandText = "UPDATE texts SET year = $y WHERE id = $id";
            u.Parameters.AddWithValue("$y", r.NewYear);
            u.Parameters.AddWithValue("$id", r.TextId);
            n += u.ExecuteNonQuery();
        }
        tx.Commit();
        return n;
    }
}
