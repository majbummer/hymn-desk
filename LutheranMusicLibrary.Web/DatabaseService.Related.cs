using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

// Related hymns for the hymn page: the same tune, more by the same author, and the same Scripture.
// Built only on the signals that hold up in this database: a hymn's primary tune (with matching meter),
// visible author records, and Scripture references matched on book and chapter. Seasons and themes are
// left out because they are too broad ("General use" covers two thirds of the hymns).
public partial class DatabaseService
{
    private const int RelatedPerSection = 6;

    private RelatedHymns GetRelated(SqliteConnection conn, HymnDetail d)
    {
        var rel = new RelatedHymns();
        var exclude = SameHymnIds(conn, d);

        // 1. Same tune: hymns whose primary tune is this hymn's primary tune, with the same meter where both are known.
        var primary = d.Tunes.FirstOrDefault(t => t.IsPrimary) ?? (d.Tunes.Count == 1 ? d.Tunes[0] : null);
        if (primary != null)
        {
            var c = conn.CreateCommand();
            c.CommandText = @"SELECT t.id, t.title, t.author, t.year, t.meter FROM text_tunes tt
                              JOIN texts t ON t.id = tt.text_id
                              WHERE tt.tune_id = $tune AND tt.is_primary = 1 AND t.id != $id
                              ORDER BY t.title";
            c.Parameters.AddWithValue("$tune", primary.Id);
            c.Parameters.AddWithValue("$id", d.Id);
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                if (exclude.Contains(r.GetInt32(0))) continue;
                var meter = r.IsDBNull(4) ? "" : r.GetString(4);
                if (!MetersAgree(d.Meter, meter)) continue;
                rel.SameTune.Add(Summary(r));
            }
            rel.TuneName = primary.TuneName;
            rel.TuneSlug = Slugify(primary.TuneName);
            rel.SameTune = Dedupe(rel.SameTune);
        }

        // 2. More by the same author (each visible person in the credit).
        foreach (var part in d.AuthorParts.Where(p => p.Slug != null))
        {
            var c = conn.CreateCommand();
            c.CommandText = @"SELECT id, title, author, year, meter FROM texts
                              WHERE id != $id AND (author = $n OR author LIKE $n || ' (%' OR author LIKE $n || ',%'
                                 OR author LIKE $n || ';%' OR author LIKE $n || ' and %' OR author LIKE '% and ' || $n)
                              ORDER BY title";
            c.Parameters.AddWithValue("$id", d.Id);
            c.Parameters.AddWithValue("$n", part.Name);
            var list = new List<HymnSummary>();
            using (var r = c.ExecuteReader())
                while (r.Read()) if (!exclude.Contains(r.GetInt32(0))) list.Add(Summary(r));
            list = Dedupe(list);
            if (list.Count > 0)
                rel.ByAuthor.Add(new RelatedGroup { Name = part.Name, Slug = part.Slug!, Total = list.Count, Hymns = list.Take(RelatedPerSection).ToList() });
        }

        // 3. Same Scripture: hymns sharing at least two book-and-chapter references, most shared first.
        var mine = d.ScriptureRefs.Select(ChapterKey).Where(k => k != null).Select(k => k!).ToHashSet();
        if (mine.Count > 0)
        {
            var shared = new Dictionary<int, HashSet<string>>();
            var c = conn.CreateCommand();
            c.CommandText = "SELECT entity_id, reference FROM scripture_refs WHERE entity_type = 'text' AND entity_id != $id";
            c.Parameters.AddWithValue("$id", d.Id);
            using (var r = c.ExecuteReader())
                while (r.Read())
                {
                    var k = ChapterKey(r.GetString(1));
                    if (k == null || !mine.Contains(k) || exclude.Contains(r.GetInt32(0))) continue;
                    if (!shared.TryGetValue(r.GetInt32(0), out var set)) shared[r.GetInt32(0)] = set = new();
                    set.Add(k);
                }
            var top = shared.Where(kv => kv.Value.Count >= 2).OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key).Take(RelatedPerSection * 3).ToList();
            var byId = new Dictionary<int, HymnSummary>();
            if (top.Count > 0)
            {
                var q = conn.CreateCommand();
                q.CommandText = $"SELECT id, title, author, year, meter FROM texts WHERE id IN ({string.Join(",", top.Select(t => t.Key))})";
                using var r = q.ExecuteReader();
                while (r.Read()) byId[r.GetInt32(0)] = Summary(r);
            }
            foreach (var (tid, keys) in top)
            {
                if (!byId.TryGetValue(tid, out var h)) continue;
                h.Source = string.Join(", ", keys.OrderBy(k => k));
                rel.SameScripture.Add(h);
            }
            rel.SameScripture = Dedupe(rel.SameScripture).Take(RelatedPerSection).ToList();
        }

        rel.TuneTotal = rel.SameTune.Count;
        rel.SameTune = rel.SameTune.Take(RelatedPerSection).ToList();
        return rel;
    }

    private HymnSummary Summary(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(0), Title = r.GetString(1), Author = r.IsDBNull(2) ? "" : r.GetString(2),
        Year = r.IsDBNull(3) ? 0 : (int.TryParse(Convert.ToString(r.GetValue(3)), out var y) ? y : 0),
        Meter = r.IsDBNull(4) ? "" : r.GetString(4), Slug = HymnSlug(r.GetInt32(0), r.GetString(1)),
    };

    // The same hymn is sometimes in the table more than once under a slightly different title;
    // anything that shares a hymnal number with this hymn is treated as the same hymn.
    private static HashSet<int> SameHymnIds(SqliteConnection conn, HymnDetail d)
    {
        var ids = new HashSet<int> { d.Id };
        var c = conn.CreateCommand();
        c.CommandText = @"SELECT DISTINCT b.text_id FROM text_hymnal_numbers a
                          JOIN text_hymnal_numbers b ON b.hymnal_id = a.hymnal_id AND b.number = a.number
                          WHERE a.text_id = $id";
        c.Parameters.AddWithValue("$id", d.Id);
        using var r = c.ExecuteReader();
        while (r.Read()) ids.Add(r.GetInt32(0));
        return ids;
    }

    // One entry per page (two rows with the same title share a page).
    private static List<HymnSummary> Dedupe(List<HymnSummary> list) =>
        list.GroupBy(h => h.Slug).Select(g => g.First()).ToList();

    private static string MeterKey(string m)
    {
        m = (m ?? "").ToUpperInvariant().Trim();
        if (m.Length == 0) return "";
        if (m.StartsWith("L.M.") || m.StartsWith("LM")) m = m.Contains("D") ? "8888D" : "8888";
        else if (m.StartsWith("C.M.") || m.StartsWith("CM")) m = m.Contains("D") ? "8686D" : "8686";
        else if (m.StartsWith("S.M.") || m.StartsWith("SM")) m = m.Contains("D") ? "6686D" : "6686";
        return Regex.Replace(m, @"[^0-9D]", "");
    }

    private static bool MetersAgree(string a, string b)
    {
        var x = MeterKey(a); var y = MeterKey(b);
        return x.Length == 0 || y.Length == 0 || x == y;
    }

    private static readonly Dictionary<string, string> BookNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gen"] = "Genesis", ["ex"] = "Exodus", ["exod"] = "Exodus", ["lev"] = "Leviticus", ["num"] = "Numbers",
        ["deut"] = "Deuteronomy", ["josh"] = "Joshua", ["judg"] = "Judges", ["sam"] = "Samuel", ["kgs"] = "Kings",
        ["chron"] = "Chronicles", ["neh"] = "Nehemiah", ["ps"] = "Psalm", ["psa"] = "Psalm", ["psalms"] = "Psalm",
        ["prov"] = "Proverbs", ["eccl"] = "Ecclesiastes", ["eccles"] = "Ecclesiastes", ["song"] = "Song of Solomon",
        ["isa"] = "Isaiah", ["jer"] = "Jeremiah", ["lam"] = "Lamentations", ["ezek"] = "Ezekiel", ["dan"] = "Daniel",
        ["hos"] = "Hosea", ["mic"] = "Micah", ["hab"] = "Habakkuk", ["zeph"] = "Zephaniah", ["hag"] = "Haggai",
        ["zech"] = "Zechariah", ["mal"] = "Malachi",
        ["matt"] = "Matthew", ["mt"] = "Matthew", ["mk"] = "Mark", ["lk"] = "Luke", ["jn"] = "John",
        ["rom"] = "Romans", ["cor"] = "Corinthians", ["gal"] = "Galatians", ["eph"] = "Ephesians",
        ["phil"] = "Philippians", ["col"] = "Colossians", ["thess"] = "Thessalonians", ["tim"] = "Timothy",
        ["tit"] = "Titus", ["philem"] = "Philemon", ["heb"] = "Hebrews", ["jas"] = "James", ["pet"] = "Peter",
        ["rev"] = "Revelation", ["revelations"] = "Revelation",
    };

    // "Heb. 9:14" and "Hebrews 9:11-15" both become "Hebrews 9"; anything unreadable is skipped.
    private static string? ChapterKey(string reference)
    {
        var m = Regex.Match(reference ?? "", @"^\s*([1-3]\s*)?([A-Za-z][A-Za-z ]*?)\.?\s+(\d{1,3})\s*:\s*\d");
        if (!m.Success) return null;
        var book = m.Groups[2].Value.Trim();
        if (BookNames.TryGetValue(book, out var full)) book = full;
        var num = m.Groups[1].Value.Trim();
        var ch = int.Parse(m.Groups[3].Value);
        if (book == "Psalm" ? ch > 150 : ch > 66) return null;
        return (num.Length > 0 ? num + " " : "") + book + " " + ch;
    }
}

public class RelatedHymns
{
    public string TuneName { get; set; } = "";
    public string TuneSlug { get; set; } = "";
    public int TuneTotal { get; set; }
    public List<HymnSummary> SameTune { get; set; } = new();
    public List<RelatedGroup> ByAuthor { get; set; } = new();
    public List<HymnSummary> SameScripture { get; set; } = new();
    public bool Any => SameTune.Count + ByAuthor.Count + SameScripture.Count > 0;
}

public class RelatedGroup
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public int Total { get; set; }
    public List<HymnSummary> Hymns { get; set; } = new();
}
