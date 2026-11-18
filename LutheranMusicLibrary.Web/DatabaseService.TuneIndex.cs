using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

// Tune index: which tune The Lutheran Hymnal (1941) prints for each hymn, and the tune notes from the Hymn Desk analyses.
// Loaded from import-data/tune_index.jsonl into tune_index. Each row is linked to a tune (tunes.id, by name) and a
// hymn (texts.id, by hymnal number and title) where they can be found; unmatched rows are kept so the index is complete.

public class TuneIndexHymn
{
    public string Hymnal { get; set; } = "";
    public string Number { get; set; } = "";
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";     // empty when the hymn isn't in texts
}

public class TuneIndexEntry
{
    public string TuneName { get; set; } = "";
    public string TuneSlug { get; set; } = "";  // empty when the tune isn't in tunes
    public string Meter { get; set; } = "";
    public string Composer { get; set; } = "";
    public List<TuneIndexHymn> Hymns { get; set; } = new();
}

public class TuneIndexNote
{
    public string Hymnal { get; set; } = "";
    public string Number { get; set; } = "";
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Note { get; set; } = "";
}

public class TuneIndexImportPreview
{
    public string FilePath { get; set; } = "";
    public bool FileFound { get; set; }
    public int Rows { get; set; }
    public int Tunes { get; set; }
    public int TunesMatched { get; set; }
    public int HymnsMatched { get; set; }
    public int Notes { get; set; }
    public int AlreadyImported { get; set; }
    public List<string> UnmatchedTunes { get; set; } = new();
}

public partial class DatabaseService
{
    private static void EnsureTuneIndexTable(SqliteConnection conn)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS tune_index (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                tune_name TEXT NOT NULL,
                tune_key TEXT NOT NULL,
                tune_id INTEGER,          -- tunes.id when found by name
                composer TEXT,
                hymnal TEXT,
                number TEXT,
                title TEXT,
                text_id INTEGER,          -- texts.id when found
                note TEXT,                -- tune note from a Hymn Desk analysis (empty for plain index rows)
                source TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_tune_index_tune ON tune_index(tune_id);
            CREATE INDEX IF NOT EXISTS ix_tune_index_key ON tune_index(tune_key);";
        cmd.ExecuteNonQuery();
    }

    // 'WIE SCHÖN LEUCHTET', 'Wie schoen leuchtet' and 'WIE SCHON LEUCHTET' all become 'WIE SCHOEN LEUCHTET'; 'SAINT' becomes 'ST'.
    public static string TuneKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var t = name.ToUpperInvariant().Replace("Ä", "AE").Replace("Ö", "OE").Replace("Ü", "UE").Replace("ß", "SS");
        var sb = new StringBuilder();
        foreach (var c in t.Normalize(NormalizationForm.FormD))
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(c);
        t = Regex.Replace(sb.ToString(), "[^A-Z0-9 ]", " ");
        t = Regex.Replace(t, @"\bSAINT\b", "ST");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    private record TuneFileRow(string Tune, string Key, string Composer, string Hymnal, string Number, string Title, string Note, string Source);

    private static List<TuneFileRow> ReadTuneFile(string path)
    {
        var list = new List<TuneFileRow>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            string S(string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            list.Add(new TuneFileRow(S("tune"), TuneKey(S("tune")), S("composer"), S("hymnal"), S("number"), S("title"), S("note"), S("source")));
        }
        return list;
    }

    private static Dictionary<string, int> TuneIdsByKey(SqliteConnection conn)
    {
        var map = new Dictionary<string, int>();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, tune_name FROM tunes ORDER BY id";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var k = TuneKey(r.IsDBNull(1) ? "" : r.GetString(1));
            if (k.Length > 0 && !map.ContainsKey(k)) map[k] = r.GetInt32(0);
        }
        return map;
    }

    private Dictionary<(string, string), int> MatchTuneIndexHymns(SqliteConnection conn, List<TuneFileRow> rows)
    {
        var matcher = new HymnMatcher(conn);
        var ids = new Dictionary<(string, string), int>();
        foreach (var g in rows.GroupBy(r => (r.Hymnal, r.Number)))
        {
            var m = matcher.Match(0, g.First().Title, "", g.Key.Hymnal, g.Key.Number, new());
            if (m.TextId > 0 && SafeMatch.Contains(m.Status)) ids[g.Key] = m.TextId;
        }
        return ids;
    }

    public TuneIndexImportPreview PreviewTuneIndex(string path)
    {
        var p = new TuneIndexImportPreview { FilePath = path, FileFound = File.Exists(path) };
        if (!p.FileFound) return p;
        var rows = ReadTuneFile(path);
        using var conn = GetConnection();
        EnsureTuneIndexTable(conn);
        var tunes = TuneIdsByKey(conn);
        var hymns = MatchTuneIndexHymns(conn, rows);
        var keys = rows.GroupBy(r => r.Key).ToList();
        p.Rows = rows.Count;
        p.Tunes = keys.Count;
        p.TunesMatched = keys.Count(k => tunes.ContainsKey(k.Key));
        p.UnmatchedTunes = keys.Where(k => !tunes.ContainsKey(k.Key)).Select(k => k.First().Tune).OrderBy(x => x).ToList();
        p.HymnsMatched = hymns.Count;
        p.Notes = rows.Count(r => r.Note.Length > 0);
        var c = conn.CreateCommand();
        c.CommandText = "SELECT COUNT(*) FROM tune_index";
        p.AlreadyImported = Convert.ToInt32(c.ExecuteScalar());
        return p;
    }

    // Replaces the whole table.
    public int RunTuneIndexImport(string path)
    {
        var rows = ReadTuneFile(path);
        using var conn = GetConnection();
        EnsureTuneIndexTable(conn);
        var tunes = TuneIdsByKey(conn);
        var hymns = MatchTuneIndexHymns(conn, rows);
        using var tx = conn.BeginTransaction();
        var del = conn.CreateCommand(); del.Transaction = tx;
        del.CommandText = "DELETE FROM tune_index";
        del.ExecuteNonQuery();
        foreach (var r in rows)
        {
            var cmd = conn.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO tune_index (tune_name, tune_key, tune_id, composer, hymnal, number, title, text_id, note, source)
                                VALUES ($n, $k, $tid, $c, $h, $num, $t, $txt, $note, $src)";
            cmd.Parameters.AddWithValue("$n", r.Tune);
            cmd.Parameters.AddWithValue("$k", r.Key);
            cmd.Parameters.AddWithValue("$tid", tunes.TryGetValue(r.Key, out var tid) ? tid : DBNull.Value);
            cmd.Parameters.AddWithValue("$c", r.Composer);
            cmd.Parameters.AddWithValue("$h", r.Hymnal);
            cmd.Parameters.AddWithValue("$num", r.Number);
            cmd.Parameters.AddWithValue("$t", r.Title);
            cmd.Parameters.AddWithValue("$txt", hymns.TryGetValue((r.Hymnal, r.Number), out var x) ? x : DBNull.Value);
            cmd.Parameters.AddWithValue("$note", r.Note);
            cmd.Parameters.AddWithValue("$src", r.Source);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return rows.Count;
    }

    private record TuneIndexDbRow(string Tune, string Key, int? TuneId, string TuneDbName, string Meter, string Composer,
                                  string Hymnal, string Number, string Title, string HymnTitle, string Note, int TextId);

    private static List<TuneIndexDbRow> ReadTuneIndexRows(SqliteConnection conn, int? tuneId)
    {
        var list = new List<TuneIndexDbRow>();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT ti.tune_name, ti.tune_key, ti.tune_id, tu.tune_name, tu.meter, ti.composer, ti.hymnal, ti.number, ti.title, t.title, ti.note, t.id
                            FROM tune_index ti
                            LEFT JOIN tunes tu ON tu.id = ti.tune_id
                            LEFT JOIN texts t ON t.id = ti.text_id
                            WHERE ($tid IS NULL OR ti.tune_id = $tid)";
        cmd.Parameters.AddWithValue("$tid", (object?)tuneId ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        string G(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i)) ?? "";
        while (r.Read())
            list.Add(new TuneIndexDbRow(G(0), G(1), r.IsDBNull(2) ? null : r.GetInt32(2), G(3), G(4), G(5), G(6), G(7), G(8), G(9), G(10), r.IsDBNull(11) ? 0 : r.GetInt32(11)));
        return list;
    }

    private static int NumberSort(string n) => int.TryParse(Regex.Match(n, @"\d+").Value, out var v) ? v : 0;

    // The whole index, alphabetical by tune name: each tune with its meter, composer or source, and the hymns set to it.
    public List<TuneIndexEntry> GetTuneIndex()
    {
        try
        {
            using var conn = GetConnection();
            return ReadTuneIndexRows(conn, null)
                .GroupBy(x => x.Key)
                .Select(g =>
                {
                    var first = g.FirstOrDefault(x => x.Note.Length == 0) ?? g.First();
                    return new TuneIndexEntry
                    {
                        TuneName = first.TuneId != null && first.TuneDbName.Length > 0 ? first.TuneDbName : first.Tune,
                        TuneSlug = first.TuneId != null ? Slugify(first.TuneDbName) : "",
                        Meter = first.Meter,
                        Composer = g.Select(x => x.Composer).FirstOrDefault(c => c.Length > 0) ?? "",
                        Hymns = g.GroupBy(x => (x.Hymnal, x.Number))
                                 .Select(h => new TuneIndexHymn
                                 {
                                     Hymnal = h.Key.Hymnal, Number = h.Key.Number,
                                     Title = h.First().Title,
                                     Slug = h.First().HymnTitle.Length > 0 ? HymnSlug(h.First().TextId, h.First().HymnTitle) : "",
                                 })
                                 .OrderBy(h => h.Hymnal != "TLH").ThenBy(h => NumberSort(h.Number)).ToList(),
                    };
                })
                .OrderBy(e => TuneKey(e.TuneName))
                .ToList();
        }
        catch { return new(); }   // not imported yet
    }

    // For a tune page: the TLH hymns printed with this tune, and the tune notes from the analyses.
    public (List<TuneIndexHymn> Hymns, List<TuneIndexNote> Notes) GetTuneIndexForTune(int tuneId)
    {
        try
        {
            using var conn = GetConnection();
            var rows = ReadTuneIndexRows(conn, tuneId);
            var hymns = rows.Where(x => x.Hymnal == "TLH")
                .GroupBy(x => (x.Hymnal, x.Number))
                .Select(h => new TuneIndexHymn
                {
                    Hymnal = h.Key.Hymnal, Number = h.Key.Number, Title = h.First().Title,
                    Slug = h.First().HymnTitle.Length > 0 ? HymnSlug(h.First().TextId, h.First().HymnTitle) : "",
                })
                .OrderBy(h => NumberSort(h.Number)).ToList();
            var notes = rows.Where(x => x.Note.Length > 0)
                .Select(x => new TuneIndexNote
                {
                    Hymnal = x.Hymnal, Number = x.Number, Title = x.Title, Note = x.Note,
                    Slug = x.HymnTitle.Length > 0 ? HymnSlug(x.TextId, x.HymnTitle) : "",
                })
                .OrderBy(n => n.Hymnal != "TLH").ThenBy(n => NumberSort(n.Number)).ToList();
            return (hymns, notes);
        }
        catch { return (new(), new()); }
    }
}
