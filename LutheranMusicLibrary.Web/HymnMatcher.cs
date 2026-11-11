using Microsoft.Data.Sqlite;

/// <summary>
/// Finds the hymn text in your database that an imported record is about.
/// Order of trust: hymnal number + title (or + author) first, then same id + title, then title alone.
/// Anything that can't be matched safely is reported, never guessed.
/// </summary>
public class HymnMatcher
{
    private readonly Dictionary<int, string> _titles = new();
    private readonly Dictionary<int, string> _authors = new();
    private readonly Dictionary<string, List<int>> _byNorm = new();        // titles and original-language titles
    private readonly Dictionary<string, List<int>> _byTitleOnly = new();   // titles only
    private readonly Dictionary<string, List<int>> _byHymnal = new();      // "CODE|number" -> texts carrying that number

    public static string Key(string? code, string? number)
        => (code ?? "").Trim().ToUpperInvariant() + "|" + (number ?? "").Trim().TrimStart('0').ToLowerInvariant();

    public string TitleOf(int id) => _titles.GetValueOrDefault(id, "");

    public HymnMatcher(SqliteConnection conn)
    {
        void AddNorm(string? t, int id)
        {
            var n = DatabaseService.NormTitle(t);
            if (n.Length == 0) return;
            if (!_byNorm.TryGetValue(n, out var l)) _byNorm[n] = l = new List<int>();
            if (!l.Contains(id)) l.Add(id);
        }

        try
        {
            var hc = conn.CreateCommand();
            hc.CommandText = @"SELECT thn.text_id, UPPER(h.code), thn.number FROM text_hymnal_numbers thn
                               JOIN hymnals h ON thn.hymnal_id = h.id";
            using var hr = hc.ExecuteReader();
            while (hr.Read())
            {
                var key = Key(hr.IsDBNull(1) ? "" : hr.GetString(1), hr.IsDBNull(2) ? "" : Convert.ToString(hr.GetValue(2)));
                if (key.EndsWith("|")) continue;
                if (!_byHymnal.TryGetValue(key, out var l)) _byHymnal[key] = l = new List<int>();
                l.Add(hr.GetInt32(0));
            }
        }
        catch { /* no hymnal tables: fall back to id/title matching */ }

        var tc = conn.CreateCommand();
        tc.CommandText = "SELECT id, title, author FROM texts";
        using (var r = tc.ExecuteReader())
            while (r.Read())
            {
                var id = r.GetInt32(0);
                var t = r.IsDBNull(1) ? "" : r.GetString(1);
                _titles[id] = t;
                _authors[id] = r.IsDBNull(2) ? "" : Convert.ToString(r.GetValue(2)) ?? "";
                AddNorm(t, id);
                var tn = DatabaseService.NormTitle(t);
                if (tn.Length > 0)
                {
                    if (!_byTitleOnly.TryGetValue(tn, out var tl)) _byTitleOnly[tn] = tl = new List<int>();
                    tl.Add(id);
                }
            }
        try
        {
            var oc = conn.CreateCommand();
            oc.CommandText = "SELECT id, title_original FROM texts WHERE title_original IS NOT NULL AND title_original <> ''";
            using var orr = oc.ExecuteReader();
            while (orr.Read()) AddNorm(orr.GetString(1), orr.GetInt32(0));
        }
        catch { /* column missing: titles alone are enough */ }
    }

    public StudyImportRow Match(int fileId, string fileTitle, string fileAuthor,
                                string code, string number, List<(string Code, string Number)> others)
    {
        var row = new StudyImportRow { FileId = fileId, FileTitle = fileTitle, FileAuthor = fileAuthor };
        var a = DatabaseService.NormTitle(fileTitle);
        _titles.TryGetValue(fileId, out var idTitle);

        bool Agree(string? dbTitle)
        {
            var d = DatabaseService.NormTitle(dbTitle);
            return a.Length > 0 && (a == d || (a.Length >= 8 && d.Length >= 8 && (a.Contains(d) || d.Contains(a))));
        }
        string Name(int tid) => $"#{tid} {TitleOf(tid)}";

        // Hymns in your database with this title. Exact title wins; original-language titles are a fallback.
        List<int>? sameTitle;
        if (!_byTitleOnly.TryGetValue(a, out sameTitle)) _byNorm.TryGetValue(a, out sameTitle);
        sameTitle ??= new List<int>();

        // Hymns that carry the file's hymnal number (e.g. LSB 336).
        List<int> numHits = new();
        if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(number)
            && _byHymnal.TryGetValue(Key(code, number), out var th))
            numHits = th;
        // Number not found? Try the other hymnals listed for this hymn, keeping only hymns whose title agrees.
        if (numHits.Count == 0 && others.Count > 0)
        {
            numHits = others
                .SelectMany(o => _byHymnal.TryGetValue(Key(o.Code, o.Number), out var oh) ? oh : new List<int>())
                .Distinct().Where(x => Agree(TitleOf(x))).ToList();
        }

        var numAgree = numHits.Where(x => DatabaseService.NormTitle(TitleOf(x)) == a).Distinct().ToList();   // exact title first
        if (numAgree.Count == 0)
            numAgree = numHits.Where(x => Agree(TitleOf(x))).Distinct().ToList();                           // then close titles

        if (numAgree.Count == 1)
        {
            row.TextId = numAgree[0]; row.DbTitle = TitleOf(numAgree[0]); row.Status = "tlh";   // number and title agree: safest match
        }
        else if (numAgree.Count > 1 && numAgree.All(x => DatabaseService.NormTitle(TitleOf(x)) == DatabaseService.NormTitle(TitleOf(numAgree[0]))))
        {
            // Duplicate rows of one hymn (same number, same title): use the file's own row if it is one of them,
            // otherwise the lowest ID, the same rule the church-year import uses.
            var pick = numAgree.Contains(fileId) ? fileId : numAgree.Min();
            row.TextId = pick; row.DbTitle = TitleOf(pick); row.Status = "tlh";
            row.Note = "Duplicate rows: " + string.Join(" | ", numAgree.Select(Name)) + $"; attached to #{pick}";
        }
        else if (numAgree.Count > 1)
        {
            row.DbTitle = string.Join(" | ", numAgree.Select(Name)); row.Status = "ambiguous";
        }
        else if (numHits.Count > 0)
        {
            // The number belongs to a hymn with a different title: one of the two records is off. Don't guess.
            if (sameTitle.Count == 1)
            {
                row.TextId = sameTitle[0]; row.DbTitle = TitleOf(sameTitle[0]); row.Status = "title";
            }
            else if (numHits.Count == 1 && DatabaseService.AuthorAgree(fileAuthor, _authors.GetValueOrDefault(numHits[0])))
            {
                row.TextId = numHits[0]; row.DbTitle = TitleOf(numHits[0]);
                row.DbAuthor = _authors.GetValueOrDefault(numHits[0], ""); row.Status = "tlhauthor";
            }
            else
            {
                row.TextId = numHits[0]; row.DbTitle = TitleOf(numHits[0]);
                row.DbAuthor = _authors.GetValueOrDefault(numHits[0], "");
                row.Note = sameTitle.Count == 0 ? "No hymn with the notes' title" : string.Join(" | ", sameTitle.Select(Name));
                row.Status = "conflict";
            }
        }
        else if (idTitle != null && Agree(idTitle))
        {
            row.TextId = fileId; row.DbTitle = idTitle; row.Status = "ok";
        }
        else if (sameTitle.Count == 1)
        {
            row.TextId = sameTitle[0]; row.DbTitle = TitleOf(sameTitle[0]); row.Status = "title";
        }
        else if (sameTitle.Count > 1)
        {
            row.DbTitle = string.Join(" | ", sameTitle.Select(Name)); row.Status = "ambiguous";
        }
        else if (idTitle != null)
        {
            row.TextId = fileId; row.DbTitle = idTitle; row.Status = "check";
        }
        else row.Status = "missing";
        return row;
    }
}
