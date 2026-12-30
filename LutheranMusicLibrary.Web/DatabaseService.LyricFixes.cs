// Word corrections for hymn stanzas already imported (import-data/lyric_fixes.csv).
// Columns: no (Open Hymnal hymn number), stanza, old, new, reason. In "old" and "new", \n means a line break.
// A row applies only while that stanza still contains the old text exactly once, so a stanza you have already
// corrected by hand (or edited since) is left alone. The stanza's checked/published status is not changed.
public class LyricFix
{
    public string No { get; set; } = "";
    public int Stanza { get; set; }
    public string Old { get; set; } = "";
    public string New { get; set; } = "";
    public string Reason { get; set; } = "";
    public int LyricId { get; set; }
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public string State { get; set; } = "";   // apply, done, changed (old text not found), missing (no such stanza)
}

public partial class DatabaseService
{
    private static string Unescape(string s) => s.Replace("\\n", "\n");

    public List<LyricFix> PreviewLyricFixes(string path)
    {
        var list = new List<LyricFix>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        foreach (var row in ReadCsv(path))
        {
            var f = new LyricFix
            {
                No = Csv(row, "no").Trim(), Stanza = int.TryParse(Csv(row, "stanza"), out var s) ? s : 0,
                Old = Unescape(Csv(row, "old")), New = Unescape(Csv(row, "new")), Reason = Csv(row, "reason"),
            };
            if (f.No.Length == 0 || f.Stanza == 0 || f.Old.Length == 0) continue;
            var c = conn.CreateCommand();
            c.CommandText = @"SELECT l.id, l.text_id, l.content, COALESCE((SELECT title FROM texts WHERE id = l.text_id), '')
                              FROM text_lyrics l WHERE l.source_ref = $ref AND l.stanza_no = $s AND l.is_refrain = 0";
            c.Parameters.AddWithValue("$ref", "no. " + f.No);
            c.Parameters.AddWithValue("$s", f.Stanza);
            using var r = c.ExecuteReader();
            if (!r.Read()) { f.State = "missing"; list.Add(f); continue; }
            f.LyricId = r.GetInt32(0); f.TextId = r.GetInt32(1); f.Content = r.GetString(2); f.Title = r.GetString(3);
            var content = f.Content.Replace("\r\n", "\n");
            var count = CountOf(content, f.Old);
            // A fix whose new text contains its old text (it adds lines) still finds the old text after it has been
            // applied, so it would apply again on every click. Treat it as done once the new text is in the stanza.
            var grows = f.New.Contains(f.Old, StringComparison.Ordinal);
            f.State = grows && content.Contains(f.New, StringComparison.Ordinal) ? "done"
                    : count == 1 ? "apply"
                    : count == 0 && content.Contains(f.New, StringComparison.Ordinal) ? "done"
                    : "changed";
            list.Add(f);
        }
        return list;
    }

    private static int CountOf(string text, string find)
    {
        int n = 0, i = 0;
        while ((i = text.IndexOf(find, i, StringComparison.Ordinal)) >= 0) { n++; i += find.Length; }
        return n;
    }

    public int RunLyricFixes(string path)
    {
        var todo = PreviewLyricFixes(path).Where(f => f.State == "apply").ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var f in todo)
        {
            // Read the stanza again inside the transaction: several rows can fix the same stanza.
            var g = conn.CreateCommand();
            g.Transaction = tx;
            g.CommandText = "SELECT content FROM text_lyrics WHERE id = $id";
            g.Parameters.AddWithValue("$id", f.LyricId);
            var content = ((g.ExecuteScalar() as string) ?? "").Replace("\r\n", "\n");
            if (CountOf(content, f.Old) != 1) continue;
            if (f.New.Contains(f.Old, StringComparison.Ordinal) && content.Contains(f.New, StringComparison.Ordinal)) continue;
            var u = conn.CreateCommand();
            u.Transaction = tx;
            u.CommandText = "UPDATE text_lyrics SET content = $c WHERE id = $id";
            u.Parameters.AddWithValue("$c", content.Replace(f.Old, f.New));
            u.Parameters.AddWithValue("$id", f.LyricId);
            n += u.ExecuteNonQuery();
        }
        tx.Commit();
        return n;
    }
}
