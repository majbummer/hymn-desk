using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

// Church-year data: which hymns LCMS Worship's published hymn-suggestion lists put on which Sundays and feasts
// (one-year and three-year series, 2014–2026), plus the official LSB Hymn of the Day list.
// Stored in hymn_church_year (one row per hymn per service per list, matched to texts.id).
// Read by the hymn page ("In the Church Year") and the lectionary Sunday page ("Suggested by LCMS Worship").
// Rebuilt from import-data/lectionary_placements.jsonl and hymn_of_the_day_official.csv on /admin/import-church-year.

public class ChurchYearDay
{
    public string DayKey { get; set; } = "";
    public string Series { get; set; } = "";      // "one-year" or "three-year"
    public int Times { get; set; }                // how many of the lists suggested it for this day
    public bool Official { get; set; }            // on the official LSB Hymn of the Day list for this day
}

public class ChurchYearSuggestion
{
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
    public int Times { get; set; }
    public int Lists { get; set; }
    public string Slots { get; set; } = "";
    public bool Official { get; set; }
}

public class ChurchYearImportPreview
{
    public bool FileFound { get; set; }
    public string FilePath { get; set; } = "";
    public int Placements { get; set; }
    public int Matched { get; set; }
    public int OfficialRows { get; set; }
    public int OfficialMatched { get; set; }
    public int AlreadyImported { get; set; }
    public List<(string Hymnal, string Number, string Title, int Count)> Unmatched { get; set; } = new();
}

public partial class DatabaseService
{
    private void EnsureChurchYearTables()
    {
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS hymn_church_year (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    text_id INTEGER NOT NULL,
                    series TEXT NOT NULL,          -- 'one-year', 'three-year A/B/C', or 'official'
                    church_year TEXT,              -- e.g. '2023-24'; empty for the official list
                    day_key TEXT NOT NULL,         -- e.g. 'Advent 3', 'Trinity 9', 'Proper 12'
                    day_label TEXT,
                    slot TEXT,                     -- Entrance, Of the Day, Distribution, Closing, ...
                    hymnal TEXT,
                    number TEXT,
                    stanzas TEXT,
                    alternative INTEGER NOT NULL DEFAULT 0,
                    lectionary_years TEXT,         -- official list: which three-year years (A, B, C)
                    source TEXT
                );
                CREATE INDEX IF NOT EXISTS ix_hymn_church_year_text ON hymn_church_year(text_id);
                CREATE INDEX IF NOT EXISTS ix_hymn_church_year_day ON hymn_church_year(day_key, series);";
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Startup must never fail because of an optional feature.
        }
    }

    // ── Day keys ────────────────────────────────────────────────────────────
    // The lectionary table names Sundays one way ("Third Sunday in Advent"), the lists another ("Advent 3").
    // DayKeyFromName turns a lectionary Sunday name into the key used in hymn_church_year.

    private static readonly string[] Ordinals =
    {
        "zeroth", "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth",
        "eleventh", "twelfth", "thirteenth", "fourteenth", "fifteenth", "sixteenth", "seventeenth", "eighteenth",
        "nineteenth", "twentieth", "twenty-first", "twenty-second", "twenty-third", "twenty-fourth",
        "twenty-fifth", "twenty-sixth", "twenty-seventh",
    };

    public static string DayKeyFromName(string? name)
    {
        var low = (name ?? "").ToLowerInvariant().Replace('’', '\'');
        var proper = Regex.Match(low, @"proper\s*(\d+)");
        if (proper.Success) return "Proper " + proper.Groups[1].Value;

        (string Pattern, string Key)[] fixedDays =
        {
            ("christmas eve", "Christmas Eve"), ("midnight", "Christmas Midnight"), ("christmas dawn", "Christmas Dawn"),
            ("christmas day", "Christmas Day"), ("nativity of our lord", "Christmas Day"),
            ("circumcision", "Circumcision and Name of Jesus"), ("name of jesus", "Circumcision and Name of Jesus"),
            ("baptism of our lord", "Baptism of Our Lord"), ("transfiguration", "Transfiguration"),
            ("epiphany of our lord", "Epiphany"), ("ash wednesday", "Ash Wednesday"),
            ("palm sunday", "Palm Sunday"), ("sunday of the passion", "Palm Sunday"),
            ("maundy thursday", "Maundy Thursday"), ("holy thursday", "Maundy Thursday"), ("good friday", "Good Friday"),
            ("easter vigil", "Easter Vigil"), ("vigil of easter", "Easter Vigil"), ("easter sunrise", "Easter Sunrise"),
            ("easter day", "Easter Day"), ("resurrection of our lord", "Easter Day"),
            ("ascension", "Ascension"), ("day of pentecost", "Pentecost"), ("holy trinity", "Holy Trinity"),
            ("christ the king", "Proper 29"), ("last sunday", "Last Sunday of the Church Year"),
            ("reformation", "Reformation"), ("all saints", "All Saints"), ("thanksgiving", "Thanksgiving"),
        };
        foreach (var (pattern, key) in fixedDays)
            if (low.Contains(pattern)) return key;

        var m = Regex.Match(low, @"([a-z-]+) sunday (?:in|of|after) (?:the )?(advent|lent|easter|epiphany|christmas|trinity|pentecost)");
        if (m.Success)
        {
            var n = Array.IndexOf(Ordinals, m.Groups[1].Value);
            var season = char.ToUpperInvariant(m.Groups[2].Value[0]) + m.Groups[2].Value[1..];
            if (n > 0) return $"{season} {n}";
        }
        return (name ?? "").Trim();
    }

    // Keys that mean the same day in the lists (e.g. the three-year "Epiphany 1" is the Baptism of Our Lord).
    private static List<string> DayKeyAliases(string key) => key switch
    {
        "Baptism of Our Lord" => new() { "Baptism of Our Lord", "Epiphany 1" },
        "Proper 29" => new() { "Proper 29", "Last Sunday of the Church Year" },
        "Last Sunday of the Church Year" => new() { "Proper 29", "Last Sunday of the Church Year" },
        _ => new() { key },
    };

    // ── Reading ─────────────────────────────────────────────────────────────

    public List<ChurchYearDay> GetChurchYearForHymn(int textId)
    {
        var list = new List<ChurchYearDay>();
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT day_key,
                       CASE WHEN series LIKE 'three-year%' THEN 'three-year' ELSE series END AS s,
                       COUNT(DISTINCT CASE WHEN series <> 'official' THEN source || church_year END) AS times,
                       MAX(CASE WHEN series = 'official' THEN 1 ELSE 0 END) AS official
                FROM hymn_church_year WHERE text_id = $id
                GROUP BY day_key, s";
            cmd.Parameters.AddWithValue("$id", textId);
            var rows = new Dictionary<(string, string), ChurchYearDay>();
            var official = new HashSet<string>();
            using (var r = cmd.ExecuteReader())
                while (r.Read())
                {
                    var key = r.GetString(0); var series = r.GetString(1);
                    if (series == "official") { official.Add(key); continue; }
                    rows[(key, series)] = new ChurchYearDay { DayKey = key, Series = series, Times = r.GetInt32(2) };
                }
            foreach (var key in official)
            {
                var hit = rows.Values.Where(d => d.DayKey == key).ToList();
                if (hit.Count == 0) rows[(key, "official")] = new ChurchYearDay { DayKey = key, Series = "", Official = true };
                foreach (var d in hit) d.Official = true;
            }
            list = rows.Values.OrderByDescending(d => d.Official).ThenByDescending(d => d.Times).ThenBy(d => d.DayKey).ToList();
        }
        catch { }
        return list;
    }

    // Hymns the LCMS Worship lists suggested for one lectionary Sunday, most often suggested first.
    public (List<ChurchYearSuggestion> Hymns, int Lists) GetChurchYearForSunday(string yearCycle, string sundayName)
    {
        var hymns = new List<ChurchYearSuggestion>();
        int lists = 0;
        try
        {
            var keys = DayKeyAliases(DayKeyFromName(sundayName));
            var keyParams = string.Join(",", keys.Select((_, i) => "$k" + i));
            using var conn = GetConnection();

            var lc = conn.CreateCommand();
            lc.CommandText = $@"SELECT COUNT(DISTINCT source || church_year) FROM hymn_church_year
                                WHERE series = $s AND day_key IN ({keyParams})";
            lc.Parameters.AddWithValue("$s", "three-year " + yearCycle);
            for (int i = 0; i < keys.Count; i++) lc.Parameters.AddWithValue("$k" + i, keys[i]);
            lists = Convert.ToInt32(lc.ExecuteScalar());

            var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                SELECT t.id, t.title,
                       COUNT(DISTINCT CASE WHEN c.series <> 'official' THEN c.source || c.church_year END) AS times,
                       GROUP_CONCAT(DISTINCT CASE WHEN c.series <> 'official' THEN c.slot END) AS slots,
                       MAX(CASE WHEN c.series = 'official' THEN 1 ELSE 0 END) AS official
                FROM hymn_church_year c JOIN texts t ON t.id = c.text_id
                WHERE c.day_key IN ({keyParams})
                  AND (c.series = $s OR (c.series = 'official'
                                         AND (c.slot LIKE '%three-year%' OR c.slot LIKE '%both%')
                                         AND (c.lectionary_years = '' OR c.lectionary_years IS NULL OR c.lectionary_years LIKE $y)))
                GROUP BY t.id, t.title
                ORDER BY official DESC, times DESC, t.title";
            cmd.Parameters.AddWithValue("$s", "three-year " + yearCycle);
            cmd.Parameters.AddWithValue("$y", "%" + yearCycle + "%");
            for (int i = 0; i < keys.Count; i++) cmd.Parameters.AddWithValue("$k" + i, keys[i]);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var title = r.IsDBNull(1) ? "" : r.GetString(1);
                hymns.Add(new ChurchYearSuggestion
                {
                    TextId = r.GetInt32(0), Title = title, Slug = HymnSlug(r.GetInt32(0), title), Times = r.GetInt32(2),
                    Slots = r.IsDBNull(3) ? "" : r.GetString(3), Official = r.GetInt32(4) == 1, Lists = lists,
                });
            }
        }
        catch { }
        return (hymns, lists);
    }

    // ── Import ──────────────────────────────────────────────────────────────

    private static string Csv(Dictionary<string, string> row, string col) => row.TryGetValue(col, out var v) ? v : "";

    // Minimal CSV reader (quoted fields, doubled quotes, UTF-8 BOM). Returns one dictionary per row, keyed by header.
    internal static List<Dictionary<string, string>> ReadCsv(string path)
    {
        var rows = new List<Dictionary<string, string>>();
        var text = File.ReadAllText(path).TrimStart('﻿');
        var records = new List<List<string>>();
        var field = new System.Text.StringBuilder();
        var rec = new List<string>();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else field.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { rec.Add(field.ToString()); field.Clear(); }
            else if (ch == '\n' || ch == '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                rec.Add(field.ToString()); field.Clear();
                if (rec.Count > 1 || rec[0].Length > 0) records.Add(rec);
                rec = new List<string>();
            }
            else field.Append(ch);
        }
        if (field.Length > 0 || rec.Count > 0) { rec.Add(field.ToString()); records.Add(rec); }
        if (records.Count == 0) return rows;
        var header = records[0];
        foreach (var r in records.Skip(1))
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < header.Count; i++) d[header[i]] = i < r.Count ? r[i] : "";
            rows.Add(d);
        }
        return rows;
    }

    private class Placement
    {
        public string Series = "", ChurchYear = "", DayKey = "", DayLabel = "", Slot = "", Hymnal = "", Number = "",
                      Stanzas = "", Title = "", Source = "", LectionaryYears = "";
        public bool Alternative;
        public List<(string, string)> Others = new();
        public int TextId;
    }

    private static List<Placement> ReadPlacements(string jsonlPath, string officialCsvPath)
    {
        var list = new List<Placement>();
        foreach (var line in File.ReadLines(jsonlPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            if (J(e, "kind") != "hymn") continue;
            var p = new Placement
            {
                Series = J(e, "series"), ChurchYear = J(e, "church_year"), DayKey = J(e, "day_key"), DayLabel = J(e, "day_label"),
                Slot = J(e, "slot"), Hymnal = J(e, "hymnal"), Number = J(e, "number"), Stanzas = J(e, "stanzas"),
                Title = J(e, "index_title").Length > 0 ? J(e, "index_title") : J(e, "title"), Source = J(e, "source"),
                Alternative = e.TryGetProperty("alternative", out var a) && a.ValueKind == JsonValueKind.True,
            };
            var lsb = J(e, "lsb_number");
            if (lsb.Length > 0 && !(p.Hymnal == "LSB" && lsb == p.Number)) p.Others.Add(("LSB", lsb));
            if (e.TryGetProperty("tlh_numbers", out var tl) && tl.ValueKind == JsonValueKind.Array)
                foreach (var t in tl.EnumerateArray())
                    if (t.ValueKind == JsonValueKind.String && t.GetString()!.Length > 0) p.Others.Add(("TLH", t.GetString()!));
            list.Add(p);
        }
        if (File.Exists(officialCsvPath))
            foreach (var r in ReadCsv(officialCsvPath))
            {
                var p = new Placement
                {
                    Series = "official", DayKey = Csv(r, "day_key"), DayLabel = Csv(r, "day_label"),
                    Slot = "Hymn of the Day (" + Csv(r, "series") + ")", Hymnal = "LSB", Number = Csv(r, "lsb_number"),
                    Title = Csv(r, "title"), Source = "LSB Hymn of the Day (official)", LectionaryYears = Csv(r, "lectionary_years"),
                };
                foreach (var t in Csv(r, "tlh_numbers").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    p.Others.Add(("TLH", t));
                list.Add(p);
            }
        return list;
    }

    private static void MatchPlacements(SqliteConnection conn, List<Placement> list)
    {
        var matcher = new HymnMatcher(conn);
        var cache = new Dictionary<string, int>();
        foreach (var p in list)
        {
            var k = p.Hymnal + "|" + p.Number + "|" + p.Title;
            if (!cache.TryGetValue(k, out var id))
            {
                var row = matcher.Match(0, p.Title, "", p.Hymnal, p.Number, p.Others);
                id = (row.Status == "tlh" || row.Status == "title" || row.Status == "tlhauthor") ? row.TextId : 0;
                // Several rows with the same hymn (duplicate-title rows carrying the same number): use the lowest id,
                // so each placement lands on one hymn page and the Sunday page lists it once.
                if (row.Status == "ambiguous")
                {
                    var ids = Regex.Matches(row.DbTitle, @"#(\d+)").Select(x => int.Parse(x.Groups[1].Value)).ToList();
                    if (ids.Count > 0) id = ids.Min();
                }
                cache[k] = id;
            }
            p.TextId = id;
        }
    }

    public ChurchYearImportPreview PreviewChurchYearImport(string jsonlPath, string officialCsvPath)
    {
        var p = new ChurchYearImportPreview { FilePath = jsonlPath, FileFound = File.Exists(jsonlPath) };
        if (!p.FileFound) return p;
        using var conn = GetConnection();
        var list = ReadPlacements(jsonlPath, officialCsvPath);
        MatchPlacements(conn, list);
        p.Placements = list.Count(x => x.Series != "official");
        p.Matched = list.Count(x => x.Series != "official" && x.TextId > 0);
        p.OfficialRows = list.Count(x => x.Series == "official");
        p.OfficialMatched = list.Count(x => x.Series == "official" && x.TextId > 0);
        p.Unmatched = list.Where(x => x.TextId == 0)
            .GroupBy(x => (x.Hymnal, x.Number, x.Title))
            .Select(g => (g.Key.Hymnal, g.Key.Number, g.Key.Title, g.Count()))
            .OrderByDescending(x => x.Item4).ToList();
        try
        {
            var c = conn.CreateCommand();
            c.CommandText = "SELECT COUNT(*) FROM hymn_church_year";
            p.AlreadyImported = Convert.ToInt32(c.ExecuteScalar());
        }
        catch { }
        return p;
    }

    // Replaces the whole table: the files are the source of truth for this data.
    public int RunChurchYearImport(string jsonlPath, string officialCsvPath)
    {
        using var conn = GetConnection();
        var list = ReadPlacements(jsonlPath, officialCsvPath);
        MatchPlacements(conn, list);
        using var tx = conn.BeginTransaction();
        var del = conn.CreateCommand();
        del.Transaction = tx;
        del.CommandText = "DELETE FROM hymn_church_year";
        del.ExecuteNonQuery();
        var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = @"INSERT INTO hymn_church_year
            (text_id, series, church_year, day_key, day_label, slot, hymnal, number, stanzas, alternative, lectionary_years, source)
            VALUES ($t, $s, $cy, $dk, $dl, $sl, $h, $n, $st, $alt, $ly, $src)";
        int n = 0;
        foreach (var p in list.Where(x => x.TextId > 0))
        {
            ins.Parameters.Clear();
            ins.Parameters.AddWithValue("$t", p.TextId);
            ins.Parameters.AddWithValue("$s", p.Series);
            ins.Parameters.AddWithValue("$cy", p.ChurchYear);
            ins.Parameters.AddWithValue("$dk", p.DayKey);
            ins.Parameters.AddWithValue("$dl", p.DayLabel);
            ins.Parameters.AddWithValue("$sl", p.Slot);
            ins.Parameters.AddWithValue("$h", p.Hymnal);
            ins.Parameters.AddWithValue("$n", p.Number);
            ins.Parameters.AddWithValue("$st", p.Stanzas);
            ins.Parameters.AddWithValue("$alt", p.Alternative ? 1 : 0);
            ins.Parameters.AddWithValue("$ly", p.LectionaryYears);
            ins.Parameters.AddWithValue("$src", p.Source);
            ins.ExecuteNonQuery();
            n++;
        }
        tx.Commit();
        return n;
    }
}
