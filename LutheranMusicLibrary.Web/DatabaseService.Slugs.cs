using Microsoft.Data.Sqlite;

// Hymn addresses. A hymn's address is its title made into a slug ("/hymns/joyous-light-of-heavenly-glory").
// When two different hymns share a title, the main one (in the most hymnals) keeps the plain address and
// each other one gets its id on the end ("/hymns/joyous-light-of-heavenly-glory-1909"), so every hymn has
// a page of its own. The list of shared titles is rebuilt every minute, so admin changes show up quickly.
public partial class DatabaseService
{
    private static readonly object SlugLock = new();
    private static Dictionary<string, List<(int Id, string Title, string Author)>> _sharedSlugs = new();
    private static DateTime _sharedSlugsBuilt = DateTime.MinValue;

    private Dictionary<string, List<(int Id, string Title, string Author)>> SharedSlugs()
    {
        lock (SlugLock)
        {
            if (DateTime.UtcNow - _sharedSlugsBuilt < TimeSpan.FromMinutes(1)) return _sharedSlugs;
            var all = new Dictionary<string, List<(int Id, string Title, string Author, int Books)>>();
            using var conn = GetConnection();
            var c = conn.CreateCommand();
            c.CommandText = @"SELECT t.id, t.title, COALESCE(t.author, ''),
                                     (SELECT COUNT(*) FROM text_hymnal_numbers n WHERE n.text_id = t.id)
                              FROM texts t";
            using (var r = c.ExecuteReader())
                while (r.Read())
                {
                    var s = Slugify(r.GetString(1));
                    if (!all.TryGetValue(s, out var l)) all[s] = l = new();
                    l.Add((r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetInt32(3)));
                }
            // Main hymn first: in the most hymnals, then the oldest record.
            _sharedSlugs = all.Where(kv => kv.Value.Count > 1).ToDictionary(kv => kv.Key,
                kv => kv.Value.OrderByDescending(x => x.Books).ThenBy(x => x.Id).Select(x => (x.Id, x.Title, x.Author)).ToList());
            _sharedSlugsBuilt = DateTime.UtcNow;
            return _sharedSlugs;
        }
    }

    /// <summary>The address of one hymn: its title slug, with its id added when another hymn shares the title.</summary>
    public string HymnSlug(int id, string title)
    {
        var s = Slugify(title);
        return SharedSlugs().TryGetValue(s, out var l) && l[0].Id != id && l.Any(x => x.Id == id) ? $"{s}-{id}" : s;
    }

    /// <summary>The hymn at an address: the main hymn for a shared title, or the one whose id ends the address.</summary>
    private int HymnIdForSlug(string slug)
    {
        if (SharedSlugs().TryGetValue(slug, out var l)) return l[0].Id;
        var dash = slug.LastIndexOf('-');
        if (dash > 0 && int.TryParse(slug[(dash + 1)..], out var id)
            && SharedSlugs().TryGetValue(slug[..dash], out var l2) && l2.Skip(1).Any(x => x.Id == id))
            return id;
        return 0;
    }

    /// <summary>Other hymns with the same title as this one, for the note at the top of the hymn page.</summary>
    public List<HymnSummary> SameTitleHymns(int id, string title)
    {
        var s = Slugify(title);
        if (!SharedSlugs().TryGetValue(s, out var l) || !l.Any(x => x.Id == id)) return new();
        return l.Where(x => x.Id != id).Select(x => new HymnSummary { Id = x.Id, Title = x.Title, Author = x.Author, Slug = HymnSlug(x.Id, x.Title) }).ToList();
    }
}
