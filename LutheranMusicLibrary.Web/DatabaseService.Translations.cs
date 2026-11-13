using System.Text.Json;

// Original first line and the English translations of a hymn, as listed in Julian's Dictionary of Hymnology (1907).
// One row per hymn text in hymn_translations. Shown on the hymn page only while published = 1.
// translations_json holds [{ "first_line", "translator", "year", "tlh_basis" }, ...].

public class HymnTranslation
{
    public string FirstLine { get; set; } = "";
    public string Translator { get; set; } = "";
    public int? Year { get; set; }
    public bool TlhBasis { get; set; }   // the version The Lutheran Hymnal's text is based on
}

public class HymnTranslations
{
    public int TextId { get; set; }
    public string OriginalFirstLine { get; set; } = "";
    public string OriginalLanguage { get; set; } = "";
    public bool Complete { get; set; }
    public string Source { get; set; } = "";
    public List<HymnTranslation> Items { get; set; } = new();
}

public partial class DatabaseService
{
    private void EnsureTranslationTables()
    {
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS hymn_translations (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    text_id INTEGER NOT NULL UNIQUE,
                    title TEXT,
                    original_first_line TEXT,
                    original_language TEXT,
                    translations_json TEXT,
                    complete INTEGER NOT NULL DEFAULT 0,
                    source TEXT,
                    published INTEGER NOT NULL DEFAULT 1
                );";
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Startup must never fail because of an optional feature.
        }
    }

    public HymnTranslations? GetHymnTranslations(int textId)
    {
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT original_first_line, original_language, translations_json, complete, source
                                FROM hymn_translations WHERE text_id = $id AND published = 1";
            cmd.Parameters.AddWithValue("$id", textId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;

            var t = new HymnTranslations
            {
                TextId = textId,
                OriginalFirstLine = r.IsDBNull(0) ? "" : r.GetString(0),
                OriginalLanguage = r.IsDBNull(1) ? "" : r.GetString(1),
                Complete = !r.IsDBNull(3) && r.GetInt64(3) == 1,
                Source = r.IsDBNull(4) ? "" : r.GetString(4),
            };
            var json = r.IsDBNull(2) ? "" : r.GetString(2);
            if (!string.IsNullOrWhiteSpace(json))
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    var item = new HymnTranslation { FirstLine = J(e, "first_line"), Translator = J(e, "translator") };
                    if (e.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number) item.Year = y.GetInt32();
                    item.TlhBasis = e.TryGetProperty("tlh_basis", out var b) && b.ValueKind == JsonValueKind.True;
                    if (item.FirstLine.Length > 0) t.Items.Add(item);
                }
            }
            // Oldest first, so the list reads as a history of the hymn in English.
            t.Items = t.Items.OrderBy(i => i.Year ?? 9999).ToList();
            return t.OriginalFirstLine.Length == 0 && t.Items.Count == 0 ? null : t;
        }
        catch
        {
            return null;
        }
    }

    public StudyImportPreview PreviewTranslationImport(string path)
    {
        var p = new StudyImportPreview { FilePath = path, FileFound = File.Exists(path) };
        if (!p.FileFound) return p;

        using var conn = GetConnection();
        var matcher = new HymnMatcher(conn);

        var existing = new HashSet<int>();
        try
        {
            var ec = conn.CreateCommand();
            ec.CommandText = "SELECT text_id FROM hymn_translations";
            using var er = ec.ExecuteReader();
            while (er.Read()) existing.Add(er.GetInt32(0));
        }
        catch { }

        var claimed = new Dictionary<int, int>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            p.StanzaRecords++;

            var row = matcher.Match(JInt(e, "text_row_id"), J(e, "title"), J(e, "author"),
                                    "TLH", J(e, "tlh_number"), OtherHymnalsFromText(J(e, "hymnals"), "TLH"));
            row.Publish = true;
            if (row.TextId > 0 && (row.Status == "ok" || row.Status == "tlh" || row.Status == "title" || row.Status == "tlhauthor"))
            {
                if (claimed.TryGetValue(row.TextId, out var first))
                {
                    row.Note = $"same hymn as the entry for file id {first}";
                    row.Status = "ambiguous";
                }
                else
                {
                    claimed[row.TextId] = row.FileId;
                    if (existing.Contains(row.TextId)) p.AlreadyImported++;
                }
            }
            p.Rows.Add(row);
        }
        return p;
    }

    public StudyImportResult RunTranslationImport(string path, bool includeCheck)
    {
        var preview = PreviewTranslationImport(path);
        var eligible = new Dictionary<int, StudyImportRow>();
        foreach (var r in preview.Rows)
            if (r.Status == "ok" || r.Status == "title" || r.Status == "tlh" || r.Status == "tlhauthor" || (includeCheck && r.Status == "check"))
                eligible[r.FileId] = r;

        var result = new StudyImportResult { Skipped = preview.Rows.Count - eligible.Count };
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        var up = conn.CreateCommand();
        up.Transaction = tx;
        // Re-importing refreshes the lists but keeps your "published" choice.
        up.CommandText = @"
            INSERT INTO hymn_translations
                (text_id, title, original_first_line, original_language, translations_json, complete, source, published)
            VALUES ($tid, $title, $orig, $lang, $tr, $complete, $src, 1)
            ON CONFLICT(text_id) DO UPDATE SET
                title=excluded.title, original_first_line=excluded.original_first_line,
                original_language=excluded.original_language, translations_json=excluded.translations_json,
                complete=excluded.complete, source=excluded.source";

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            if (!eligible.TryGetValue(JInt(e, "text_row_id"), out var row)) continue;

            up.Parameters.Clear();
            up.Parameters.AddWithValue("$tid", row.TextId);
            up.Parameters.AddWithValue("$title", J(e, "title"));
            up.Parameters.AddWithValue("$orig", J(e, "original_first_line"));
            up.Parameters.AddWithValue("$lang", J(e, "original_language"));
            up.Parameters.AddWithValue("$tr", e.TryGetProperty("translations", out var tr) ? tr.GetRawText() : "[]");
            up.Parameters.AddWithValue("$complete", e.TryGetProperty("complete", out var c) && c.ValueKind == JsonValueKind.True ? 1 : 0);
            up.Parameters.AddWithValue("$src", J(e, "source"));
            up.ExecuteNonQuery();
            result.HymnsImported++;
        }
        tx.Commit();
        return result;
    }
}
