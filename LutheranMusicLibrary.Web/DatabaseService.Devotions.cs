using Microsoft.Data.Sqlite;

// Hymn devotions: short original devotions, linked to hymn texts through the
// text_devotions table (the same pattern as text_tunes and text_hymnal_numbers).
// The tables are created automatically at startup, so no manual SQL is needed.
// A devotion only appears on the site when its "published" column is 1.

public class DevotionHymn
{
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
}

public class DevotionSummary
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Scripture { get; set; } = "";
    public string Season { get; set; } = "";
    public string Excerpt { get; set; } = "";
    public List<DevotionHymn> Hymns { get; set; } = new();
}

public class DevotionDetail : DevotionSummary
{
    public string Body { get; set; } = "";
}

public partial class DatabaseService
{
    private void EnsureDevotionTables()
    {
        try
        {
            using var conn = GetConnection();

            // Never create tables inside an empty or wrong database file; that
            // would only hide the real problem.
            var check = conn.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='texts'";
            if (Convert.ToInt32(check.ExecuteScalar()) == 0) return;

            var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS devotions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    title TEXT NOT NULL,
                    scripture TEXT,
                    season TEXT,
                    body TEXT NOT NULL DEFAULT '',
                    published INTEGER NOT NULL DEFAULT 0,
                    created_at TEXT DEFAULT CURRENT_TIMESTAMP
                );
                CREATE TABLE IF NOT EXISTS text_devotions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    text_id INTEGER NOT NULL,
                    devotion_id INTEGER NOT NULL,
                    UNIQUE (text_id, devotion_id)
                );";
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Startup must never fail because of an optional feature.
        }
    }

    private static string MakeExcerpt(string body, int max = 220)
    {
        var flat = System.Text.RegularExpressions.Regex.Replace(body ?? "", @"\s+", " ").Trim();
        if (flat.Length <= max) return flat;
        var cut = flat.Substring(0, max);
        var space = cut.LastIndexOf(' ');
        return (space > 120 ? cut.Substring(0, space) : cut) + "…";
    }

    private static Dictionary<int, List<DevotionHymn>> LoadDevotionHymns(SqliteConnection conn)
    {
        var map = new Dictionary<int, List<DevotionHymn>>();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT td.devotion_id, t.id, t.title
                            FROM text_devotions td JOIN texts t ON t.id = td.text_id
                            ORDER BY t.title";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var devotionId = r.GetInt32(0);
            if (!map.TryGetValue(devotionId, out var list)) map[devotionId] = list = new List<DevotionHymn>();
            var title = r.IsDBNull(2) ? "" : r.GetString(2);
            list.Add(new DevotionHymn { TextId = r.GetInt32(1), Title = title, Slug = Slugify(title) });
        }
        return map;
    }

    private static DevotionDetail ReadDevotion(SqliteDataReader r)
    {
        var title = Safe(r, "title");
        var body = Safe(r, "body");
        return new DevotionDetail
        {
            Id = SafeInt(r, "id"),
            Title = title,
            Slug = Slugify(title),
            Scripture = Safe(r, "scripture"),
            Season = Safe(r, "season"),
            Body = body,
            Excerpt = MakeExcerpt(body),
        };
    }

    public List<DevotionSummary> GetDevotions()
    {
        var list = new List<DevotionSummary>();
        try
        {
            using var conn = GetConnection();
            var hymns = LoadDevotionHymns(conn);
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, title, scripture, season, body FROM devotions WHERE published = 1 ORDER BY title";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var d = ReadDevotion(r);
                if (hymns.TryGetValue(d.Id, out var h)) d.Hymns = h;
                list.Add(d);
            }
        }
        catch (SqliteException) { }
        return list;
    }

    public DevotionDetail? GetDevotionBySlug(string slug)
    {
        try
        {
            using var conn = GetConnection();
            var hymns = LoadDevotionHymns(conn);
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, title, scripture, season, body FROM devotions WHERE published = 1 ORDER BY id";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var d = ReadDevotion(r);
                if (d.Slug != slug) continue;
                if (hymns.TryGetValue(d.Id, out var h)) d.Hymns = h;
                return d;
            }
        }
        catch (SqliteException) { }
        return null;
    }

    public List<DevotionSummary> GetDevotionsForHymn(int textId)
    {
        var list = new List<DevotionSummary>();
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT d.id, d.title, d.scripture, d.season, d.body
                                FROM devotions d JOIN text_devotions td ON td.devotion_id = d.id
                                WHERE td.text_id = $id AND d.published = 1
                                ORDER BY d.title";
            cmd.Parameters.AddWithValue("$id", textId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(ReadDevotion(r));
        }
        catch (SqliteException) { }
        return list;
    }

    public List<string> GetDevotionSitemapUrls()
    {
        var urls = new List<string>();
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT title FROM devotions WHERE published = 1";
            using var r = cmd.ExecuteReader();
            while (r.Read()) urls.Add($"/devotions/{Slugify(r.GetString(0))}");
        }
        catch (SqliteException) { }
        return urls;
    }
}
