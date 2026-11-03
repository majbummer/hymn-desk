using System.Text.Json;
using Microsoft.Data.Sqlite;

// Hymn study notes: an overview plus stanza-by-stanza commentary for a hymn text.
// Stored in two tables that are created automatically at startup:
//   hymn_study_notes   (one row per hymn, keyed by text_id)
//   hymn_study_stanzas (one row per stanza)
// (Named this way on purpose: the database already has an unrelated table called
// stanza_analysis for tune stanza arcs.)
// Notes only appear on the site while published = 1.

public class StudyStanza
{
    public int StanzaNo { get; set; }
    public string Incipit { get; set; } = "";
    public string Summary { get; set; } = "";
    public string TheologicalAnalysis { get; set; } = "";
    public List<string> ScriptureAllusions { get; set; } = new();
    public string Imagery { get; set; } = "";
    public string LawGospel { get; set; } = "";
    public List<string> DoctrinalThemes { get; set; } = new();
    public string ConnectionToPrevious { get; set; } = "";
}

public class StudyNotes
{
    public int TextId { get; set; }
    public string Overview { get; set; } = "";
    public string CentralTheme { get; set; } = "";
    public string Structure { get; set; } = "";
    public string LawGospelShape { get; set; } = "";
    public List<string> ScriptureRefs { get; set; } = new();
    public string ConfessionalNotes { get; set; } = "";
    public string LiturgicalUse { get; set; } = "";
    public string HistoricalNotes { get; set; } = "";
    public string TuneNotes { get; set; } = "";
    public string ReviewStatus { get; set; } = "ai_draft";
    // Show the "AI-assisted draft" label until review_status is changed to anything else (e.g. "reviewed").
    public bool IsDraft => string.Equals(ReviewStatus, "ai_draft", StringComparison.OrdinalIgnoreCase);
    public List<StudyStanza> Stanzas { get; set; } = new();
}

public class StudyImportRow
{
    public int FileId { get; set; }      // id used in the notes file
    public int TextId { get; set; }      // matching id in your texts table (0 if none)
    public string FileTitle { get; set; } = "";
    public string DbTitle { get; set; } = "";
    // tlh = matched through its TLH hymnal number | ok = same id and title |
    // title = found by title under a different id |
    // tlhauthor = TLH number and author agree but the title is worded differently (imported; review the list) |
    // conflict = its TLH number belongs to a hymn with a different title and author (not imported) |
    // check = same id but different title | ambiguous = several hymns share the title | missing = no match
    public string Note { get; set; } = "";
    public string FileAuthor { get; set; } = "";
    public string DbAuthor { get; set; } = "";
    public string Status { get; set; } = "";
}

public class StudyImportPreview
{
    public bool FileFound { get; set; }
    public string FilePath { get; set; } = "";
    public List<StudyImportRow> Rows { get; set; } = new();
    public int StanzaRecords { get; set; }
    public int AlreadyImported { get; set; }
}

public class StudyImportResult
{
    public int HymnsImported { get; set; }
    public int StanzasImported { get; set; }
    public int Skipped { get; set; }
}

public partial class DatabaseService
{
    private void EnsureStudyNoteTables()
    {
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS hymn_study_notes (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    text_id INTEGER NOT NULL UNIQUE,
                    tier TEXT,
                    text_version TEXT,
                    overview TEXT,
                    central_theme TEXT,
                    structure_notes TEXT,
                    law_gospel_shape TEXT,
                    scripture_refs TEXT,
                    confessional_notes TEXT,
                    liturgical_use TEXT,
                    historical_notes TEXT,
                    tune_notes TEXT,
                    review_status TEXT NOT NULL DEFAULT 'ai_draft',
                    published INTEGER NOT NULL DEFAULT 1,
                    model TEXT,
                    generated_date TEXT
                );
                CREATE TABLE IF NOT EXISTS hymn_study_stanzas (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    text_id INTEGER NOT NULL,
                    stanza_no INTEGER NOT NULL,
                    incipit TEXT,
                    summary TEXT,
                    theological_analysis TEXT,
                    scripture_allusions TEXT,
                    imagery_and_language TEXT,
                    law_gospel TEXT,
                    doctrinal_themes TEXT,
                    connection_to_previous TEXT,
                    UNIQUE (text_id, stanza_no)
                );";
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Startup must never fail because of an optional feature.
        }
    }

    // A list stored either as a JSON array ["a","b"] or as plain text separated by semicolons.
    private static List<string> ParseStudyList(string? raw)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        var s = raw.Trim();
        if (s.StartsWith("["))
        {
            try
            {
                foreach (var el in JsonDocument.Parse(s).RootElement.EnumerateArray())
                {
                    var v = el.ValueKind == JsonValueKind.String ? el.GetString() : el.GetRawText();
                    if (!string.IsNullOrWhiteSpace(v)) list.Add(v!.Trim());
                }
                return list;
            }
            catch { /* fall through to plain-text split */ }
        }
        foreach (var part in s.Split(';'))
            if (!string.IsNullOrWhiteSpace(part)) list.Add(part.Trim());
        return list;
    }

    private static string Txt(SqliteDataReader r, string col)
    {
        int i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i)) ?? "";
    }

    public StudyNotes? GetStudyNotes(int textId)
    {
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM hymn_study_notes WHERE text_id = $id AND published = 1";
            cmd.Parameters.AddWithValue("$id", textId);
            StudyNotes n;
            using (var r = cmd.ExecuteReader())
            {
                if (!r.Read()) return null;
                n = new StudyNotes
                {
                    TextId = textId,
                    Overview = Txt(r, "overview"),
                    CentralTheme = Txt(r, "central_theme"),
                    Structure = Txt(r, "structure_notes"),
                    LawGospelShape = Txt(r, "law_gospel_shape"),
                    ScriptureRefs = ParseStudyList(Txt(r, "scripture_refs")),
                    ConfessionalNotes = Txt(r, "confessional_notes"),
                    LiturgicalUse = Txt(r, "liturgical_use"),
                    HistoricalNotes = Txt(r, "historical_notes"),
                    TuneNotes = Txt(r, "tune_notes"),
                    ReviewStatus = Txt(r, "review_status"),
                };
            }
            var sc = conn.CreateCommand();
            sc.CommandText = "SELECT * FROM hymn_study_stanzas WHERE text_id = $id ORDER BY stanza_no";
            sc.Parameters.AddWithValue("$id", textId);
            using var sr = sc.ExecuteReader();
            while (sr.Read())
            {
                n.Stanzas.Add(new StudyStanza
                {
                    StanzaNo = Convert.ToInt32(sr.GetValue(sr.GetOrdinal("stanza_no"))),
                    Incipit = Txt(sr, "incipit"),
                    Summary = Txt(sr, "summary"),
                    TheologicalAnalysis = Txt(sr, "theological_analysis"),
                    ScriptureAllusions = ParseStudyList(Txt(sr, "scripture_allusions")),
                    Imagery = Txt(sr, "imagery_and_language"),
                    LawGospel = Txt(sr, "law_gospel"),
                    DoctrinalThemes = ParseStudyList(Txt(sr, "doctrinal_themes")),
                    ConnectionToPrevious = Txt(sr, "connection_to_previous"),
                });
            }
            return n;
        }
        catch
        {
            return null; // tables not there yet: the page simply shows no study notes
        }
    }

    // ── Import from the analysis .jsonl file ────────────────────────────────

    private static string NormTitle(string? s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in (s ?? "").ToLowerInvariant())
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    // Do two author strings share a real name word? ("Martin Luther (1523)" ~ "Martin Luther")
    private static bool AuthorAgree(string? x, string? y)
    {
        static HashSet<string> Words(string? s)
        {
            var skip = new HashSet<string> { "attributed", "saint", "from", "with", "after", "paraphrase", "anonymous", "unknown", "translated", "based", "german", "latin", "hymn", "text" };
            return System.Text.RegularExpressions.Regex.Matches((s ?? "").ToLowerInvariant(), @"[\p{L}]{4,}")
                .Select(m => m.Value).Where(w => !skip.Contains(w)).ToHashSet();
        }
        var a = Words(x); var b = Words(y);
        a.IntersectWith(b);
        return a.Count > 0;
    }

    private static string J(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Null => "",
            _ => v.GetRawText(),   // arrays are kept as JSON text
        };
    }

    private static int JInt(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    public StudyImportPreview PreviewStudyImport(string path)
    {
        var p = new StudyImportPreview { FilePath = path, FileFound = File.Exists(path) };
        if (!p.FileFound) return p;

        var titles = new Dictionary<int, string>();
        var authors = new Dictionary<int, string>();
        var byNorm = new Dictionary<string, List<int>>();       // titles and original-language titles
        var byTitleOnly = new Dictionary<string, List<int>>();  // titles only
        void AddNorm(string? t, int id)
        {
            var n = NormTitle(t);
            if (n.Length == 0) return;
            if (!byNorm.TryGetValue(n, out var l)) byNorm[n] = l = new List<int>();
            if (!l.Contains(id)) l.Add(id);
        }
        using var conn = GetConnection();

        // Hymnal number lookup: which hymn texts carry TLH number N in your database?
        var byTlh = new Dictionary<string, List<int>>();
        try
        {
            var hc = conn.CreateCommand();
            hc.CommandText = @"SELECT thn.text_id, thn.number FROM text_hymnal_numbers thn
                               JOIN hymnals h ON thn.hymnal_id = h.id WHERE UPPER(h.code) = 'TLH'";
            using var hr = hc.ExecuteReader();
            while (hr.Read())
            {
                var key = (hr.IsDBNull(1) ? "" : Convert.ToString(hr.GetValue(1)) ?? "").Trim().TrimStart('0').ToLowerInvariant();
                if (key.Length == 0) continue;
                if (!byTlh.TryGetValue(key, out var l)) byTlh[key] = l = new List<int>();
                l.Add(hr.GetInt32(0));
            }
        }
        catch { /* no hymnal tables: fall back to id/title matching */ }

        var tc = conn.CreateCommand();
        tc.CommandText = "SELECT id, title, author FROM texts";
        using (var r = tc.ExecuteReader())
            while (r.Read())
            {
                var id = r.GetInt32(0);
                var t = r.IsDBNull(1) ? "" : r.GetString(1);
                titles[id] = t;
                authors[id] = r.IsDBNull(2) ? "" : Convert.ToString(r.GetValue(2)) ?? "";
                AddNorm(t, id);
                var tn = NormTitle(t);
                if (tn.Length > 0)
                {
                    if (!byTitleOnly.TryGetValue(tn, out var tl)) byTitleOnly[tn] = tl = new List<int>();
                    tl.Add(id);
                }
            }
        try
        {
            var oc = conn.CreateCommand();
            oc.CommandText = "SELECT id, title_original FROM texts WHERE title_original IS NOT NULL AND title_original <> ''";
            using var orr = oc.ExecuteReader();
            while (orr.Read()) AddNorm(orr.GetString(1), orr.GetInt32(0));
        }
        catch { /* column missing: titles alone are enough */ }

        var existing = new HashSet<int>();
        try
        {
            var ec = conn.CreateCommand();
            ec.CommandText = "SELECT text_id FROM hymn_study_notes";
            using var er = ec.ExecuteReader();
            while (er.Read()) existing.Add(er.GetInt32(0));
        }
        catch { }

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            var type = J(e, "record_type");
            if (type == "stanza_analysis") { p.StanzaRecords++; continue; }
            if (type != "hymn_overview") continue;

            var id = JInt(e, "text_row_id");
            var fileTitle = J(e, "title");
            var row = new StudyImportRow { FileId = id, FileTitle = fileTitle };
            var a = NormTitle(fileTitle);
            titles.TryGetValue(id, out var idTitle);
            var b = NormTitle(idTitle);

            bool Agree(string? dbTitle)
            {
                var d = NormTitle(dbTitle);
                return a.Length > 0 && (a == d || (a.Length >= 8 && d.Length >= 8 && (a.Contains(d) || d.Contains(a))));
            }
            string Name(int tid) => $"#{tid} {titles.GetValueOrDefault(tid, "")}";

            // Hymns in your database with this title, and hymns that carry the file's TLH number.
            // Exact title wins; original-language titles are only a fallback.
            List<int>? sameTitle;
            if (!byTitleOnly.TryGetValue(a, out sameTitle)) byNorm.TryGetValue(a, out sameTitle);
            sameTitle ??= new List<int>();
            List<int> tlhHits = new();
            var vm = System.Text.RegularExpressions.Regex.Match(J(e, "text_version"), @"^\s*TLH\s+(\d+[A-Za-z]?)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (vm.Success && byTlh.TryGetValue(vm.Groups[1].Value.TrimStart('0').ToLowerInvariant(), out var th)) tlhHits = th;
            var tlhAgree = tlhHits.Where(x => NormTitle(titles.GetValueOrDefault(x)) == a).Distinct().ToList();   // exact title first
            if (tlhAgree.Count == 0)
                tlhAgree = tlhHits.Where(x => Agree(titles.GetValueOrDefault(x))).Distinct().ToList();        // then close titles

            if (tlhAgree.Count == 1)
            {
                // TLH number and title point at the same hymn: the safest match there is.
                row.TextId = tlhAgree[0]; row.DbTitle = titles[tlhAgree[0]]; row.Status = "tlh";
            }
            else if (tlhAgree.Count > 1)
            {
                row.DbTitle = string.Join(" | ", tlhAgree.Select(Name)); row.Status = "ambiguous";
            }
            else if (tlhHits.Count > 0)
            {
                // The TLH number belongs to a hymn with a different title. One of the two records is off,
                // so don't guess: unless exactly one hymn has the notes' title, list it for review.
                var fileAuthor = J(e, "author");
                row.FileAuthor = fileAuthor;
                if (sameTitle.Count == 1)
                {
                    row.TextId = sameTitle[0]; row.DbTitle = titles[sameTitle[0]]; row.Status = "title";
                }
                else if (tlhHits.Count == 1 && AuthorAgree(fileAuthor, authors.GetValueOrDefault(tlhHits[0])))
                {
                    row.TextId = tlhHits[0]; row.DbTitle = titles.GetValueOrDefault(tlhHits[0], "");
                    row.DbAuthor = authors.GetValueOrDefault(tlhHits[0], ""); row.Status = "tlhauthor";
                }
                else
                {
                    row.TextId = tlhHits[0]; row.DbTitle = titles.GetValueOrDefault(tlhHits[0], "");
                    row.DbAuthor = authors.GetValueOrDefault(tlhHits[0], "");
                    row.Note = sameTitle.Count == 0 ? "No hymn with the notes' title" : string.Join(" | ", sameTitle.Select(Name));
                    row.Status = "conflict";
                }
            }
            else if (idTitle != null && Agree(idTitle))
            {
                row.TextId = id; row.DbTitle = idTitle; row.Status = "ok";
            }
            else if (sameTitle.Count == 1)
            {
                row.TextId = sameTitle[0]; row.DbTitle = titles[sameTitle[0]]; row.Status = "title";
            }
            else if (sameTitle.Count > 1)
            {
                row.DbTitle = string.Join(" | ", sameTitle.Select(Name)); row.Status = "ambiguous";
            }
            else if (idTitle != null)
            {
                row.TextId = id; row.DbTitle = idTitle; row.Status = "check";
            }
            else row.Status = "missing";
            if (row.TextId > 0 && existing.Contains(row.TextId)) p.AlreadyImported++;
            p.Rows.Add(row);
        }
        return p;
    }

    public StudyImportResult RunStudyImport(string path, bool includeCheck)
    {
        var preview = PreviewStudyImport(path);
        var map = new Dictionary<int, int>();   // id in the notes file -> id in your texts table
        foreach (var r in preview.Rows)
            if (r.Status == "ok" || r.Status == "title" || r.Status == "tlh" || r.Status == "tlhauthor" || (includeCheck && r.Status == "check"))
                map[r.FileId] = r.TextId;

        var result = new StudyImportResult { Skipped = preview.Rows.Count - map.Count };
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();

        var up = conn.CreateCommand();
        up.Transaction = tx;
        // Re-importing refreshes the text but keeps your "published" and "review_status" choices.
        up.CommandText = @"
            INSERT INTO hymn_study_notes
                (text_id, tier, text_version, overview, central_theme, structure_notes, law_gospel_shape,
                 scripture_refs, confessional_notes, liturgical_use, historical_notes, tune_notes,
                 review_status, published, model, generated_date)
            VALUES
                ($tid, $tier, $tv, $ov, $ct, $sn, $lg, $sr, $cn, $lu, $hn, $tn, $rs, 1, $model, $gd)
            ON CONFLICT(text_id) DO UPDATE SET
                tier=excluded.tier, text_version=excluded.text_version, overview=excluded.overview,
                central_theme=excluded.central_theme, structure_notes=excluded.structure_notes,
                law_gospel_shape=excluded.law_gospel_shape, scripture_refs=excluded.scripture_refs,
                confessional_notes=excluded.confessional_notes, liturgical_use=excluded.liturgical_use,
                historical_notes=excluded.historical_notes, tune_notes=excluded.tune_notes,
                model=excluded.model, generated_date=excluded.generated_date";

        var del = conn.CreateCommand();
        del.Transaction = tx;
        del.CommandText = "DELETE FROM hymn_study_stanzas WHERE text_id = $tid";

        var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = @"
            INSERT OR REPLACE INTO hymn_study_stanzas
                (text_id, stanza_no, incipit, summary, theological_analysis, scripture_allusions,
                 imagery_and_language, law_gospel, doctrinal_themes, connection_to_previous)
            VALUES ($tid, $no, $inc, $sum, $ta, $sa, $im, $lg, $dt, $cp)";

        var clearedForStanzas = new HashSet<int>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            var type = J(e, "record_type");
            var fileId = JInt(e, "text_row_id");
            if (!map.TryGetValue(fileId, out var id)) continue;

            if (type == "hymn_overview")
            {
                up.Parameters.Clear();
                up.Parameters.AddWithValue("$tid", id);
                up.Parameters.AddWithValue("$tier", J(e, "tier"));
                up.Parameters.AddWithValue("$tv", J(e, "text_version"));
                up.Parameters.AddWithValue("$ov", J(e, "overview"));
                up.Parameters.AddWithValue("$ct", J(e, "central_theme"));
                up.Parameters.AddWithValue("$sn", J(e, "structure_notes"));
                up.Parameters.AddWithValue("$lg", J(e, "law_gospel_shape"));
                up.Parameters.AddWithValue("$sr", J(e, "scripture_refs"));
                up.Parameters.AddWithValue("$cn", J(e, "confessional_notes"));
                up.Parameters.AddWithValue("$lu", J(e, "liturgical_use"));
                up.Parameters.AddWithValue("$hn", J(e, "historical_notes"));
                up.Parameters.AddWithValue("$tn", J(e, "tune_notes"));
                var rs = J(e, "review_status");
                up.Parameters.AddWithValue("$rs", string.IsNullOrEmpty(rs) ? "ai_draft" : rs);
                up.Parameters.AddWithValue("$model", J(e, "model"));
                up.Parameters.AddWithValue("$gd", J(e, "generated_date"));
                up.ExecuteNonQuery();
                result.HymnsImported++;
            }
            else if (type == "stanza_analysis")
            {
                if (clearedForStanzas.Add(id))
                {
                    del.Parameters.Clear();
                    del.Parameters.AddWithValue("$tid", id);
                    del.ExecuteNonQuery();
                }
                ins.Parameters.Clear();
                ins.Parameters.AddWithValue("$tid", id);
                ins.Parameters.AddWithValue("$no", JInt(e, "stanza_no"));
                ins.Parameters.AddWithValue("$inc", J(e, "incipit"));
                ins.Parameters.AddWithValue("$sum", J(e, "summary"));
                ins.Parameters.AddWithValue("$ta", J(e, "theological_analysis"));
                ins.Parameters.AddWithValue("$sa", J(e, "scripture_allusions"));
                ins.Parameters.AddWithValue("$im", J(e, "imagery_and_language"));
                ins.Parameters.AddWithValue("$lg", J(e, "law_gospel"));
                ins.Parameters.AddWithValue("$dt", J(e, "doctrinal_themes"));
                ins.Parameters.AddWithValue("$cp", J(e, "connection_to_previous"));
                ins.ExecuteNonQuery();
                result.StanzasImported++;
            }
        }
        tx.Commit();
        return result;
    }
}
