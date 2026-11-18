using Microsoft.Data.Sqlite;

// Step 8 on /admin/hymnal-data: tune names (import-data/tune_fixes.csv).
//   merge  — the same tune stored twice (SCHMUCKE DICH / SCHMÜCKE DICH): everything that points at the duplicate moves
//            to the kept tune, empty fields are filled from the duplicate, and the duplicate is deleted.
//   rename — a misspelled name (SEHWING DICH AUF → SCHWING DICH AUF) or one missing its umlauts.
//   add    — a tune TLH names that the tunes table doesn't have.
//   link   — makes a tune the main tune of a TLH hymn (the old main tune stays linked as another tune).
// Each row applies only while the database still looks the way it did when the file was made.
// A tune whose name changes keeps its old address working through tune_redirects.
public partial class DatabaseService
{
    private void EnsureTuneRedirectTable()
    {
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = "CREATE TABLE IF NOT EXISTS tune_redirects (slug TEXT PRIMARY KEY, tune_id INTEGER NOT NULL)";
        c.ExecuteNonQuery();
    }

    /// <summary>The address a retired tune address now points to, or null.</summary>
    public string? GetTuneRedirect(string slug)
    {
        EnsureTuneRedirectTable();
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = "SELECT t.tune_name FROM tune_redirects r JOIN tunes t ON t.id = r.tune_id WHERE r.slug = $s";
        c.Parameters.AddWithValue("$s", slug);
        return c.ExecuteScalar() is string n ? Slugify(n) : null;
    }

    public List<TuneFixRow> PreviewTuneFixes(string path)
    {
        var list = new List<TuneFixRow>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        var names = new Dictionary<int, string>();
        var tn = conn.CreateCommand();
        tn.CommandText = "SELECT id, tune_name FROM tunes";
        using (var r = tn.ExecuteReader()) while (r.Read()) names[r.GetInt32(0)] = r.GetString(1);
        var byName = names.GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
        var texts = new HashSet<int>();
        var tc = conn.CreateCommand();
        tc.CommandText = "SELECT id FROM texts";
        using (var r = tc.ExecuteReader()) while (r.Read()) texts.Add(r.GetInt32(0));

        var rows = ReadCsv(path).Select(row => new TuneFixRow
        {
            Action = Csv(row, "action").Trim().ToLowerInvariant(), TuneId = NInt(Csv(row, "tune_id")) ?? 0,
            TuneName = Csv(row, "tune_name"), KeepId = NInt(Csv(row, "keep_id")) ?? 0, NewName = Csv(row, "new_name").Trim(),
            TextId = NInt(Csv(row, "text_id")) ?? 0, Title = Csv(row, "title"), Tlh = Csv(row, "tlh"),
            FilePrimary = Csv(row, "current_primary"), Reason = Csv(row, "reason"),
        }).ToList();
        // Names that will exist once the renames and adds in this file run, so links can be previewed.
        var pending = new HashSet<string>(rows.Where(r => r.Action is "add" or "rename" or "merge" && r.NewName.Length > 0).Select(r => r.NewName), StringComparer.OrdinalIgnoreCase);

        foreach (var a in rows)
        {
            a.CurName = names.GetValueOrDefault(a.TuneId);
            a.CurKeepName = names.GetValueOrDefault(a.KeepId);
            switch (a.Action)
            {
                case "merge":
                    a.Done = a.CurName == null && a.CurKeepName != null;
                    a.Applies = a.CurName == a.TuneName && a.CurKeepName != null && a.TuneId != a.KeepId;
                    break;
                case "rename":
                    a.Done = a.CurName == a.NewName;
                    a.Applies = a.CurName == a.TuneName && a.NewName.Length > 0 && !byName.ContainsKey(a.NewName);
                    break;
                case "add":
                    a.Done = byName.ContainsKey(a.NewName);
                    a.Applies = a.NewName.Length > 0 && !a.Done;
                    break;
                case "link":
                    if (!texts.Contains(a.TextId)) break;
                    var tid = byName.GetValueOrDefault(a.NewName);
                    var p = conn.CreateCommand();
                    p.CommandText = @"SELECT t.tune_name, tt.tune_id FROM text_tunes tt JOIN tunes t ON t.id = tt.tune_id
                                      WHERE tt.text_id = $x AND tt.is_primary = 1 ORDER BY t.tune_name";
                    p.Parameters.AddWithValue("$x", a.TextId);
                    var prim = new List<(string Name, int Id)>();
                    using (var r = p.ExecuteReader()) while (r.Read()) prim.Add((r.GetString(0), r.GetInt32(1)));
                    a.NowPrimary = string.Join("; ", prim.Select(x => x.Name));
                    a.Done = tid > 0 && prim.Count == 1 && prim[0].Id == tid;
                    a.Applies = !a.Done && (tid > 0 || pending.Contains(a.NewName)) && a.NowPrimary == a.FilePrimary;
                    break;
            }
            list.Add(a);
        }
        return list;
    }

    public int RunTuneFixes(string path)
    {
        var rows = PreviewTuneFixes(path).Where(a => a.Applies).ToList();
        if (rows.Count == 0) return 0;
        EnsureTuneRedirectTable();
        using var conn = GetConnection();

        var tuneIdTables = new List<(string Table, List<string> Cols)>();
        var entityTables = new List<(string Table, List<string> Cols)>();
        var tl = conn.CreateCommand();
        tl.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
        var tables = new List<string>();
        using (var r = tl.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
        foreach (var t in tables)
        {
            if (t is "tunes" or "tune_redirects") continue;
            var cols = new List<string>();
            var pc = conn.CreateCommand();
            pc.CommandText = $"PRAGMA table_info(\"{t}\")";
            using (var r = pc.ExecuteReader()) while (r.Read()) cols.Add(r.GetString(1));
            if (cols.Contains("tune_id")) tuneIdTables.Add((t, cols));
            else if (cols.Contains("entity_type") && cols.Contains("entity_id")) entityTables.Add((t, cols));
        }
        var tuneCols = new List<string>();
        var tci = conn.CreateCommand();
        tci.CommandText = "PRAGMA table_info(tunes)";
        using (var r = tci.ExecuteReader()) while (r.Read()) tuneCols.Add(r.GetString(1));

        using var tx = conn.BeginTransaction();
        int Exec(string sql, params (string, object)[] ps)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = sql;
            foreach (var (k, v) in ps) c.Parameters.AddWithValue(k, v);
            return c.ExecuteNonQuery();
        }
        object? Scalar(string sql, params (string, object)[] ps)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = sql;
            foreach (var (k, v) in ps) c.Parameters.AddWithValue(k, v);
            return c.ExecuteScalar();
        }
        string Group(List<string> cols) => string.Join(", ", cols.Where(c => c != "id").Select(c => $"\"{c}\""));
        void Rename(int id, string from, string to)
        {
            Exec("UPDATE tunes SET tune_name = $n WHERE id = $i", ("$n", to), ("$i", id));
            if (Slugify(from) != Slugify(to))
                Exec("INSERT OR REPLACE INTO tune_redirects (slug, tune_id) VALUES ($s, $i)", ("$s", Slugify(from)), ("$i", id));
            Exec("DELETE FROM tune_redirects WHERE slug = $s", ("$s", Slugify(to)));
        }

        int n = 0;
        foreach (var a in rows.Where(r => r.Action == "merge"))
        {
            var mid = ("$m", (object)a.TuneId); var kid = ("$k", (object)a.KeepId);
            // A hymn linked to both keeps one link, and stays "main" if either was.
            Exec(@"UPDATE text_tunes SET is_primary = 1 WHERE tune_id = $k AND text_id IN
                   (SELECT text_id FROM text_tunes WHERE tune_id = $m AND is_primary = 1)", mid, kid);
            foreach (var (t, cols) in tuneIdTables)
            {
                Exec($"UPDATE OR IGNORE \"{t}\" SET tune_id = $k WHERE tune_id = $m", mid, kid);
                Exec($"DELETE FROM \"{t}\" WHERE tune_id = $m", mid);
                Exec($@"DELETE FROM ""{t}"" WHERE tune_id = $k AND rowid NOT IN
                        (SELECT MIN(rowid) FROM ""{t}"" WHERE tune_id = $k GROUP BY {Group(cols)})", kid);
            }
            foreach (var (t, cols) in entityTables)
            {
                Exec($"UPDATE OR IGNORE \"{t}\" SET entity_id = $k WHERE entity_type = 'tune' AND entity_id = $m", mid, kid);
                Exec($"DELETE FROM \"{t}\" WHERE entity_type = 'tune' AND entity_id = $m", mid);
                Exec($@"DELETE FROM ""{t}"" WHERE entity_type = 'tune' AND entity_id = $k AND rowid NOT IN
                        (SELECT MIN(rowid) FROM ""{t}"" WHERE entity_type = 'tune' AND entity_id = $k GROUP BY {Group(cols)})", kid);
            }
            foreach (var col in tuneCols.Where(c => c is not ("id" or "tune_name")))
                Exec($@"UPDATE tunes SET ""{col}"" = (SELECT ""{col}"" FROM tunes WHERE id = $m)
                        WHERE id = $k AND (""{col}"" IS NULL OR ""{col}"" = '')", mid, kid);
            Exec("UPDATE tune_redirects SET tune_id = $k WHERE tune_id = $m", mid, kid);
            Exec("DELETE FROM tunes WHERE id = $m", mid);
            var keepName = a.CurKeepName!;
            if (a.NewName.Length > 0 && a.NewName != keepName) { Rename(a.KeepId, keepName, a.NewName); keepName = a.NewName; }
            if (Slugify(a.TuneName) != Slugify(keepName))
                Exec("INSERT OR REPLACE INTO tune_redirects (slug, tune_id) VALUES ($s, $k)", ("$s", Slugify(a.TuneName)), kid);
            n++;
        }
        foreach (var a in rows.Where(r => r.Action == "rename")) { Rename(a.TuneId, a.TuneName, a.NewName); n++; }
        foreach (var a in rows.Where(r => r.Action == "add"))
        {
            if (Scalar("SELECT id FROM tunes WHERE tune_name = $n COLLATE NOCASE", ("$n", a.NewName)) != null) continue;
            Exec("INSERT INTO tunes (tune_name) VALUES ($n)", ("$n", a.NewName));
            n++;
        }
        foreach (var a in rows.Where(r => r.Action == "link"))
        {
            if (Scalar("SELECT id FROM tunes WHERE tune_name = $n COLLATE NOCASE", ("$n", a.NewName)) is not long tid) continue;
            var x = ("$x", (object)a.TextId); var t = ("$t", (object)tid);
            Exec("UPDATE text_tunes SET is_primary = 0 WHERE text_id = $x AND tune_id != $t", x, t);
            Exec("INSERT OR IGNORE INTO text_tunes (text_id, tune_id, is_primary) VALUES ($x, $t, 1)", x, t);
            Exec("UPDATE text_tunes SET is_primary = 1 WHERE text_id = $x AND tune_id = $t", x, t);
            n++;
        }
        tx.Commit();
        return n;
    }
}

public class TuneFixRow
{
    public string Action { get; set; } = "";    // merge | rename | add | link
    public int TuneId { get; set; }
    public string TuneName { get; set; } = "";
    public int KeepId { get; set; }
    public string NewName { get; set; } = "";
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Tlh { get; set; } = "";
    public string FilePrimary { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? CurName { get; set; }
    public string? CurKeepName { get; set; }
    public string NowPrimary { get; set; } = "";
    public bool Done { get; set; }
    public bool Applies { get; set; }
}
