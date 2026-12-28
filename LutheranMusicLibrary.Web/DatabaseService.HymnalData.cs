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

public class AuditRow
{
    public string Code { get; set; } = "";
    public string Number { get; set; } = "";
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Action { get; set; } = "";       // remove | review
    public string KeptOn { get; set; } = "";
    public string IndexTitles { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool StillThere { get; set; }
}

public class FieldFix
{
    public string Title { get; set; } = "";
    public string Field { get; set; } = "";       // author, author_dates or year (fixed list in code, never user input)
    public string OldValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public string Reason { get; set; } = "";
    public List<int> TextIds { get; set; } = new();
}

public class NoteClear
{
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Field { get; set; } = "";
    public string Contains { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool Present { get; set; }   // the field still mentions the wrong credit, so clearing it is still needed
}

public class FileFieldFix
{
    public int TextId { get; set; }
    public string Tlh { get; set; } = "";
    public string Title { get; set; } = "";
    public string Field { get; set; } = "";
    public string OldValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public string CurrentValue { get; set; } = "";
    public bool Applies => Action == "apply" && CurrentValue == OldValue && CurrentValue != NewValue;
}

public class PersonFix
{
    public string Action { get; set; } = "";     // add | update
    public string Name { get; set; } = "";
    public int? Birth { get; set; }
    public int? Death { get; set; }
    public int? OldBirth { get; set; }
    public int? OldDeath { get; set; }
    public string Source { get; set; } = "";
    public bool Exists { get; set; }
    public int? CurBirth { get; set; }
    public int? CurDeath { get; set; }
    public bool Applies => Action == "add" ? !Exists
        : Action == "update" && Exists && CurBirth == OldBirth && CurDeath == OldDeath && (CurBirth != Birth || CurDeath != Death);
}

public class PersonMerge
{
    public int MergeId { get; set; }
    public string MergeName { get; set; } = "";
    public int KeepId { get; set; }
    public string KeepName { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? CurMergeName { get; set; }   // null when the variant record is already gone
    public string? CurKeepName { get; set; }
    public int Credits { get; set; }            // hymns crediting the variant spelling (author or translator)
    public int Roles { get; set; }
    public bool HasProfile { get; set; }
    public bool Applies => CurMergeName == MergeName && CurKeepName == KeepName && MergeId != KeepId;
}

public class TuneAuditRow
{
    public string Action { get; set; } = "";   // ok | add_primary | set_primary | add_link | remove_link | review
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Tlh { get; set; } = "";
    public string TlhTune { get; set; } = "";
    public int TuneId { get; set; }
    public string TuneName { get; set; } = "";
    public string FilePrimary { get; set; } = "";   // main tune(s) when the file was made
    public string Reason { get; set; } = "";
    public string NowPrimary { get; set; } = "";
    public bool Linked { get; set; }
    public bool LinkedAsPrimary { get; set; }
    public bool TextExists { get; set; } = true;   // false once the hymn was merged into another (step 7)
    public bool Done => TextExists && Action switch
    {
        "add_primary" or "set_primary" => LinkedAsPrimary,
        "add_link" => Linked,
        "remove_link" => !Linked,
        _ => false,
    };
    // Applied only when the hymn's main tune is what it was when the file was made.
    public bool Applies => TextExists && TuneId > 0 && !Done && Action switch
    {
        "add_primary" or "set_primary" => NowPrimary == FilePrimary,
        "add_link" => true,
        "remove_link" => Linked && !LinkedAsPrimary,
        _ => false,
    };
}

public class HiddenPerson
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool Exists { get; set; }     // the record is still there under this name
    public bool Hidden { get; set; }
    public int Credits { get; set; }
    public bool Applies => Exists && !Hidden;
}

public class RoleResync
{
    public List<(string Person, int Count)> Removals { get; set; } = new();   // author roles on hymns the person didn't write
    public List<(string Person, int Count)> Additions { get; set; } = new();  // hymns credited to a person with no author role yet
    public int RemoveCount => Removals.Sum(r => r.Count);
    public int AddCount => Additions.Sum(r => r.Count);
}

public class NumberFix
{
    public string Title { get; set; } = "";
    public string Code { get; set; } = "";
    public string Number { get; set; } = "";
    public string Reason { get; set; } = "";
    public List<int> TextIds { get; set; } = new();   // texts with this title that carry the wrong number
    public string NewNumber { get; set; } = "";       // the right number in the same hymnal, put in its place ("" = just remove)
}

public class NumberAdd
{
    public string Title { get; set; } = "";
    public string AnchorCode { get; set; } = "";      // the hymn is found by a number it already has (e.g. TLH 319)
    public string AnchorNumber { get; set; } = "";
    public string Code { get; set; } = "";            // and gets this number
    public string Number { get; set; } = "";
    public string Reason { get; set; } = "";
    public List<int> TextIds { get; set; } = new();   // texts that will get the number
    public List<string> Skipped { get; set; } = new(); // texts left alone, and why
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
        ("Abide with Me", "WOV", "743", "WOV 743 is \"Stay with Us\" (Brokering); the index line was read with Abide with Me's LSB number."),
        ("Holy Spirit Truth Divine", "TLH", "234", "TLH 234 is Andrew Reed's \"Holy Ghost, with Light Divine\"; Longfellow's hymn is not in TLH."),
        ("Holy Spirit Truth Divine", "LW", "166", "LW 166 is Reed's hymn, not Longfellow's."),
        ("Holy Spirit Truth Divine", "LSB", "496", "LSB 496 is Reed's hymn (\"Holy Spirit, Light Divine\"), not Longfellow's."),
        ("Holy Ghost with Light Divine", "LBW", "257", "LBW 257 is Longfellow's \"Holy Spirit, Truth Divine\" (also ELW 398), not Reed's hymn."),
        ("Holy Spirit Light Divine", "LBW", "257", "LBW 257 is Longfellow's \"Holy Spirit, Truth Divine\" (also ELW 398), not Reed's hymn."),
    };

    // Text fields known to be wrong. Applied only where the field still holds the old value.
    private static readonly (string Title, string Field, string OldValue, string NewValue, string Reason)[] FieldFixes =
    {
        ("We All Believe in One True God Maker", "author", "Tobias Clausnitzer", "Martin Luther", "This is Luther's Nicene Creed hymn (TLH 251, LSB 954); Clausnitzer wrote the Apostles' Creed hymn (TLH 252, LSB 953)."),
        ("We All Believe in One True God Maker", "author_dates", "1619-1684", "1483-1546", "Luther's dates."),
        ("We All Believe in One True God Maker", "year", "1668", "1524", "First printed in Johann Walter's Eyn geystlich Gesangk Buchleyn (Wittenberg, 1524)."),
    };

    public List<FieldFix> PreviewFieldFixes()
    {
        var list = new List<FieldFix>();
        using var conn = GetConnection();
        foreach (var f in FieldFixes)
        {
            var fix = new FieldFix { Title = f.Title, Field = f.Field, OldValue = f.OldValue, NewValue = f.NewValue, Reason = f.Reason };
            var c = conn.CreateCommand();
            c.CommandText = $"SELECT id, title, CAST({f.Field} AS TEXT) FROM texts";
            using var r = c.ExecuteReader();
            while (r.Read())
                if (NormTitle(r.IsDBNull(1) ? "" : r.GetString(1)) == NormTitle(f.Title) && (r.IsDBNull(2) ? "" : r.GetString(2)) == f.OldValue)
                    fix.TextIds.Add(r.GetInt32(0));
            list.Add(fix);
        }
        return list;
    }

    public int RunFieldFixes()
    {
        var fixes = PreviewFieldFixes();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var f in fixes)
            foreach (var tid in f.TextIds)
            {
                var u = conn.CreateCommand();
                u.Transaction = tx;
                u.CommandText = $"UPDATE texts SET {f.Field} = $v WHERE id = $t";
                u.Parameters.AddWithValue("$v", f.Field == "year" && int.TryParse(f.NewValue, out var y) ? y : f.NewValue);
                u.Parameters.AddWithValue("$t", tid);
                n += u.ExecuteNonQuery();
            }
        tx.Commit();
        return n;
    }

    // Numbers that are wrong but have a known right number in the same hymnal (LCMS 2022 index). Each text keeps
    // one number per hymnal, so the wrong one is taken out and the right one put in its place.
    private static readonly (string Title, string Code, string Number, string NewNumber, string Reason)[] ReplaceNumbers =
    {
        ("Holy, Holy, Holy", "LW", "6", "168", "The LCMS index gives LW 168; LW 6 is not this hymn."),
        ("O Come, O Come, Emmanuel", "LW", "1", "31", "The LCMS index gives LW 31; LW 1 is not this hymn."),
        ("The Royal Banners Forward Go", "LW", "2", "103", "The LCMS index gives LW 103 (and 104, a second setting); LW 2 is not this hymn."),
        ("All You Works of the Lord", "LSB", "930", "931", "LSB 930 is \"All You Works of God, Bless the Lord\", a different canticle setting; this one is LSB 931."),
        ("Alleluia -- II", "LSB", "951", "952", "LSB 951 is Alleluia\u2014I; this row is Alleluia\u2014II, LSB 952."),
        ("Come, Holy Ghost, Our Souls Inspire", "LSB", "498", "499", "LSB 498 is \"Come, Holy Ghost, Creator Blest\"; this hymn is LSB 499."),
        ("Come, Holy Ghost, Our Souls Inspire", "LW", "157", "158", "LW 157 is \"Come, Holy Ghost, Creator Blest\"; this hymn is LW 158."),
        ("The Saints in Christ Are One", "LSB", "837", "838", "LSB 837 is \"Lift High the Cross\"; this hymn is LSB 838."),
    };

    // Numbers the LCMS index gives that the hymn is missing, found by a number it already has.
    private static readonly (string[] Titles, string AnchorCode, string AnchorNumber, string Code, string Number, string Reason)[] MissingNumbers =
    {
        (new[] { "I Trust, O Christ", "In Thee Alone, O Christ" }, "TLH", "319", "LSB", "972", "The LCMS index gives LSB 972 (TLH 319, LW 357)."),
        (new[] { "Sweet Flowerets" }, "TLH", "273", "LSB", "969", "The LCMS index gives LSB 969 (TLH 273)."),
        (new[] { "I Will Sing My Maker" }, "TLH", "25", "LSB", "977", "The LCMS index gives LSB 977 (TLH 25)."),
        (new[] { "Thou Whose Almighty Word", "Thou, Whose Almighty Word" }, "TLH", "508", "LSB", "979", "The LCMS index gives LSB 979 (TLH 508)."),
    };

    private static bool TitleFits(string dbTitle, string want)
    {
        var d = NormTitle(dbTitle); var w = NormTitle(want);
        return w.Length > 0 && d.StartsWith(w);
    }

    private static List<int> TextsWithNumber(Microsoft.Data.Sqlite.SqliteConnection conn, string code, string number, IEnumerable<string> titles)
    {
        var ids = new List<int>();
        var c = conn.CreateCommand();
        c.CommandText = @"SELECT t.id, t.title FROM texts t
                          JOIN text_hymnal_numbers thn ON thn.text_id = t.id
                          JOIN hymnals h ON h.id = thn.hymnal_id
                          WHERE UPPER(h.code) = $c AND CAST(thn.number AS TEXT) = $n";
        c.Parameters.AddWithValue("$c", code);
        c.Parameters.AddWithValue("$n", number);
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            var t = r.IsDBNull(1) ? "" : r.GetString(1);
            if (titles.Any(w => TitleFits(t, w)) && !ids.Contains(r.GetInt32(0))) ids.Add(r.GetInt32(0));
        }
        return ids;
    }

    private static string? NumberIn(Microsoft.Data.Sqlite.SqliteConnection conn, int textId, string code)
    {
        var c = conn.CreateCommand();
        c.CommandText = @"SELECT CAST(thn.number AS TEXT) FROM text_hymnal_numbers thn JOIN hymnals h ON h.id = thn.hymnal_id
                          WHERE thn.text_id = $t AND UPPER(h.code) = $c LIMIT 1";
        c.Parameters.AddWithValue("$t", textId);
        c.Parameters.AddWithValue("$c", code);
        return c.ExecuteScalar() as string;
    }

    public List<NumberAdd> PreviewNumberAdds()
    {
        var list = new List<NumberAdd>();
        using var conn = GetConnection();
        foreach (var m in MissingNumbers)
        {
            var a = new NumberAdd { Title = m.Titles[0], AnchorCode = m.AnchorCode, AnchorNumber = m.AnchorNumber,
                                    Code = m.Code, Number = m.Number, Reason = m.Reason };
            foreach (var tid in TextsWithNumber(conn, m.AnchorCode, m.AnchorNumber, m.Titles))
            {
                var has = NumberIn(conn, tid, m.Code);
                if (has == null) a.TextIds.Add(tid);
                else a.Skipped.Add(has == m.Number ? $"#{tid} already has it" : $"#{tid} has {m.Code} {has}");
            }
            if (a.TextIds.Count == 0 && a.Skipped.Count == 0) a.Skipped.Add($"no hymn found with {m.AnchorCode} {m.AnchorNumber}");
            list.Add(a);
        }
        return list;
    }

    public int RunNumberAdds()
    {
        var adds = PreviewNumberAdds();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var a in adds)
            foreach (var tid in a.TextIds)
            {
                var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = @"INSERT OR IGNORE INTO text_hymnal_numbers (text_id, hymnal_id, number)
                                    SELECT $t, id, $n FROM hymnals WHERE UPPER(code) = $c LIMIT 1";
                ins.Parameters.AddWithValue("$t", tid);
                ins.Parameters.AddWithValue("$n", a.Number);
                ins.Parameters.AddWithValue("$c", a.Code);
                n += ins.ExecuteNonQuery();
            }
        tx.Commit();
        return n;
    }

    public List<NumberFix> PreviewNumberFixes()
    {
        var list = new List<NumberFix>();
        using var conn = GetConnection();
        foreach (var w in ReplaceNumbers)
            list.Add(new NumberFix { Title = w.Title, Code = w.Code, Number = w.Number, NewNumber = w.NewNumber, Reason = w.Reason,
                                     TextIds = TextsWithNumber(conn, w.Code, w.Number, new[] { w.Title }) });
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
                if (f.NewNumber.Length > 0)
                {
                    var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = @"INSERT OR IGNORE INTO text_hymnal_numbers (text_id, hymnal_id, number)
                                        SELECT $t, id, $n FROM hymnals WHERE UPPER(code) = $c LIMIT 1";
                    ins.Parameters.AddWithValue("$t", tid);
                    ins.Parameters.AddWithValue("$n", f.NewNumber);
                    ins.Parameters.AddWithValue("$c", f.Code);
                    ins.ExecuteNonQuery();
                }
            }
        tx.Commit();
        return n;
    }

    // ── Hymnal-number audit (import-data/hymnal_number_audit.csv) ────────────
    // Every LSB, TLH, LW, LBW and WOV number in the database was checked against the LCMS 2022 index. Rows marked
    // "remove" carry a number the index gives to a different hymn that the database already has with that number.
    // Rows marked "review" are for a person to look at; change their action to "remove" in the file to include them.
    public List<AuditRow> PreviewAudit(string path)
    {
        var list = new List<AuditRow>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        foreach (var row in ReadCsv(path))
        {
            var a = new AuditRow
            {
                Code = Csv(row, "hymnal_code"), Number = Csv(row, "number"), Title = Csv(row, "title"),
                Action = Csv(row, "action").Trim().ToLowerInvariant(), KeptOn = Csv(row, "kept_on"),
                IndexTitles = Csv(row, "index_titles"), Reason = Csv(row, "reason"),
                TextId = int.TryParse(Csv(row, "text_id"), out var t) ? t : 0,
            };
            if (a.TextId == 0 || a.Code.Length == 0) continue;
            var c = conn.CreateCommand();
            c.CommandText = @"SELECT COUNT(*) FROM text_hymnal_numbers thn JOIN hymnals h ON h.id = thn.hymnal_id
                              WHERE thn.text_id = $t AND h.code = $c AND CAST(thn.number AS TEXT) = $n";
            c.Parameters.AddWithValue("$t", a.TextId);
            c.Parameters.AddWithValue("$c", a.Code);
            c.Parameters.AddWithValue("$n", a.Number);
            a.StillThere = Convert.ToInt64(c.ExecuteScalar()) > 0;
            list.Add(a);
        }
        return list;
    }

    public int RunAuditRemovals(string path)
    {
        var rows = PreviewAudit(path).Where(a => a.Action == "remove" && a.StillThere).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var a in rows)
        {
            var d = conn.CreateCommand();
            d.Transaction = tx;
            d.CommandText = @"DELETE FROM text_hymnal_numbers WHERE text_id = $t AND CAST(number AS TEXT) = $n
                              AND hymnal_id IN (SELECT id FROM hymnals WHERE code = $c)";
            d.Parameters.AddWithValue("$t", a.TextId);
            d.Parameters.AddWithValue("$n", a.Number);
            d.Parameters.AddWithValue("$c", a.Code);
            n += d.ExecuteNonQuery();
        }
        tx.Commit();
        return n;
    }

    // ── Author, date and translation corrections (import-data/text_field_fixes.csv) ──
    // Rows from the TLH credit lines, plus (Dec 2026) hymnary.org-checked dates for hymns with words from the Open Hymnal.
    private static readonly HashSet<string> FixableFields = new(StringComparer.OrdinalIgnoreCase) { "author", "author_dates", "year", "translator", "translator_year", "language", "origin", "first_line" };

    public List<FileFieldFix> PreviewFileFieldFixes(string path)
    {
        var list = new List<FileFieldFix>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        foreach (var row in ReadCsv(path))
        {
            var f = new FileFieldFix
            {
                TextId = int.TryParse(Csv(row, "text_id"), out var t) ? t : 0, Tlh = Csv(row, "tlh"), Title = Csv(row, "title"),
                Field = Csv(row, "field").Trim(), OldValue = Csv(row, "old_value"), NewValue = Csv(row, "new_value"),
                Action = Csv(row, "action").Trim().ToLowerInvariant(), Reason = Csv(row, "reason"),
            };
            if (f.TextId == 0 || !FixableFields.Contains(f.Field)) continue;
            var c = conn.CreateCommand();
            c.CommandText = $"SELECT CAST({f.Field.ToLowerInvariant()} AS TEXT) FROM texts WHERE id = $t";
            c.Parameters.AddWithValue("$t", f.TextId);
            f.CurrentValue = c.ExecuteScalar() as string ?? "";
            list.Add(f);
        }
        return list;
    }

    public int RunFileFieldFixes(string path)
    {
        var fixes = PreviewFileFieldFixes(path).Where(f => f.Applies).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var f in fixes)
        {
            var u = conn.CreateCommand();
            u.Transaction = tx;
            u.CommandText = $"UPDATE texts SET {f.Field.ToLowerInvariant()} = $v WHERE id = $t";
            object v = f.NewValue;
            if (f.Field.Equals("year", StringComparison.OrdinalIgnoreCase) || f.Field.Equals("translator_year", StringComparison.OrdinalIgnoreCase))
                v = int.TryParse(f.NewValue, out var y) ? y : DBNull.Value;
            else if (string.IsNullOrWhiteSpace(f.NewValue)) v = DBNull.Value; // an empty new value clears the field (e.g. no translator for an English original)
            u.Parameters.AddWithValue("$v", v);
            u.Parameters.AddWithValue("$t", f.TextId);
            n += u.ExecuteNonQuery();
        }
        tx.Commit();
        return n;
    }

    // ── Written notes that still tell the story of a wrong credit (import-data/text_note_clears.csv) ──
    // Each row names a hymn, one written field and the wrong name it mentions. The field is cleared (set to NULL)
    // only while it still mentions that name, so a note rewritten since is left alone.
    private static readonly HashSet<string> ClearableNoteFields = new(StringComparer.OrdinalIgnoreCase) { "text_history", "bulletin_note", "devotional", "announcement" };

    public List<NoteClear> PreviewNoteClears(string path)
    {
        var list = new List<NoteClear>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        foreach (var row in ReadCsv(path))
        {
            var n = new NoteClear
            {
                TextId = int.TryParse(Csv(row, "text_id"), out var t) ? t : 0, Title = Csv(row, "title"),
                Field = Csv(row, "field").Trim(), Contains = Csv(row, "contains"), Reason = Csv(row, "reason"),
            };
            if (n.TextId == 0 || n.Contains.Length < 3 || !ClearableNoteFields.Contains(n.Field)) continue;
            var c = conn.CreateCommand();
            c.CommandText = $"SELECT COUNT(*) FROM texts WHERE id = $t AND instr({n.Field.ToLowerInvariant()}, $s) > 0";
            c.Parameters.AddWithValue("$t", n.TextId);
            c.Parameters.AddWithValue("$s", n.Contains);
            n.Present = Convert.ToInt64(c.ExecuteScalar()) > 0;
            list.Add(n);
        }
        return list;
    }

    public int RunNoteClears(string path)
    {
        var todo = PreviewNoteClears(path).Where(n => n.Present).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int count = 0;
        foreach (var n in todo)
        {
            var u = conn.CreateCommand();
            u.Transaction = tx;
            u.CommandText = $"UPDATE texts SET {n.Field.ToLowerInvariant()} = NULL WHERE id = $t AND instr({n.Field.ToLowerInvariant()}, $s) > 0";
            u.Parameters.AddWithValue("$t", n.TextId);
            u.Parameters.AddWithValue("$s", n.Contains);
            count += u.ExecuteNonQuery();
        }
        tx.Commit();
        return count;
    }

    // Older imports stored an empty string instead of nothing for some authors and translators.
    // The pages treat both the same; this turns the empty ones into NULL so the data is consistent.
    public int ClearEmptyCredits()
    {
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = @"UPDATE texts SET author = CASE WHEN TRIM(author) = '' THEN NULL ELSE author END,
                                           translator = CASE WHEN TRIM(translator) = '' THEN NULL ELSE translator END
                          WHERE TRIM(author) = '' OR TRIM(translator) = ''";
        return c.ExecuteNonQuery();
    }

    // ── People: add missing authors, correct dates (import-data/people_fixes.csv) ──
    private static int? NInt(string v) => int.TryParse(v, out var i) ? i : null;

    public List<PersonFix> PreviewPeopleFixes(string path)
    {
        var list = new List<PersonFix>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        foreach (var row in ReadCsv(path))
        {
            var f = new PersonFix
            {
                Action = Csv(row, "action").Trim().ToLowerInvariant(), Name = Csv(row, "name").Trim(),
                Birth = NInt(Csv(row, "birth_year")), Death = NInt(Csv(row, "death_year")),
                OldBirth = NInt(Csv(row, "old_birth_year")), OldDeath = NInt(Csv(row, "old_death_year")), Source = Csv(row, "source"),
            };
            if (f.Name.Length == 0) continue;
            var c = conn.CreateCommand();
            c.CommandText = "SELECT birth_year, death_year FROM people WHERE name = $n LIMIT 1";
            c.Parameters.AddWithValue("$n", f.Name);
            using var r = c.ExecuteReader();
            if (r.Read())
            {
                f.Exists = true;
                f.CurBirth = r.IsDBNull(0) ? null : Convert.ToInt32(r.GetValue(0));
                f.CurDeath = r.IsDBNull(1) ? null : Convert.ToInt32(r.GetValue(1));
            }
            list.Add(f);
        }
        return list;
    }

    private static string SortName(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 2 ? name : parts[^1] + ", " + string.Join(' ', parts[..^1]);
    }

    public int RunPeopleFixes(string path)
    {
        var fixes = PreviewPeopleFixes(path).Where(f => f.Applies).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var f in fixes)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = f.Action == "add"
                ? "INSERT INTO people (name, sort_name, birth_year, death_year) VALUES ($n, $s, $b, $d)"
                : "UPDATE people SET birth_year = $b, death_year = $d WHERE name = $n";
            c.Parameters.AddWithValue("$n", f.Name);
            c.Parameters.AddWithValue("$s", SortName(f.Name));
            c.Parameters.AddWithValue("$b", (object?)f.Birth ?? DBNull.Value);
            c.Parameters.AddWithValue("$d", (object?)f.Death ?? DBNull.Value);
            n += c.ExecuteNonQuery();
        }
        tx.Commit();
        return n;
    }

    // ── People: merge duplicate spellings (import-data/people_merges.csv) ─────
    public List<PersonMerge> PreviewPeopleMerges(string path)
    {
        var list = new List<PersonMerge>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        EnsurePersonProfileTable(conn);
        string? NameOf(int id)
        {
            var c = conn.CreateCommand();
            c.CommandText = "SELECT name FROM people WHERE id = $id";
            c.Parameters.AddWithValue("$id", id);
            return c.ExecuteScalar() as string;
        }
        int Count(string sql, object v)
        {
            var c = conn.CreateCommand();
            c.CommandText = sql;
            c.Parameters.AddWithValue("$v", v);
            return Convert.ToInt32(c.ExecuteScalar());
        }
        foreach (var row in ReadCsv(path))
        {
            var m = new PersonMerge
            {
                MergeId = NInt(Csv(row, "merge_id")) ?? 0, MergeName = Csv(row, "merge_name"),
                KeepId = NInt(Csv(row, "keep_id")) ?? 0, KeepName = Csv(row, "keep_name"), Reason = Csv(row, "reason"),
            };
            if (m.MergeId == 0 || m.KeepId == 0) continue;
            m.CurMergeName = NameOf(m.MergeId);
            m.CurKeepName = NameOf(m.KeepId);
            m.Credits = Count("SELECT COUNT(*) FROM texts WHERE author = $v OR translator = $v", m.MergeName);
            m.Roles = Count("SELECT COUNT(*) FROM person_roles WHERE person_id = $v", m.MergeId);
            m.HasProfile = Count("SELECT COUNT(*) FROM person_profiles WHERE person_id = $v", m.MergeId) > 0;
            list.Add(m);
        }
        return list;
    }

    // For each merge: hymn credits move to the kept spelling, roles and profile move to the kept record,
    // the kept record's empty fields are filled from the variant, and the variant record is deleted.
    public int RunPeopleMerges(string path)
    {
        var merges = PreviewPeopleMerges(path).Where(m => m.Applies).ToList();
        using var conn = GetConnection();
        EnsurePersonProfileTable(conn);
        var cols = new List<string>();
        var pc = conn.CreateCommand();
        pc.CommandText = "PRAGMA table_info(people)";
        using (var r = pc.ExecuteReader()) while (r.Read()) cols.Add(r.GetString(1));
        var fill = cols.Where(c => c is not ("id" or "name" or "sort_name")).ToList();

        using var tx = conn.BeginTransaction();
        void Exec(string sql, params (string, object)[] ps)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = sql;
            foreach (var (k, v) in ps) c.Parameters.AddWithValue(k, v);
            c.ExecuteNonQuery();
        }
        int n = 0;
        foreach (var m in merges)
        {
            var from = ("$from", (object)m.MergeName); var to = ("$to", (object)m.KeepName);
            var mid = ("$m", (object)m.MergeId); var kid = ("$k", (object)m.KeepId);
            Exec("UPDATE texts SET author = $to WHERE author = $from", from, to);
            Exec("UPDATE texts SET translator = $to WHERE translator = $from", from, to);
            foreach (var col in fill)
                Exec($@"UPDATE people SET ""{col}"" = (SELECT ""{col}"" FROM people WHERE id = $m)
                        WHERE id = $k AND (""{col}"" IS NULL OR ""{col}"" = '')", mid, kid);
            Exec("UPDATE person_roles SET person_id = $k WHERE person_id = $m", mid, kid);
            // The kept record's own profile wins; otherwise the variant's profile moves over.
            Exec("DELETE FROM person_profiles WHERE person_id = $m AND EXISTS (SELECT 1 FROM person_profiles WHERE person_id = $k)", mid, kid);
            Exec("UPDATE person_profiles SET person_id = $k, name = $to WHERE person_id = $m", mid, kid, to);
            Exec("DELETE FROM people WHERE id = $m", mid);
            n++;
        }
        Exec(@"DELETE FROM person_roles WHERE rowid NOT IN
               (SELECT MIN(rowid) FROM person_roles GROUP BY person_id, role, entity_type, entity_id)");
        tx.Commit();
        return n;
    }

    // ── Tunes from TLH (import-data/tune_audit.csv) ──────────────────────────
    public List<TuneAuditRow> PreviewTuneAudit(string path)
    {
        var list = new List<TuneAuditRow>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        var names = new Dictionary<int, string>();
        var tn = conn.CreateCommand();
        tn.CommandText = "SELECT id, tune_name FROM tunes";
        using (var r = tn.ExecuteReader()) while (r.Read()) names[r.GetInt32(0)] = r.GetString(1);
        var links = new Dictionary<int, List<(int Tune, bool Primary)>>();
        var lc = conn.CreateCommand();
        lc.CommandText = "SELECT text_id, tune_id, is_primary FROM text_tunes";
        using (var r = lc.ExecuteReader())
            while (r.Read())
            {
                if (!links.TryGetValue(r.GetInt32(0), out var l)) links[r.GetInt32(0)] = l = new();
                l.Add((r.GetInt32(1), !r.IsDBNull(2) && r.GetInt32(2) == 1));
            }
        var texts = new HashSet<int>();
        var tc = conn.CreateCommand();
        tc.CommandText = "SELECT id FROM texts";
        using (var r = tc.ExecuteReader()) while (r.Read()) texts.Add(r.GetInt32(0));
        foreach (var row in ReadCsv(path))
        {
            var a = new TuneAuditRow
            {
                Action = Csv(row, "action"), TextId = NInt(Csv(row, "text_id")) ?? 0, Title = Csv(row, "title"),
                Tlh = Csv(row, "tlh"), TlhTune = Csv(row, "tlh_tune"), TuneId = NInt(Csv(row, "tune_id")) ?? 0,
                TuneName = Csv(row, "tune_name"), FilePrimary = Csv(row, "current_primary"), Reason = Csv(row, "reason"),
            };
            if (a.TextId == 0) continue;
            if (a.TuneId > 0 && !names.ContainsKey(a.TuneId)) a.TuneId = 0;
            a.TextExists = texts.Contains(a.TextId);
            var mine = links.GetValueOrDefault(a.TextId) ?? new();
            a.NowPrimary = string.Join("; ", mine.Where(l => l.Primary).Select(l => names.GetValueOrDefault(l.Tune, "")));
            a.Linked = mine.Any(l => l.Tune == a.TuneId);
            a.LinkedAsPrimary = mine.Any(l => l.Tune == a.TuneId && l.Primary);
            list.Add(a);
        }
        return list;
    }

    public int RunTuneAudit(string path)
    {
        var rows = PreviewTuneAudit(path).Where(a => a.Applies).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int Exec(string sql, int text, int tune)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = sql;
            c.Parameters.AddWithValue("$x", text);
            c.Parameters.AddWithValue("$t", tune);
            return c.ExecuteNonQuery();
        }
        int n = 0;
        foreach (var a in rows)
        {
            switch (a.Action)
            {
                case "add_primary":
                case "set_primary":
                    // The old main tune (none, or one in the wrong meter) stays linked as an other tune.
                    Exec("UPDATE text_tunes SET is_primary = 0 WHERE text_id = $x AND tune_id != $t", a.TextId, a.TuneId);
                    Exec("INSERT OR IGNORE INTO text_tunes (text_id, tune_id, is_primary) VALUES ($x, $t, 1)", a.TextId, a.TuneId);
                    n += Exec("UPDATE text_tunes SET is_primary = 1 WHERE text_id = $x AND tune_id = $t", a.TextId, a.TuneId);
                    break;
                case "add_link":
                    n += Exec("INSERT OR IGNORE INTO text_tunes (text_id, tune_id, is_primary) VALUES ($x, $t, 0)", a.TextId, a.TuneId);
                    break;
                case "remove_link":
                    n += Exec("DELETE FROM text_tunes WHERE text_id = $x AND tune_id = $t AND is_primary = 0", a.TextId, a.TuneId);
                    break;
            }
        }
        tx.Commit();
        return n;
    }

    // ── Joint credits: one spelling per pair, so each name links to its person ──
    public static readonly (string From, string To)[] CreditRenames =
    {
        ("Keith A. Getty and Stuart Townend", "Keith Getty and Stuart Townend"),
        ("Philip Schaff and Henry E. Jacobs", "Philip Schaff and Henry Eyster Jacobs"),
        ("Phillip Schaff and Henry E. Jacobs", "Philip Schaff and Henry Eyster Jacobs"),
        ("Phillip Schaff and Henry Jacobs", "Philip Schaff and Henry Eyster Jacobs"),
    };

    public List<(string From, string To, int Count)> PreviewCreditRenames()
    {
        using var conn = GetConnection();
        var list = new List<(string, string, int)>();
        foreach (var (from, to) in CreditRenames)
        {
            var c = conn.CreateCommand();
            c.CommandText = "SELECT COUNT(*) FROM texts WHERE author = $f OR translator = $f";
            c.Parameters.AddWithValue("$f", from);
            list.Add((from, to, Convert.ToInt32(c.ExecuteScalar())));
        }
        return list;
    }

    public int RunCreditRenames()
    {
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var (from, to) in CreditRenames)
            foreach (var col in new[] { "author", "translator" })
            {
                var c = conn.CreateCommand();
                c.Transaction = tx;
                c.CommandText = $"UPDATE texts SET {col} = $t WHERE {col} = $f";
                c.Parameters.AddWithValue("$t", to);
                c.Parameters.AddWithValue("$f", from);
                n += c.ExecuteNonQuery();
            }
        tx.Commit();
        return n;
    }

    // ── People: hide entries that aren't single people (import-data/people_hidden.csv) ──
    public List<HiddenPerson> PreviewHiddenPeople(string path)
    {
        var list = new List<HiddenPerson>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        foreach (var row in ReadCsv(path))
        {
            var h = new HiddenPerson { Id = NInt(Csv(row, "person_id")) ?? 0, Name = Csv(row, "name"), Reason = Csv(row, "reason") };
            if (h.Id == 0) continue;
            var c = conn.CreateCommand();
            c.CommandText = "SELECT hidden FROM people WHERE id = $id AND name = $n";
            c.Parameters.AddWithValue("$id", h.Id);
            c.Parameters.AddWithValue("$n", h.Name);
            var v = c.ExecuteScalar();
            h.Exists = v != null;
            h.Hidden = v != null && Convert.ToInt32(v) == 1;
            var u = conn.CreateCommand();
            u.CommandText = "SELECT COUNT(*) FROM texts WHERE author = $n OR translator = $n";
            u.Parameters.AddWithValue("$n", h.Name);
            h.Credits = Convert.ToInt32(u.ExecuteScalar());
            list.Add(h);
        }
        return list;
    }

    // Sets hidden = 1; nothing is deleted, and the hymns keep their credit text.
    public int RunHidePeople(string path)
    {
        var rows = PreviewHiddenPeople(path).Where(h => h.Applies).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var h in rows)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = "UPDATE people SET hidden = 1 WHERE id = $id AND name = $n";
            c.Parameters.AddWithValue("$id", h.Id);
            c.Parameters.AddWithValue("$n", h.Name);
            n += c.ExecuteNonQuery();
        }
        tx.Commit();
        return n;
    }

    // ── People: resync author roles with the hymns' author credits ──────────
    private const string AuthorFits = @"(t.author = p.name OR t.author LIKE p.name || ' (%'
        OR t.author LIKE p.name || ',%' OR t.author LIKE p.name || ';%'
        OR t.author LIKE p.name || ' and %' OR t.author LIKE '% and ' || p.name)";
    // "Anonymous", "Unknown" and the like are not people; no new author roles for them.
    private const string RealPerson = @"p.hidden = 0 AND LOWER(p.name) NOT LIKE '%anonymous%' AND LOWER(p.name) NOT LIKE '%unknown%'";

    public RoleResync PreviewRoleResync()
    {
        var res = new RoleResync();
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = $@"SELECT p.name, COUNT(*) FROM person_roles pr
            JOIN people p ON p.id = pr.person_id
            LEFT JOIN texts t ON t.id = pr.entity_id
            WHERE pr.role = 'author' AND pr.entity_type = 'text' AND NOT (t.id IS NOT NULL AND {AuthorFits})
            GROUP BY p.name ORDER BY COUNT(*) DESC, p.name";
        using (var r = c.ExecuteReader()) while (r.Read()) res.Removals.Add((r.GetString(0), r.GetInt32(1)));
        var a = conn.CreateCommand();
        a.CommandText = $@"SELECT p.name, COUNT(*) FROM texts t JOIN people p ON {AuthorFits}
            WHERE {RealPerson} AND NOT EXISTS (SELECT 1 FROM person_roles pr WHERE pr.person_id = p.id AND pr.role = 'author'
                              AND pr.entity_type = 'text' AND pr.entity_id = t.id)
            GROUP BY p.name ORDER BY COUNT(*) DESC, p.name";
        using (var r = a.ExecuteReader()) while (r.Read()) res.Additions.Add((r.GetString(0), r.GetInt32(1)));
        return res;
    }

    public (int Removed, int Added) RunRoleResync()
    {
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        var d = conn.CreateCommand();
        d.Transaction = tx;
        d.CommandText = $@"DELETE FROM person_roles WHERE rowid IN (
            SELECT pr.rowid FROM person_roles pr
            JOIN people p ON p.id = pr.person_id
            LEFT JOIN texts t ON t.id = pr.entity_id
            WHERE pr.role = 'author' AND pr.entity_type = 'text' AND NOT (t.id IS NOT NULL AND {AuthorFits}))";
        int removed = d.ExecuteNonQuery();
        var i = conn.CreateCommand();
        i.Transaction = tx;
        i.CommandText = $@"INSERT INTO person_roles (person_id, role, entity_type, entity_id)
            SELECT DISTINCT p.id, 'author', 'text', t.id FROM texts t JOIN people p ON {AuthorFits}
            WHERE {RealPerson} AND NOT EXISTS (SELECT 1 FROM person_roles pr WHERE pr.person_id = p.id AND pr.role = 'author'
                              AND pr.entity_type = 'text' AND pr.entity_id = t.id)";
        int added = i.ExecuteNonQuery();
        tx.Commit();
        return (removed, added);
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
