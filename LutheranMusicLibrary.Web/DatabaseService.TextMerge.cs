using Microsoft.Data.Sqlite;

// Duplicate hymns (admin step 7).
// - import-data/text_merges.csv: the same hymn stored twice ("Thy Name" / "Your Name", punctuation variants).
//   The duplicate's numbers, tunes, Scripture, notes and so on move to the kept record, and its old address
//   redirects there (text_redirects).
// - import-data/text_translations.csv: different English translations of the same original. They keep their
//   own pages and are linked to each other (text_versions), shown as "Other English versions".
public partial class DatabaseService
{
    // Tables whose rows are one block of content per hymn: if the kept hymn already has some, the duplicate's are dropped
    // rather than added (so a hymn never ends up with two sets of stanzas or two background notes).
    private static readonly HashSet<string> OnePerHymnTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "text_lyrics", "hymn_study_stanzas", "hymn_background_notes", "hymn_study_notes", "hymn_translations", "devotions",
    };

    private void EnsureTextMergeTables()
    {
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = @"CREATE TABLE IF NOT EXISTS text_redirects (slug TEXT PRIMARY KEY, text_id INTEGER NOT NULL);
                          CREATE TABLE IF NOT EXISTS text_versions (text_id INTEGER NOT NULL, other_id INTEGER NOT NULL,
                                                                    PRIMARY KEY (text_id, other_id));";
        c.ExecuteNonQuery();
    }

    // The hymn a retired address now points to, or 0.
    public int GetRedirectTextId(string slug)
    {
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = "SELECT r.text_id FROM text_redirects r JOIN texts t ON t.id = r.text_id WHERE r.slug = $s";
        c.Parameters.AddWithValue("$s", slug);
        var v = c.ExecuteScalar();
        return v == null ? 0 : Convert.ToInt32(v);
    }

    public string? GetTextSlug(int id)
    {
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = "SELECT title FROM texts WHERE id = $id";
        c.Parameters.AddWithValue("$id", id);
        return c.ExecuteScalar() is string t ? HymnSlug(id, t) : null;
    }

    private List<HymnSummary> OtherVersions(SqliteConnection conn, int id)
    {
        var list = new List<HymnSummary>();
        var c = conn.CreateCommand();
        c.CommandText = @"SELECT t.id, t.title, t.translator, t.year FROM text_versions v JOIN texts t ON t.id = v.other_id
                          WHERE v.text_id = $id ORDER BY t.title";
        c.Parameters.AddWithValue("$id", id);
        using var r = c.ExecuteReader();
        while (r.Read())
            list.Add(new HymnSummary
            {
                Id = r.GetInt32(0), Title = r.GetString(1), Source = r.IsDBNull(2) ? "" : r.GetString(2),
                Year = r.IsDBNull(3) ? 0 : (int.TryParse(Convert.ToString(r.GetValue(3)), out var y) ? y : 0),
                Slug = HymnSlug(r.GetInt32(0), r.GetString(1)),
            });
        return list.GroupBy(h => h.Slug).Select(g => g.First()).ToList();
    }

    // ── Preview / run: merges ───────────────────────────────────────────────
    public List<TextMergeRow> PreviewTextMerges(string path)
    {
        var list = new List<TextMergeRow>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        var titles = new Dictionary<int, string>();
        var tc = conn.CreateCommand();
        tc.CommandText = "SELECT id, title FROM texts";
        using (var r = tc.ExecuteReader()) while (r.Read()) titles[r.GetInt32(0)] = r.IsDBNull(1) ? "" : r.GetString(1);
        foreach (var row in ReadCsv(path))
        {
            var m = new TextMergeRow
            {
                MergeId = NInt(Csv(row, "merge_id")) ?? 0, MergeTitle = Csv(row, "merge_title"),
                KeepId = NInt(Csv(row, "keep_id")) ?? 0, KeepTitle = Csv(row, "keep_title"), NewTitle = Csv(row, "new_title"),
                Shared = Csv(row, "shared_numbers"), Reason = Csv(row, "reason"),
            };
            if (m.MergeId == 0 || m.KeepId == 0) continue;
            m.CurMergeTitle = titles.GetValueOrDefault(m.MergeId);
            m.CurKeepTitle = titles.GetValueOrDefault(m.KeepId);
            list.Add(m);
        }
        return list;
    }

    public int RunTextMerges(string path)
    {
        var rows = PreviewTextMerges(path).Where(m => m.Applies).ToList();
        if (rows.Count == 0) return 0;
        using var conn = GetConnection();

        // Every table that points at a hymn, found from the schema so nothing is left pointing at a deleted row.
        var textIdTables = new List<(string Table, List<string> Cols)>();
        var entityTables = new List<(string Table, List<string> Cols)>();
        var tl = conn.CreateCommand();
        tl.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
        var tables = new List<string>();
        using (var r = tl.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
        foreach (var t in tables)
        {
            if (t is "texts" or "text_redirects" or "text_versions") continue;
            var cols = new List<string>();
            var pc = conn.CreateCommand();
            pc.CommandText = $"PRAGMA table_info(\"{t}\")";
            using (var r = pc.ExecuteReader()) while (r.Read()) cols.Add(r.GetString(1));
            if (cols.Contains("text_id")) textIdTables.Add((t, cols));
            else if (cols.Contains("entity_type") && cols.Contains("entity_id")) entityTables.Add((t, cols));
        }
        var textCols = new List<string>();
        var tci = conn.CreateCommand();
        tci.CommandText = "PRAGMA table_info(texts)";
        using (var r = tci.ExecuteReader()) while (r.Read()) textCols.Add(r.GetString(1));

        using var tx = conn.BeginTransaction();
        int Exec(string sql, params (string, object)[] ps)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = sql;
            foreach (var (k, v) in ps) c.Parameters.AddWithValue(k, v);
            return c.ExecuteNonQuery();
        }
        long Scalar(string sql, params (string, object)[] ps)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = sql;
            foreach (var (k, v) in ps) c.Parameters.AddWithValue(k, v);
            return Convert.ToInt64(c.ExecuteScalar() ?? 0);
        }
        string Group(List<string> cols) => string.Join(", ", cols.Where(c => c != "id").Select(c => $"\"{c}\""));

        int n = 0;
        foreach (var m in rows)
        {
            var mid = ("$m", (object)m.MergeId); var kid = ("$k", (object)m.KeepId);

            // Only one main tune: the kept hymn's wins.
            if (textIdTables.Any(t => t.Table == "text_tunes")
                && Scalar("SELECT COUNT(*) FROM text_tunes WHERE text_id = $k AND is_primary = 1", kid) > 0)
                Exec("UPDATE text_tunes SET is_primary = 0 WHERE text_id = $m", mid);

            foreach (var (t, cols) in textIdTables)
            {
                if (OnePerHymnTables.Contains(t)
                    && Scalar($"SELECT COUNT(*) FROM \"{t}\" WHERE text_id = $k", kid) > 0)
                {
                    Exec($"DELETE FROM \"{t}\" WHERE text_id = $m", mid);
                    continue;
                }
                Exec($"UPDATE OR IGNORE \"{t}\" SET text_id = $k WHERE text_id = $m", mid, kid);
                Exec($"DELETE FROM \"{t}\" WHERE text_id = $m", mid);   // rows the kept hymn already had
                Exec($@"DELETE FROM ""{t}"" WHERE text_id = $k AND rowid NOT IN
                        (SELECT MIN(rowid) FROM ""{t}"" WHERE text_id = $k GROUP BY {Group(cols)})", kid);
            }
            foreach (var (t, cols) in entityTables)
            {
                Exec($"UPDATE OR IGNORE \"{t}\" SET entity_id = $k WHERE entity_type = 'text' AND entity_id = $m", mid, kid);
                Exec($"DELETE FROM \"{t}\" WHERE entity_type = 'text' AND entity_id = $m", mid);
                Exec($@"DELETE FROM ""{t}"" WHERE entity_type = 'text' AND entity_id = $k AND rowid NOT IN
                        (SELECT MIN(rowid) FROM ""{t}"" WHERE entity_type = 'text' AND entity_id = $k GROUP BY {Group(cols)})", kid);
            }

            // Fill the kept hymn's empty fields from the duplicate.
            foreach (var col in textCols.Where(c => c is not ("id" or "title")))
                Exec($@"UPDATE texts SET ""{col}"" = (SELECT ""{col}"" FROM texts WHERE id = $m)
                        WHERE id = $k AND (""{col}"" IS NULL OR ""{col}"" = '')", mid, kid);

            // Old addresses keep working.
            Exec("INSERT OR REPLACE INTO text_redirects (slug, text_id) VALUES ($s, $k)", ("$s", Slugify(m.MergeTitle)), kid);
            Exec("UPDATE text_redirects SET text_id = $k WHERE text_id = $m", mid, kid);
            if (m.NewTitle.Length > 0 && m.CurKeepTitle != m.NewTitle)
            {
                Exec("INSERT OR REPLACE INTO text_redirects (slug, text_id) VALUES ($s, $k)", ("$s", Slugify(m.CurKeepTitle ?? "")), kid);
                Exec("UPDATE texts SET title = $t WHERE id = $k", ("$t", m.NewTitle), kid);
                Exec("DELETE FROM text_redirects WHERE slug = $s", ("$s", Slugify(m.NewTitle)));
            }

            // Translation links follow the kept hymn.
            Exec("UPDATE OR IGNORE text_versions SET text_id = $k WHERE text_id = $m", mid, kid);
            Exec("UPDATE OR IGNORE text_versions SET other_id = $k WHERE other_id = $m", mid, kid);
            Exec("DELETE FROM text_versions WHERE text_id = $m OR other_id = $m OR text_id = other_id", mid);

            Exec("DELETE FROM texts WHERE id = $m", mid);
            n++;
        }
        tx.Commit();
        return n;
    }

    // ── Preview / run: translation links ────────────────────────────────────
    public List<TextVersionRow> PreviewTextVersions(string path, string mergePath)
    {
        var list = new List<TextVersionRow>();
        if (!File.Exists(path)) return list;
        // Pairs that name a duplicate follow it to the kept hymn, so this can run before or after the merges.
        var merged = new Dictionary<int, int>();
        if (File.Exists(mergePath))
            foreach (var row in ReadCsv(mergePath))
                if (NInt(Csv(row, "merge_id")) is int a && NInt(Csv(row, "keep_id")) is int b) merged[a] = b;
        using var conn = GetConnection();
        var titles = new Dictionary<int, string>();
        var tc = conn.CreateCommand();
        tc.CommandText = "SELECT id, title FROM texts";
        using (var r = tc.ExecuteReader()) while (r.Read()) titles[r.GetInt32(0)] = r.IsDBNull(1) ? "" : r.GetString(1);
        var have = new HashSet<(int, int)>();
        var hc = conn.CreateCommand();
        hc.CommandText = "SELECT text_id, other_id FROM text_versions";
        using (var r = hc.ExecuteReader()) while (r.Read()) have.Add((r.GetInt32(0), r.GetInt32(1)));
        foreach (var row in ReadCsv(path))
        {
            int a = NInt(Csv(row, "text_id")) ?? 0, b = NInt(Csv(row, "other_id")) ?? 0;
            a = merged.GetValueOrDefault(a, a); b = merged.GetValueOrDefault(b, b);
            if (a == 0 || b == 0 || a == b) continue;
            list.Add(new TextVersionRow
            {
                TextId = a, OtherId = b, Title = titles.GetValueOrDefault(a, Csv(row, "title")),
                OtherTitle = titles.GetValueOrDefault(b, Csv(row, "other_title")), Shared = Csv(row, "shared_numbers"),
                BothExist = titles.ContainsKey(a) && titles.ContainsKey(b), Linked = have.Contains((a, b)),
            });
        }
        return list.GroupBy(v => (Math.Min(v.TextId, v.OtherId), Math.Max(v.TextId, v.OtherId))).Select(g => g.First()).ToList();
    }

    public int RunTextVersions(string path, string mergePath)
    {
        var rows = PreviewTextVersions(path, mergePath).Where(v => v.Applies).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        int n = 0;
        foreach (var v in rows)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = @"INSERT OR IGNORE INTO text_versions (text_id, other_id) VALUES ($a, $b);
                              INSERT OR IGNORE INTO text_versions (text_id, other_id) VALUES ($b, $a);";
            c.Parameters.AddWithValue("$a", v.TextId);
            c.Parameters.AddWithValue("$b", v.OtherId);
            c.ExecuteNonQuery();
            n++;
        }
        tx.Commit();
        return n;
    }
}

public class TextMergeRow
{
    public int MergeId { get; set; }
    public string MergeTitle { get; set; } = "";
    public int KeepId { get; set; }
    public string KeepTitle { get; set; } = "";
    public string NewTitle { get; set; } = "";
    public string Shared { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? CurMergeTitle { get; set; }   // null once the duplicate is gone
    public string? CurKeepTitle { get; set; }
    public bool Done => CurMergeTitle == null && CurKeepTitle != null;
    public bool Applies => CurMergeTitle == MergeTitle && CurKeepTitle != null
                           && (CurKeepTitle == KeepTitle || CurKeepTitle == NewTitle) && MergeId != KeepId;
    public string FinalTitle => NewTitle.Length > 0 ? NewTitle : KeepTitle;
}

public class TextVersionRow
{
    public int TextId { get; set; }
    public int OtherId { get; set; }
    public string Title { get; set; } = "";
    public string OtherTitle { get; set; } = "";
    public string Shared { get; set; } = "";
    public bool BothExist { get; set; }
    public bool Linked { get; set; }
    public bool Applies => BothExist && !Linked;
}
