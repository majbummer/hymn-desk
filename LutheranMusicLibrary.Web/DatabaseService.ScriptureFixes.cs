// Scripture references on hymn pages (scripture_refs) that can't exist or can't be read
// (import-data/scripture_fixes.csv): psalm numbers labeled Exodus, typos, a misread Sirach,
// several references in one entry, and entries that aren't references at all.
public partial class DatabaseService
{
    public List<ScriptureFixRow> PreviewScriptureFixes(string path)
    {
        var list = new List<ScriptureFixRow>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        var now = new Dictionary<int, (int TextId, string Ref)>();
        var c = conn.CreateCommand();
        c.CommandText = "SELECT id, entity_id, reference FROM scripture_refs WHERE entity_type = 'text'";
        using (var r = c.ExecuteReader())
            while (r.Read()) now[r.GetInt32(0)] = (r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2));
        foreach (var row in ReadCsv(path))
        {
            var f = new ScriptureFixRow
            {
                RefId = NInt(Csv(row, "ref_id")) ?? 0, Title = Csv(row, "title"), Old = Csv(row, "old_reference"),
                New = Csv(row, "new_reference"), Action = Csv(row, "action"), Reason = Csv(row, "reason"),
            };
            if (f.RefId == 0) continue;
            if (now.TryGetValue(f.RefId, out var cur)) { f.Exists = true; f.TextId = cur.TextId; f.Current = cur.Ref; }
            list.Add(f);
        }
        return list;
    }

    public int RunScriptureFixes(string path)
    {
        var rows = PreviewScriptureFixes(path).Where(f => f.Applies).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var f in rows)
        {
            var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM scripture_refs WHERE id = $id AND reference = $old";
            del.Parameters.AddWithValue("$id", f.RefId);
            del.Parameters.AddWithValue("$old", f.Old);
            if (del.ExecuteNonQuery() == 0) continue;
            // A fix replaces the entry (several entries if it held more than one reference), unless the hymn already has it.
            foreach (var r in f.NewRefs)
            {
                var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = @"INSERT INTO scripture_refs (entity_type, entity_id, reference)
                                    SELECT 'text', $t, $r WHERE NOT EXISTS
                                    (SELECT 1 FROM scripture_refs WHERE entity_type = 'text' AND entity_id = $t AND reference = $r)";
                ins.Parameters.AddWithValue("$t", f.TextId);
                ins.Parameters.AddWithValue("$r", r);
                ins.ExecuteNonQuery();
            }
            n++;
        }
        tx.Commit();
        return n;
    }
}

public class ScriptureFixRow
{
    public int RefId { get; set; }
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Old { get; set; } = "";
    public string New { get; set; } = "";
    public string Action { get; set; } = "";   // fix | remove
    public string Reason { get; set; } = "";
    public bool Exists { get; set; }
    public string Current { get; set; } = "";
    public List<string> NewRefs => New.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
    public bool Done => !Exists;
    public bool Applies => Exists && Current == Old && (Action == "remove" || (Action == "fix" && NewRefs.Count > 0));
}
