using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

// Background research notes: the story behind a hymn (who wrote it, where it was first printed, how it was used).
// One row per hymn text in hymn_background_notes. Shown on the hymn page only while published = 1.
// On import, a note is published only if it is marked "Story found" or "Nothing more found" and carries no
// "from memory" / "check" / "verify" / "FLAG" markers; everything else is saved hidden (published = 0)
// so you can check it in admin and switch it on.

public class BackgroundNote
{
    public int TextId { get; set; }
    public string Body { get; set; } = "";
    public string Sources { get; set; } = "";
    public string ReviewStatus { get; set; } = "ai_draft";
    public bool IsDraft => string.Equals(ReviewStatus, "ai_draft", StringComparison.OrdinalIgnoreCase);
}

public partial class DatabaseService
{
    private static readonly Regex BackgroundFlags =
        new(@"from memory|\bcheck\b|\bverify\b|\bFLAG\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private void EnsureBackgroundTables()
    {
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS hymn_background_notes (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    text_id INTEGER NOT NULL UNIQUE,
                    title TEXT,
                    research_status TEXT,
                    researched_date TEXT,
                    note TEXT,
                    earlier_summary TEXT,
                    review_status TEXT NOT NULL DEFAULT 'ai_draft',
                    published INTEGER NOT NULL DEFAULT 0
                );";
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Startup must never fail because of an optional feature.
        }
    }

    public BackgroundNote? GetBackgroundNote(int textId)
    {
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT note, review_status FROM hymn_background_notes WHERE text_id = $id AND published = 1";
            cmd.Parameters.AddWithValue("$id", textId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            var note = r.IsDBNull(0) ? "" : r.GetString(0);
            if (string.IsNullOrWhiteSpace(note)) return null;

            var b = new BackgroundNote { TextId = textId, ReviewStatus = r.IsDBNull(1) ? "ai_draft" : r.GetString(1) };
            var i = note.LastIndexOf("Sources:", StringComparison.Ordinal);
            if (i > 0)
            {
                b.Body = note.Substring(0, i).Trim();
                b.Sources = note.Substring(i + "Sources:".Length).Trim();
            }
            else b.Body = note.Trim();
            return b;
        }
        catch
        {
            return null;
        }
    }

    // Other hymnals from "TLH 2, LW 207" or "LSB 395; LW 73" (the primary hymnal's own entry is skipped).
    private static List<(string, string)> OtherHymnalsFromText(string? hymnals, string primary = "TLH")
    {
        var list = new List<(string, string)>();
        foreach (var part in (hymnals ?? "").Split(',', ';'))
        {
            var m = Regex.Match(part.Trim(), @"^([A-Za-z][A-Za-z0-9]*)\s+(\d+[A-Za-z]?)$");
            if (m.Success && !m.Groups[1].Value.Equals(primary, StringComparison.OrdinalIgnoreCase))
                list.Add((m.Groups[1].Value, m.Groups[2].Value));
        }
        return list;
    }

    // The hymnal a background note is filed under: its TLH number, or (for hymns not in TLH) its LSB number.
    private static (string Code, string Number) BackgroundHymnal(JsonElement e)
    {
        var tlh = J(e, "tlh_number");
        if (tlh.Length > 0) return ("TLH", tlh);
        var lsb = J(e, "lsb_number");
        return lsb.Length > 0 ? ("LSB", lsb) : ("TLH", "");
    }

    public StudyImportPreview PreviewBackgroundImport(string path)
    {
        var p = new StudyImportPreview { FilePath = path, FileFound = File.Exists(path) };
        if (!p.FileFound) return p;

        using var conn = GetConnection();
        var matcher = new HymnMatcher(conn);

        var existing = new HashSet<int>();
        try
        {
            var ec = conn.CreateCommand();
            ec.CommandText = "SELECT text_id FROM hymn_background_notes";
            using var er = ec.ExecuteReader();
            while (er.Read()) existing.Add(er.GetInt32(0));
        }
        catch { }

        var claimed = new Dictionary<int, int>();   // target text id -> file id that claimed it first
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            p.StanzaRecords++;   // counts every note in the file

            var status = J(e, "research_status");
            var note = J(e, "note");
            var (code, number) = BackgroundHymnal(e);
            var row = matcher.Match(JInt(e, "text_row_id"), J(e, "title"), J(e, "author"),
                                    code, number, OtherHymnalsFromText(J(e, "hymnals"), code));
            row.ResearchStatus = status;
            row.Flagged = BackgroundFlags.IsMatch(note);
            // "Nothing more found" notes say plainly what is and isn't known, so they can be shown too.
            row.Publish = (status == "Story found" || status == "Nothing more found") && !row.Flagged;

            if (row.TextId > 0 && (row.Status == "ok" || row.Status == "tlh" || row.Status == "title" || row.Status == "tlhauthor"))
            {
                if (claimed.TryGetValue(row.TextId, out var first))
                {
                    row.Note = $"same hymn as the notes for file id {first}";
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

    public StudyImportResult RunBackgroundImport(string path, bool includeCheck)
    {
        var preview = PreviewBackgroundImport(path);
        var eligible = new Dictionary<int, StudyImportRow>();   // file id -> row
        foreach (var r in preview.Rows)
            if (r.Status == "ok" || r.Status == "title" || r.Status == "tlh" || r.Status == "tlhauthor" || (includeCheck && r.Status == "check"))
                eligible[r.FileId] = r;

        var result = new StudyImportResult { Skipped = preview.Rows.Count - eligible.Count };
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        var up = conn.CreateCommand();
        up.Transaction = tx;
        // Re-importing refreshes the text but keeps your "published" and "review_status" choices.
        up.CommandText = @"
            INSERT INTO hymn_background_notes
                (text_id, title, research_status, researched_date, note, earlier_summary, review_status, published)
            VALUES ($tid, $title, $rs, $rd, $note, $es, 'ai_draft', $pub)
            ON CONFLICT(text_id) DO UPDATE SET
                title=excluded.title, research_status=excluded.research_status, researched_date=excluded.researched_date,
                note=excluded.note, earlier_summary=excluded.earlier_summary";

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            if (!eligible.TryGetValue(JInt(e, "text_row_id"), out var row)) continue;

            up.Parameters.Clear();
            up.Parameters.AddWithValue("$tid", row.TextId);
            up.Parameters.AddWithValue("$title", J(e, "title"));
            up.Parameters.AddWithValue("$rs", J(e, "research_status"));
            up.Parameters.AddWithValue("$rd", J(e, "researched_date"));
            up.Parameters.AddWithValue("$note", J(e, "note"));
            up.Parameters.AddWithValue("$es", J(e, "earlier_summary"));
            up.Parameters.AddWithValue("$pub", row.Publish ? 1 : 0);
            up.ExecuteNonQuery();
            result.HymnsImported++;
        }
        tx.Commit();
        return result;
    }
}
