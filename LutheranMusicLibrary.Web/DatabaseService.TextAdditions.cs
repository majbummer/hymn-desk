using Microsoft.Data.Sqlite;


// Step 9 of /admin/hymnal-data: hymns the database lacks (import-data/text_additions.csv) and hymnal numbers that sit on the
// wrong record (import-data/hymnal_number_changes.csv). Every row cites its source. Both are safe to run again: a hymn
// that is already there is not added twice, and a number change is made only while the number is still where the file says.

public class TextAddition
{
    public string Title { get; set; } = "";
    public string FirstLine { get; set; } = "";
    public string Author { get; set; } = "";
    public string AuthorDates { get; set; } = "";
    public int? Year { get; set; }
    public string Translator { get; set; } = "";
    public int? TranslatorYear { get; set; }
    public string Language { get; set; } = "";
    public string Tune { get; set; } = "";
    public List<(string Code, string Number)> Numbers { get; set; } = new();
    public string Reason { get; set; } = "";
    public int ExistingId { get; set; }               // already in the database (matched by its first number and first line)
    public int TuneId { get; set; }
    public List<string> Problems { get; set; } = new(); // e.g. a number another hymn already has, a tune not found
    public bool Applies => ExistingId == 0 && Title.Length > 0 && Numbers.Count > 0;
}

public class NumberChange
{
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public string Code { get; set; } = "";
    public string OldNumber { get; set; } = "";
    public string NewNumber { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Current { get; set; } = "";         // the number the record has in that hymnal now ("" = none)
    public bool TextExists { get; set; }
    public bool Done => TextExists && Current == NewNumber;
    public bool Applies => TextExists && !Done && Current == OldNumber;
    public string Kind => OldNumber.Length == 0 ? "add" : NewNumber.Length == 0 ? "remove" : "change";
}

public partial class DatabaseService
{
    private static List<(string Code, string Number)> ParseNumbers(string s) =>
        s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         .Select(p => p.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
         .Where(p => p.Length == 2).Select(p => (p[0], p[1])).ToList();

    private static int? IntOrNull(string s) => int.TryParse(s, out var v) ? v : null;

    public List<TextAddition> PreviewTextAdditions(string path)
    {
        var list = new List<TextAddition>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        foreach (var row in ReadCsv(path))
        {
            var a = new TextAddition
            {
                Title = Csv(row, "title").Trim(), FirstLine = Csv(row, "first_line").Trim(), Author = Csv(row, "author").Trim(),
                AuthorDates = Csv(row, "author_dates").Trim(), Year = IntOrNull(Csv(row, "year")), Translator = Csv(row, "translator").Trim(),
                TranslatorYear = IntOrNull(Csv(row, "translator_year")), Language = Csv(row, "language").Trim(), Tune = Csv(row, "tune").Trim(),
                Numbers = ParseNumbers(Csv(row, "numbers")), Reason = Csv(row, "reason"),
            };
            if (a.Title.Length == 0) continue;
            foreach (var (code, num) in a.Numbers)
            {
                var c = conn.CreateCommand();
                c.CommandText = @"SELECT t.id, t.title, COALESCE(t.first_line, '') FROM text_hymnal_numbers x JOIN hymnals h ON h.id = x.hymnal_id
                                  JOIN texts t ON t.id = x.text_id WHERE h.code = $c AND CAST(x.number AS TEXT) = $n";
                c.Parameters.AddWithValue("$c", code);
                c.Parameters.AddWithValue("$n", num);
                using var r = c.ExecuteReader();
                while (r.Read())
                {
                    if (NormTitle(r.GetString(2)) == NormTitle(a.FirstLine) || NormTitle(r.GetString(1)) == NormTitle(a.Title)) a.ExistingId = r.GetInt32(0);
                    else a.Problems.Add($"{code.ToUpperInvariant()} {num} is also on #{r.GetInt32(0)} {r.GetString(1)}");
                }
                var h = conn.CreateCommand();
                h.CommandText = "SELECT COUNT(*) FROM hymnals WHERE code = $c";
                h.Parameters.AddWithValue("$c", code);
                if (Convert.ToInt32(h.ExecuteScalar()) == 0) a.Problems.Add($"no hymnal with code {code}");
            }
            if (a.Tune.Length > 0)
            {
                var t = conn.CreateCommand();
                t.CommandText = "SELECT id FROM tunes WHERE tune_name = $n";
                t.Parameters.AddWithValue("$n", a.Tune);
                a.TuneId = Convert.ToInt32(t.ExecuteScalar() ?? 0);
                if (a.TuneId == 0) a.Problems.Add($"no tune named {a.Tune}");
            }
            list.Add(a);
        }
        return list;
    }

    public int RunTextAdditions(string path)
    {
        var adds = PreviewTextAdditions(path).Where(a => a.Applies).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        foreach (var a in adds)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = @"INSERT INTO texts (title, first_line, author, author_dates, year, translator, translator_year, language, copyright_set_by)
                              VALUES ($t, $f, $a, $ad, $y, $tr, $ty, $l, 'auto'); SELECT last_insert_rowid();";
            c.Parameters.AddWithValue("$t", a.Title);
            c.Parameters.AddWithValue("$f", a.FirstLine.Length > 0 ? a.FirstLine : DBNull.Value);
            c.Parameters.AddWithValue("$a", a.Author.Length > 0 ? a.Author : DBNull.Value);
            c.Parameters.AddWithValue("$ad", a.AuthorDates.Length > 0 ? a.AuthorDates : DBNull.Value);
            c.Parameters.AddWithValue("$y", (object?)a.Year ?? DBNull.Value);
            c.Parameters.AddWithValue("$tr", a.Translator.Length > 0 ? a.Translator : DBNull.Value);
            c.Parameters.AddWithValue("$ty", (object?)a.TranslatorYear ?? DBNull.Value);
            c.Parameters.AddWithValue("$l", a.Language.Length > 0 ? a.Language : DBNull.Value);
            var id = Convert.ToInt32(c.ExecuteScalar());
            foreach (var (code, num) in a.Numbers)
            {
                var n = conn.CreateCommand();
                n.Transaction = tx;
                n.CommandText = @"INSERT OR IGNORE INTO text_hymnal_numbers (text_id, hymnal_id, number)
                                  SELECT $t, id, $n FROM hymnals WHERE code = $c LIMIT 1";
                n.Parameters.AddWithValue("$t", id);
                n.Parameters.AddWithValue("$n", num);
                n.Parameters.AddWithValue("$c", code);
                n.ExecuteNonQuery();
            }
            if (a.TuneId > 0)
            {
                var t = conn.CreateCommand();
                t.Transaction = tx;
                t.CommandText = "INSERT OR IGNORE INTO text_tunes (text_id, tune_id, is_primary, sort_order) VALUES ($t, $u, 1, 0)";
                t.Parameters.AddWithValue("$t", id);
                t.Parameters.AddWithValue("$u", a.TuneId);
                t.ExecuteNonQuery();
            }
        }
        tx.Commit();
        return adds.Count;
    }

    public List<NumberChange> PreviewNumberChanges(string path)
    {
        var list = new List<NumberChange>();
        if (!File.Exists(path)) return list;
        using var conn = GetConnection();
        foreach (var row in ReadCsv(path))
        {
            var ch = new NumberChange
            {
                TextId = int.TryParse(Csv(row, "text_id"), out var t) ? t : 0, Title = Csv(row, "title"), Code = Csv(row, "hymnal_code").Trim(),
                OldNumber = Csv(row, "old_number").Trim(), NewNumber = Csv(row, "new_number").Trim(), Reason = Csv(row, "reason"),
            };
            if (ch.TextId == 0 || ch.Code.Length == 0 || (ch.OldNumber.Length == 0 && ch.NewNumber.Length == 0)) continue;
            var e = conn.CreateCommand();
            e.CommandText = "SELECT COUNT(*) FROM texts WHERE id = $t";
            e.Parameters.AddWithValue("$t", ch.TextId);
            ch.TextExists = Convert.ToInt32(e.ExecuteScalar()) > 0;
            var c = conn.CreateCommand();
            c.CommandText = @"SELECT CAST(x.number AS TEXT) FROM text_hymnal_numbers x JOIN hymnals h ON h.id = x.hymnal_id
                              WHERE x.text_id = $t AND h.code = $c LIMIT 1";
            c.Parameters.AddWithValue("$t", ch.TextId);
            c.Parameters.AddWithValue("$c", ch.Code);
            ch.Current = c.ExecuteScalar() as string ?? "";
            list.Add(ch);
        }
        return list;
    }

    public int RunNumberChanges(string path)
    {
        var changes = PreviewNumberChanges(path).Where(c => c.Applies).ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        foreach (var ch in changes)
        {
            var d = conn.CreateCommand();
            d.Transaction = tx;
            d.CommandText = "DELETE FROM text_hymnal_numbers WHERE text_id = $t AND hymnal_id IN (SELECT id FROM hymnals WHERE code = $c)";
            d.Parameters.AddWithValue("$t", ch.TextId);
            d.Parameters.AddWithValue("$c", ch.Code);
            d.ExecuteNonQuery();
            if (ch.NewNumber.Length > 0)
            {
                var i = conn.CreateCommand();
                i.Transaction = tx;
                i.CommandText = @"INSERT INTO text_hymnal_numbers (text_id, hymnal_id, number)
                                  SELECT $t, id, $n FROM hymnals WHERE code = $c LIMIT 1";
                i.Parameters.AddWithValue("$t", ch.TextId);
                i.Parameters.AddWithValue("$n", ch.NewNumber);
                i.Parameters.AddWithValue("$c", ch.Code);
                i.ExecuteNonQuery();
            }
        }
        tx.Commit();
        return changes.Count;
    }
}
