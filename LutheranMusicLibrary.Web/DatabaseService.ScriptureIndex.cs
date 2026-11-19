using System.Text.Json;
using Microsoft.Data.Sqlite;

// Scripture index: which hymns draw on which Bible passages, and in which stanza.
// Built from import-data/scripture_index.jsonl, which gathers the Scripture references in the Hymn Desk analyses
// (hymn overviews and stanza notes), the Scripture printed with each hymn in The Lutheran Hymnal (1941),
// and the key text in the LCMS Lutheran Hymn Index (2022). References are already parsed into book number,
// chapter and verses, so lookups don't depend on how a book name was abbreviated.

public class ScriptureBookCount
{
    public int BookNumber { get; set; }
    public string Book { get; set; } = "";
    public string Slug { get; set; } = "";
    public int Hymns { get; set; }
    public int References { get; set; }
}

public class ScriptureHymnRef
{
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
    public List<string> Places { get; set; } = new();   // e.g. "3:16 (st. 2)", "3:16-17"
    public bool FromHymnal { get; set; }                 // printed in TLH or the LCMS index, not only our analyses
}

public class ScriptureChapterGroup
{
    public int Chapter { get; set; }
    public List<ScriptureHymnRef> Hymns { get; set; } = new();
}

public class ScriptureBookDetail
{
    public int BookNumber { get; set; }
    public string Book { get; set; } = "";
    public string Slug { get; set; } = "";
    public List<ScriptureChapterGroup> Chapters { get; set; } = new();
}

public class ScriptureImportPreview
{
    public string FilePath { get; set; } = "";
    public bool FileFound { get; set; }
    public int Rows { get; set; }
    public int Hymns { get; set; }
    public int MatchedHymns { get; set; }
    public int MatchedRows { get; set; }
    public int AlreadyImported { get; set; }
    public List<StudyImportRow> Unmatched { get; set; } = new();
}

public partial class DatabaseService
{
    private static void EnsureScriptureIndexTable(SqliteConnection conn)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS hymn_scripture (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                text_id INTEGER NOT NULL,
                book_number INTEGER NOT NULL,
                book TEXT NOT NULL,
                chapter INTEGER NOT NULL,
                verse_start INTEGER,
                verse_end INTEGER,
                reference TEXT NOT NULL,
                stanza_no INTEGER,       -- empty when the reference is for the hymn as a whole
                source TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_hymn_scripture_book ON hymn_scripture(book_number, chapter);
            CREATE INDEX IF NOT EXISTS ix_hymn_scripture_text ON hymn_scripture(text_id);";
        cmd.ExecuteNonQuery();
    }

    private record ScriptureFileRow(string Hymnal, string Number, string Title, int BookNumber, string Book, int Chapter,
                                    int? V1, int? V2, string Reference, int? Stanza, string Source);

    private static List<ScriptureFileRow> ReadScriptureFile(string path)
    {
        var list = new List<ScriptureFileRow>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            int? I(string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            string S(string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            list.Add(new ScriptureFileRow(S("hymnal"), S("number"), S("title"), I("book_number") ?? 0, S("book"), I("chapter") ?? 0,
                I("verse_start"), I("verse_end"), S("reference"), I("stanza_no"), S("source")));
        }
        return list;
    }

    private static readonly HashSet<string> SafeMatch = new() { "tlh", "title", "tlhauthor", "ok" };

    private (Dictionary<(string, string), int> Ids, List<StudyImportRow> Unmatched) MatchScriptureHymns(SqliteConnection conn, List<ScriptureFileRow> rows)
    {
        var matcher = new HymnMatcher(conn);
        var ids = new Dictionary<(string, string), int>();
        var unmatched = new List<StudyImportRow>();
        foreach (var g in rows.GroupBy(r => (r.Hymnal, r.Number)))
        {
            var title = g.First().Title;
            var m = matcher.Match(0, title, "", g.Key.Hymnal, g.Key.Number, new());
            if (m.TextId > 0 && SafeMatch.Contains(m.Status)) ids[g.Key] = m.TextId;
            else unmatched.Add(m);
        }
        return (ids, unmatched);
    }

    public ScriptureImportPreview PreviewScriptureIndex(string path)
    {
        var p = new ScriptureImportPreview { FilePath = path, FileFound = File.Exists(path) };
        if (!p.FileFound) return p;
        var rows = ReadScriptureFile(path);
        using var conn = GetConnection();
        EnsureScriptureIndexTable(conn);
        var (ids, unmatched) = MatchScriptureHymns(conn, rows);
        p.Rows = rows.Count;
        p.Hymns = rows.Select(r => (r.Hymnal, r.Number)).Distinct().Count();
        p.MatchedHymns = ids.Count;
        p.MatchedRows = rows.Count(r => ids.ContainsKey((r.Hymnal, r.Number)));
        p.Unmatched = unmatched;
        var c = conn.CreateCommand();
        c.CommandText = "SELECT COUNT(*) FROM hymn_scripture";
        p.AlreadyImported = Convert.ToInt32(c.ExecuteScalar());
        return p;
    }

    // Replaces the whole table. Rows that point at the same hymn, passage, stanza and source are stored once.
    public int RunScriptureIndexImport(string path)
    {
        var rows = ReadScriptureFile(path);
        using var conn = GetConnection();
        EnsureScriptureIndexTable(conn);
        var (ids, _) = MatchScriptureHymns(conn, rows);
        using var tx = conn.BeginTransaction();
        var del = conn.CreateCommand(); del.Transaction = tx;
        del.CommandText = "DELETE FROM hymn_scripture";
        del.ExecuteNonQuery();
        var seen = new HashSet<(int, string, int?, string)>();
        int n = 0;
        foreach (var r in rows)
        {
            if (!ids.TryGetValue((r.Hymnal, r.Number), out var tid)) continue;
            if (!seen.Add((tid, r.Reference, r.Stanza, r.Source))) continue;
            var cmd = conn.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO hymn_scripture (text_id, book_number, book, chapter, verse_start, verse_end, reference, stanza_no, source)
                                VALUES ($t, $bn, $b, $c, $v1, $v2, $ref, $st, $src)";
            cmd.Parameters.AddWithValue("$t", tid);
            cmd.Parameters.AddWithValue("$bn", r.BookNumber);
            cmd.Parameters.AddWithValue("$b", r.Book);
            cmd.Parameters.AddWithValue("$c", r.Chapter);
            cmd.Parameters.AddWithValue("$v1", (object?)r.V1 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$v2", (object?)r.V2 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ref", r.Reference);
            cmd.Parameters.AddWithValue("$st", (object?)r.Stanza ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$src", r.Source);
            cmd.ExecuteNonQuery();
            n++;
        }
        tx.Commit();
        return n;
    }

    public List<ScriptureBookCount> GetScriptureBooks()
    {
        var list = new List<ScriptureBookCount>();
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT book_number, book, COUNT(DISTINCT text_id), COUNT(*) FROM hymn_scripture
                                GROUP BY book_number, book ORDER BY book_number";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new ScriptureBookCount
                {
                    BookNumber = r.GetInt32(0), Book = r.GetString(1), Slug = Slugify(r.GetString(1)),
                    Hymns = r.GetInt32(2), References = r.GetInt32(3),
                });
        }
        catch { }   // table not imported yet
        return list;
    }

    private static string Place(int chapter, int? v1, int? v2, int? stanza, bool withChapter)
    {
        var s = withChapter ? chapter.ToString() : "";
        if (v1 == null && withChapter) s += " (whole chapter)";
        if (v1 != null) s += (withChapter ? ":" : "v. ") + v1 + (v2 != null && v2 != v1 ? "–" + v2 : "");
        if (stanza != null) s += (s.Length > 0 ? " " : "") + $"(st. {stanza})";
        return s.Length > 0 ? s : "whole chapter";
    }

    // All hymns for one book, by chapter. bookSlug is the slug of the book name, e.g. "1-corinthians".
    public ScriptureBookDetail? GetScriptureBook(string bookSlug)
    {
        try
        {
            using var conn = GetConnection();
            var bc = conn.CreateCommand();
            bc.CommandText = "SELECT DISTINCT book_number, book FROM hymn_scripture";
            int bn = 0; string book = "";
            using (var r = bc.ExecuteReader())
                while (r.Read()) if (Slugify(r.GetString(1)) == bookSlug) { bn = r.GetInt32(0); book = r.GetString(1); }
            if (bn == 0) return null;
            var d = new ScriptureBookDetail { BookNumber = bn, Book = book, Slug = bookSlug };
            foreach (var g in ReadScriptureRows(conn, bn, null).GroupBy(x => x.Chapter).OrderBy(g => g.Key))
                d.Chapters.Add(new ScriptureChapterGroup { Chapter = g.Key, Hymns = GroupByHymn(g, withChapter: true) });
            return d;
        }
        catch { return null; }
    }

    // Hymns for one chapter, for the Bible chapter page.
    public List<ScriptureHymnRef> GetScriptureForChapter(int bookNumber, int chapter)
    {
        try
        {
            using var conn = GetConnection();
            return GroupByHymn(ReadScriptureRows(conn, bookNumber, chapter), withChapter: false);
        }
        catch { return new(); }
    }

    private record ScriptureDbRow(int TextId, string Title, int Chapter, int? V1, int? V2, int? Stanza, string Source);

    private static List<ScriptureDbRow> ReadScriptureRows(SqliteConnection conn, int bookNumber, int? chapter)
    {
        var list = new List<ScriptureDbRow>();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT s.text_id, t.title, s.chapter, s.verse_start, s.verse_end, s.stanza_no, s.source
                            FROM hymn_scripture s JOIN texts t ON t.id = s.text_id
                            WHERE s.book_number = $bn AND ($ch IS NULL OR s.chapter = $ch)
                            ORDER BY s.chapter, s.verse_start, t.title, s.stanza_no";
        cmd.Parameters.AddWithValue("$bn", bookNumber);
        cmd.Parameters.AddWithValue("$ch", (object?)chapter ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new ScriptureDbRow(r.GetInt32(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetInt32(2),
                r.IsDBNull(3) ? null : r.GetInt32(3), r.IsDBNull(4) ? null : r.GetInt32(4),
                r.IsDBNull(5) ? null : r.GetInt32(5), r.IsDBNull(6) ? "" : r.GetString(6)));
        return list;
    }

    // One entry per hymn, ordered by the first verse it draws on; places listed once each.
    private List<ScriptureHymnRef> GroupByHymn(IEnumerable<ScriptureDbRow> rows, bool withChapter)
    {
        return rows.GroupBy(x => x.TextId)
            .Select(g => new ScriptureHymnRef
            {
                TextId = g.Key, Title = g.First().Title, Slug = HymnSlug(g.Key, g.First().Title),
                // A passage listed for the whole hymn is dropped when a stanza note already places it.
                Places = g.Where(x => x.Stanza != null || !g.Any(y => y.Stanza != null && y.Chapter == x.Chapter && y.V1 == x.V1 && y.V2 == x.V2))
                          .OrderBy(x => x.Chapter).ThenBy(x => x.V1 ?? 0).ThenBy(x => x.Stanza ?? 0)
                          .Select(x => Place(x.Chapter, x.V1, x.V2, x.Stanza, withChapter)).Distinct().ToList(),
                FromHymnal = g.Any(x => !x.Source.StartsWith("Hymn Desk")),
            })
            .OrderBy(h => rows.Where(x => x.TextId == h.TextId).Min(x => x.Chapter * 1000 + (x.V1 ?? 0)))
            .ThenBy(h => h.Title)
            .ToList();
    }
}
