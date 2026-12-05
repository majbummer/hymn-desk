using System.Text.Json;
using Microsoft.Data.Sqlite;

// Loads hymn words extracted from a hymnal PDF (import-data/*_words.jsonl, one hymn per line) as DRAFTS.
// Each record: title, oh_page, words_credit, public_domain, stanzas [{n, lines[]}], refrain [lines], flags [].
// Matching to your texts: the exact title first, then the hymnal's "also known as" titles, then the first line; when more than one hymn fits, the author/translator
// named in the file's "Words:" credit has to agree with exactly one. Anything else is reported, never guessed.
// Hymns that already have words are skipped, so a re-import never overwrites your proofreading.

public class LyricsImportRow
{
    public int Line { get; set; }
    public string Title { get; set; } = "";
    public string Page { get; set; } = "";
    public string Credit { get; set; } = "";
    public List<string> Flags { get; set; } = new();
    public int Stanzas { get; set; }
    public int TextId { get; set; }
    public string DbTitle { get; set; } = "";
    public string Status { get; set; } = "";   // ok, ambiguous, duplicate, different, missing, not_pd, has_words, empty
    public string Note { get; set; } = "";
    internal JsonElement Record { get; set; }
}

public class LyricsImportPreview
{
    public string FilePath { get; set; } = "";
    public bool FileFound { get; set; }
    public List<LyricsImportRow> Rows { get; set; } = new();
}

public partial class DatabaseService
{
    public LyricSource? GetLyricSource(int id) => GetLyricSources().FirstOrDefault(s => s.Id == id);

    private static string FirstLineKey(string? s)
    {
        var n = NormTitle(s);
        return n.Length > 24 ? n[..24] : n;
    }

    public LyricsImportPreview PreviewLyricsImport(string path)
    {
        var p = new LyricsImportPreview { FilePath = path, FileFound = File.Exists(path) };
        if (!p.FileFound) return p;

        using var conn = GetConnection();
        var byTitle = new Dictionary<string, List<int>>();
        var byFirst = new Dictionary<string, List<int>>();
        var info = new Dictionary<int, (string Title, string People)>();
        var credits = new Dictionary<int, (string Author, string Translator)>();
        void Add(Dictionary<string, List<int>> d, string k, int id)
        {
            if (k.Length < 10) return;
            if (!d.TryGetValue(k, out var l)) d[k] = l = new List<int>();
            if (!l.Contains(id)) l.Add(id);
        }
        var tc = conn.CreateCommand();
        tc.CommandText = "SELECT id, title, first_line, author, translator FROM texts";
        using (var r = tc.ExecuteReader())
            while (r.Read())
            {
                var id = r.GetInt32(0);
                var title = r.IsDBNull(1) ? "" : r.GetString(1);
                Add(byTitle, NormTitle(title), id);
                Add(byFirst, FirstLineKey(r.IsDBNull(2) ? "" : r.GetString(2)), id);
                Add(byFirst, FirstLineKey(title), id);
                var au = r.IsDBNull(3) ? "" : Convert.ToString(r.GetValue(3)) ?? "";
                var tr = r.IsDBNull(4) ? "" : r.GetString(4);
                info[id] = (title, au + "; " + tr);
                credits[id] = (au, tr);
            }
        var withWords = new HashSet<int>();
        var wc = conn.CreateCommand();
        wc.CommandText = "SELECT DISTINCT text_id FROM text_lyrics";
        using (var r = wc.ExecuteReader()) while (r.Read()) withWords.Add(r.GetInt32(0));

        var claimed = new Dictionary<int, (int Line, int Fit, LyricsImportRow Row)>();
        var lineNo = 0;
        foreach (var line in File.ReadLines(path))
        {
            lineNo++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var e = JsonDocument.Parse(line).RootElement.Clone();
            var row = new LyricsImportRow
            {
                Line = lineNo, Record = e, Title = J(e, "title"), Page = J(e, "oh_page"), Credit = J(e, "words_credit"),
                Stanzas = e.TryGetProperty("stanzas", out var st) ? st.GetArrayLength() : 0,
            };
            if (e.TryGetProperty("flags", out var fl))
                foreach (var f in fl.EnumerateArray()) row.Flags.Add(f.GetString() ?? "");
            p.Rows.Add(row);

            if (!(e.TryGetProperty("public_domain", out var pd) && pd.ValueKind == JsonValueKind.True))
            { row.Status = "not_pd"; row.Note = "the hymnal doesn't mark these words public domain"; continue; }
            if (row.Stanzas == 0) { row.Status = "empty"; continue; }

            var first = "";
            try { first = st[0].GetProperty("lines")[0].GetString() ?? ""; } catch { }
            var names = new List<string> { row.Title };
            if (e.TryGetProperty("also_known_as", out var aka))
                names.AddRange(aka.EnumerateArray().Select(x => x.GetString() ?? ""));
            // An exact title wins; first lines are only tried when no title matches. Within a tier, a tie is
            // settled by the author/translator named in the hymnal's credit.
            List<int> Narrow(IEnumerable<int> ids)
            {
                var l = ids.Distinct().ToList();
                if (l.Count > 1)
                {
                    var agree = l.Where(id => CreditNames(row.Credit, info[id].People)).ToList();
                    if (agree.Count >= 1) l = agree;
                }
                return l;
            }
            IEnumerable<int> ByTitle(IEnumerable<string> ns) => ns.SelectMany(n => byTitle.TryGetValue(NormTitle(n), out var a) ? a : new List<int>());
            var cands = Narrow(ByTitle(names.Take(1)));
            if (cands.Count == 0) cands = Narrow(ByTitle(names.Skip(1)));   // "also known as" titles
            if (cands.Count == 0)
                cands = Narrow(names.Append(first).SelectMany(n => byFirst.TryGetValue(FirstLineKey(n), out var b) ? b : new List<int>()));
            if (cands.Count == 0) { row.Status = "missing"; continue; }
            if (cands.Count > 1)
            {
                row.Status = "ambiguous";
                row.Note = string.Join("; ", cands.Take(4).Select(id => $"#{id} {info[id].Title}"));
                continue;
            }
            row.TextId = cands[0];
            row.DbTitle = info[row.TextId].Title;
            // Same title isn't enough: the words must be the translation (or author) your record describes.
            var (fit, why) = CreditFit(row.Credit, credits[row.TextId].Author, credits[row.TextId].Translator);
            if (fit == 0) { row.Status = "different"; row.Note = why; continue; }
            if (fit == 1) row.Flags.Add("composite_check");
            if (claimed.TryGetValue(row.TextId, out var other))
            {
                if (fit > other.Fit)
                {   // this printing fits the record better than the one found first
                    other.Row.Status = "duplicate";
                    other.Row.Note = $"the hymnal prints this hymn again as no. {row.Page}, whose credit fits your record better";
                }
                else { row.Status = "duplicate"; row.Note = $"the hymnal prints this hymn again as no. {other.Row.Page}, which is the one imported"; continue; }
            }
            claimed[row.TextId] = (lineNo, fit, row);
            row.Status = withWords.Contains(row.TextId) ? "has_words" : "ok";
        }
        return p;
    }

    // Imports every "ok" row as draft stanzas citing the given source. Returns the number of hymns loaded.
    public int RunLyricsImport(string path, int sourceId)
    {
        var src = GetLyricSource(sourceId) ?? throw new ArgumentException("Pick the source the file was taken from.");
        var preview = PreviewLyricsImport(path);
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        var n = 0;
        foreach (var row in preview.Rows.Where(r => r.Status == "ok"))
        {
            var e = row.Record;
            // The Open Hymnal numbers its hymns, not its pages: "oh_page" is the hymn number, "pdf_page" the page of the PDF.
            var reference = $"no. {row.Page}";
            var pdfPage = e.TryGetProperty("pdf_page", out var pp) && pp.TryGetInt32(out var pv) ? pv : 0;
            var note = $"Imported from {src.Title}, {reference}.";
            if (row.Flags.Count > 0) note += " Check: " + string.Join(", ", row.Flags.Select(FlagText)) + ".";
            var corrected = Strings(e, "corrections");
            if (corrected.Count > 0) note += " Misprints corrected: " + string.Join(", ", corrected) + ".";
            var odd = Strings(e, "check_words");
            if (odd.Count > 0) note += " Unusual words (possibly split syllables): " + string.Join(", ", odd) + ".";

            void Insert(int no, bool refrain, string content)
            {
                var c = conn.CreateCommand();
                c.Transaction = tx;
                c.CommandText = @"INSERT OR IGNORE INTO text_lyrics (text_id, stanza_no, is_refrain, content, source_id, source_ref, status, published, import_note, pdf_page)
                                  VALUES ($t, $n, $r, $c, $s, $ref, 'draft', 1, $note, $pdf)";
                c.Parameters.AddWithValue("$pdf", pdfPage > 0 ? pdfPage : DBNull.Value);
                c.Parameters.AddWithValue("$t", row.TextId);
                c.Parameters.AddWithValue("$n", no);
                c.Parameters.AddWithValue("$r", refrain ? 1 : 0);
                c.Parameters.AddWithValue("$c", content);
                c.Parameters.AddWithValue("$s", sourceId);
                c.Parameters.AddWithValue("$ref", reference);
                c.Parameters.AddWithValue("$note", note);
                c.ExecuteNonQuery();
            }
            foreach (var st in e.GetProperty("stanzas").EnumerateArray())
            {
                var lines = st.GetProperty("lines").EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0);
                Insert(st.GetProperty("n").GetInt32(), false, string.Join("\n", lines));
            }
            if (e.TryGetProperty("refrain", out var rf) && rf.GetArrayLength() > 0)
                Insert(1, true, string.Join("\n", rf.EnumerateArray().Select(x => x.GetString() ?? "")));
            n++;
        }
        tx.Commit();
        return n;
    }

    // 2 = the credit names your record's translator (or author, for an original text); 1 = your record says
    // "composite translation" and the hymnal names someone specific; 0 = the credit names someone else.
    private static (int Fit, string Why) CreditFit(string credit, string author, string translator)
    {
        static bool Vague(string s) => s.Length == 0 || System.Text.RegularExpressions.Regex.IsMatch(s, @"^(unknown|anonymous|anon\.?|various)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var tr = (translator ?? "").Trim();
        if (tr.Contains("composite", StringComparison.OrdinalIgnoreCase))
            return credit.Contains("composite", StringComparison.OrdinalIgnoreCase) ? (2, "") : (1, "");
        if (!Vague(tr))
            return CreditNames(credit, tr) ? (2, "") : (0, $"your record: tr. {tr}; the hymnal: {credit}");
        var au = (author ?? "").Trim();
        if (Vague(au) || CreditNames(credit, au)) return (2, "");
        return (0, $"your record: {au}; the hymnal: {credit}");
    }

    // The first Open Hymnal import cited hymn numbers as page numbers ("p. 245"; "pp. 245–263" when the hymn ran onto a
    // second PDF page). This rewrites those citations from the same file as "no. 245" and stores each hymn's PDF page,
    // so the editor opens the right page. Only rows citing the given source with an old-style reference are touched.
    public int ReciteHymnNumbers(string path, int sourceId)
    {
        var src = GetLyricSource(sourceId) ?? throw new ArgumentException("Pick the source the file was taken from.");
        var pdf = new Dictionary<string, int>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var e = JsonDocument.Parse(line).RootElement;
            var no = J(e, "oh_page");
            if (no.Length > 0 && e.TryGetProperty("pdf_page", out var pp) && pp.TryGetInt32(out var pv)) pdf[no] = pv;
        }
        using var conn = GetConnection();
        var rows = new List<(int TextId, string Ref, string Note)>();
        var q = conn.CreateCommand();
        q.CommandText = "SELECT DISTINCT text_id, source_ref, COALESCE(import_note, '') FROM text_lyrics WHERE source_id = $s AND (source_ref LIKE 'p. %' OR source_ref LIKE 'pp. %')";
        q.Parameters.AddWithValue("$s", sourceId);
        using (var r = q.ExecuteReader()) while (r.Read()) rows.Add((r.GetInt32(0), r.GetString(1), r.GetString(2)));
        using var tx = conn.BeginTransaction();
        var n = 0;
        foreach (var (textId, oldRef, oldNote) in rows)
        {
            var m = System.Text.RegularExpressions.Regex.Match(oldRef, @"^pp?\. (\d+)");
            if (!m.Success || !pdf.TryGetValue(m.Groups[1].Value, out var page)) continue;
            var no = m.Groups[1].Value;
            var u = conn.CreateCommand();
            u.Transaction = tx;
            u.CommandText = @"UPDATE text_lyrics SET source_ref = $ref, pdf_page = $pdf,
                                     import_note = CASE WHEN import_note IS NULL OR import_note = '' THEN import_note ELSE $note END
                              WHERE text_id = $t AND source_id = $s AND source_ref = $old";
            u.Parameters.AddWithValue("$ref", $"no. {no}");
            u.Parameters.AddWithValue("$pdf", page);
            u.Parameters.AddWithValue("$note", oldNote.Replace(oldRef + ".", $"no. {no}.").Replace(src.Title + ", " + oldRef, src.Title + $", no. {no}"));
            u.Parameters.AddWithValue("$t", textId);
            u.Parameters.AddWithValue("$s", sourceId);
            u.Parameters.AddWithValue("$old", oldRef);
            if (u.ExecuteNonQuery() > 0) n++;
        }
        tx.Commit();
        return n;
    }

    // True when the hymnal's credit names one of the people in your record, compared by surname: "Edward H. Plumptre"
    // matches "Edward Hayes Plumptre", but a shared first name ("John Chandler" vs. "John Mason Neale") does not.
    // Each person is the text between "and", ";", "/", "&" or a comma; a parenthesis counts as its own name ("Francis Rous
    // et al. (Scottish Psalter)" offers "rous" and "psalter").
    internal static bool CreditNames(string credit, string? record)
    {
        static string Fold(string s)
        {
            var d = s.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder();
            foreach (var ch in d)
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(ch);
            // Letters NFD doesn't split (Døving, Æ, Łukasz, ß), and Mac/Mc spelled either way (MacFarland = McFarland).
            var f = sb.ToString().ToLowerInvariant().Replace('-', ' ').Replace('\u2019', '\'')
                .Replace("ø", "o").Replace("æ", "ae").Replace("œ", "oe").Replace("ł", "l").Replace("đ", "d").Replace("ß", "ss");
            return System.Text.RegularExpressions.Regex.Replace(f, @"\bmac(?=\p{L}{3})", "mc");
        }
        var skip = new HashSet<string> { "and", "the", "jr", "sr", "et", "al", "alt", "others", "other", "tr", "st", "sts", "unknown", "anonymous",
            "various", "composite", "translation", "translator", "translated", "attributed", "attr", "from", "based", "hand", "hands", "another", "ii", "iii",
            "century", "cent", "tradition", "traditional", "hymn", "hymnal", "text", "carol", "collection", "version" };
        string? Surname(string chunk)
        {
            var words = System.Text.RegularExpressions.Regex.Matches(chunk, @"[\p{L}']{3,}").Select(m => m.Value.Trim('\'')).Where(w => w.Length >= 3 && !skip.Contains(w)).ToList();
            return words.Count > 0 ? words[^1] : null;
        }
        // A doubled last letter counts as single, so the spellings Huss and Hus agree.
        static string Key(string w) => w.Length >= 4 && w[^1] == w[^2] ? w[..^1] : w;
        var rec = Fold(record ?? "");
        var chunks = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(rec, @"\(([^)]*)\)")) chunks.Add(m.Groups[1].Value);
        rec = System.Text.RegularExpressions.Regex.Replace(rec, @"\([^)]*\)", " ");
        chunks.AddRange(System.Text.RegularExpressions.Regex.Split(rec, @"\s+and\s+|[;/&,]"));
        var creditWords = System.Text.RegularExpressions.Regex.Matches(Fold(credit), @"[\p{L}']+").Select(m => Key(m.Value.Trim('\''))).ToHashSet();
        return chunks.Select(Surname).Any(n => n != null && creditWords.Contains(Key(n)));
    }

    private static List<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
            : new List<string>();

    public static string FlagText(string f) => f switch
    {
        "line_breaks_guessed" => "line breaks guessed (syllables didn't fit the meter)",
        "stanza_lengths_differ" => "stanzas have different lengths",
        "row_count_mismatch" => "some music lines had fewer stanza rows than stanzas",
        "shared_row" => "a line sung by all stanzas (shown as refrain, after stanza 1)",
        "text_block_stanzas" => "some stanzas printed below the music",
        "no_words_found" => "no words found",
        "prose_dropped" => "a note printed on the page was left out",
        "composite_check" => "your record says composite translation but the hymnal names a translator; check the wording is the same",
        "not_public_domain_per_open_hymnal" => "not marked public domain",
        _ => f,
    };
}
