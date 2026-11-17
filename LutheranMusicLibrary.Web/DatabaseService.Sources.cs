using Microsoft.Data.Sqlite;

// Which published background notes and author profiles cite each work in SourceCatalog.
// Built by scanning the "Sources:" lines; cached for ten minutes because it reads every note.

public class SourceCitation
{
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Detail { get; set; } = "";   // the item as written, e.g. "Hymnary.org, text 'Jesus, my truth, my way'"
}

public class SourceUsage
{
    public SourceEntry Entry { get; set; } = default!;
    public List<SourceCitation> Hymns { get; set; } = new();
    public List<SourceCitation> People { get; set; } = new();
    public int Total => Hymns.Count + People.Count;
}

public class SourcesIndex
{
    public List<SourceUsage> Works { get; set; } = new();
    public List<(string Item, int Count)> Other { get; set; } = new();   // cited items that match no catalog entry
}

public partial class DatabaseService
{
    private static SourcesIndex? _sourcesCache;
    private static DateTime _sourcesCachedAt;

    public SourcesIndex GetSourcesIndex()
    {
        if (_sourcesCache != null && DateTime.UtcNow - _sourcesCachedAt < TimeSpan.FromMinutes(10)) return _sourcesCache;

        var byKey = SourceCatalog.All.ToDictionary(e => e.Key, e => new SourceUsage { Entry = e });
        var other = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void Record(string item, SourceCitation c, bool person)
        {
            var e = SourceCatalog.Match(item);
            if (e == null) { other[item] = other.TryGetValue(item, out var n) ? n + 1 : 1; return; }
            var u = byKey[e.Key];
            var list = person ? u.People : u.Hymns;
            if (list.Any(x => x.Slug == c.Slug)) return;   // one listing per hymn or person
            list.Add(new SourceCitation { Title = c.Title, Slug = c.Slug, Detail = item });
        }

        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT t.title, b.note FROM hymn_background_notes b JOIN texts t ON t.id = b.text_id
                                WHERE b.published = 1";
            using (var r = cmd.ExecuteReader())
                while (r.Read())
                {
                    var title = r.IsDBNull(0) ? "" : r.GetString(0);
                    var note = r.IsDBNull(1) ? "" : r.GetString(1);
                    var (_, sources) = SourceCatalog.SplitNote(note);
                    foreach (var item in SourceCatalog.SplitItems(sources))
                        Record(item, new SourceCitation { Title = title, Slug = Slugify(title) }, false);
                }

            var pc = conn.CreateCommand();
            pc.CommandText = @"SELECT p.name, pp.sources FROM person_profiles pp JOIN people p ON p.id = pp.person_id
                               WHERE pp.published = 1";
            using (var r = pc.ExecuteReader())
                while (r.Read())
                {
                    var name = r.IsDBNull(0) ? "" : r.GetString(0);
                    var json = r.IsDBNull(1) ? "" : r.GetString(1);
                    if (json.Length == 0) continue;
                    var list = System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? new();
                    foreach (var item in list)
                        Record(item.Trim().TrimEnd('.'), new SourceCitation { Title = name, Slug = Slugify(name) }, true);
                }
        }
        catch
        {
            // Tables not there yet: show the catalog with no counts.
        }

        foreach (var u in byKey.Values)
        {
            u.Hymns.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
            u.People.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        }
        var idx = new SourcesIndex
        {
            Works = SourceCatalog.All.Select(e => byKey[e.Key]).ToList(),
            Other = other.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).Select(k => (k.Key, k.Value)).ToList(),
        };
        _sourcesCache = idx;
        _sourcesCachedAt = DateTime.UtcNow;
        return idx;
    }
}
