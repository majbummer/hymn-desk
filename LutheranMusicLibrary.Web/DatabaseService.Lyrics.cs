using Microsoft.Data.Sqlite;

// Hymn words, stanza by stanza, with a citation for every stanza.
//
// - lyric_sources: the printed books (or files) stanzas are copied from, with their publication year.
// - text_lyrics:   one row per stanza or refrain of a hymn, pointing at its source and the page or number there.
// - texts.copyright_status / copyright_basis / copyright_set_by: whether the words may be shown on the public site.
//     public_domain  — words (and translation, if any) first published in or before the cutoff year
//     copyrighted    — written or translated after the cutoff year
//     check          — the dates on file don't settle it
//   copyright_set_by is 'auto' when /admin/lyrics filled it from the dates, 'manual' when set by hand;
//   the automatic pass never overwrites a manual choice.
//
// The public hymn page prints the words only when every row for the hymn passes all of these: the hymn is
// public_domain, the row is verified and published, and its source was either published in or before the cutoff
// year or is marked public_domain_declared (an edition whose publisher marks the words public domain, such as the
// Open Hymnal; only hymns it marks public domain are imported from it).
// The cutoff follows US law (published 95 years ago or earlier, counted to 1 January), so it moves on its own
// each New Year: 1930 in 2026, 1931 in 2027.

public class LyricSource
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public int? Year { get; set; }
    public string Publisher { get; set; } = "";
    public string Url { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool DeclaredPublicDomain { get; set; }
    public string LocalFile { get; set; } = "";      // a PDF on this PC, shown beside the editor for proofreading
    public int PdfPageOffset { get; set; }            // PDF page = printed page + offset
    public int Rows { get; set; }
    public bool CountsAsPublicDomain(int cutoff) => DeclaredPublicDomain || (Year is int y && y <= cutoff);
    public string Citation => Title + (Year.HasValue ? $" ({Year})" : "");
}

public class LyricStanza
{
    public int StanzaNo { get; set; }
    public bool IsRefrain { get; set; }
    public string Content { get; set; } = "";
    public int SourceId { get; set; }
    public string SourceRef { get; set; } = "";
    public string Status { get; set; } = "draft";
    public bool Published { get; set; } = true;
    public string ImportNote { get; set; } = "";
    public int PdfPage { get; set; }                  // page of the source PDF that shows this hymn (0 = not known)
}

public class HymnWords
{
    public string Status { get; set; } = "";          // public_domain / copyrighted / check / ""
    public string Basis { get; set; } = "";
    public List<LyricStanza> Stanzas { get; set; } = new();   // empty unless the words may be shown
    public List<(LyricSource Source, string Refs)> Sources { get; set; } = new();
    public bool HasWords => Stanzas.Count > 0;
    public string Title { get; set; } = "";       // filled by the page, for the outside link
    public int HymnalCount { get; set; }
}

public class CopyrightGuess
{
    public int TextId { get; set; }
    public string Title { get; set; } = "";
    public int? Year { get; set; }
    public string Language { get; set; } = "";
    public string Translator { get; set; } = "";
    public int? TranslatorYear { get; set; }
    public string CurrentStatus { get; set; } = "";
    public string SetBy { get; set; } = "";
    public string Status { get; set; } = "";
    public string Basis { get; set; } = "";
    public int LyricRows { get; set; }
}

public class LyricsOverview
{
    public int Cutoff { get; set; }
    public Dictionary<string, int> StatusCounts { get; set; } = new();
    public int Manual { get; set; }
    public int HymnsWithWords { get; set; }
    public int HymnsVerified { get; set; }
    public int HymnsShown { get; set; }
    public long OldStanzaRows { get; set; } = -1;   // -1 when the old table is gone
    public List<LyricSource> Sources { get; set; } = new();
}

public partial class DatabaseService
{
    public static int PublicDomainCutoffYear => DateTime.UtcNow.Year - 96;

    public static readonly string[] CopyrightStatuses = { "public_domain", "copyrighted", "check" };

    public static string CopyrightStatusLabel(string s) => s switch
    {
        "public_domain" => "Public domain",
        "copyrighted" => "Under copyright",
        "check" => "Needs checking",
        _ => "Not set",
    };

    private void EnsureLyricsTables()
    {
        try
        {
            using var conn = GetConnection();
            var c = conn.CreateCommand();
            c.CommandText = @"
                CREATE TABLE IF NOT EXISTS lyric_sources (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    title TEXT NOT NULL,
                    year INTEGER,
                    publisher TEXT,
                    url TEXT,
                    notes TEXT,
                    public_domain_declared INTEGER NOT NULL DEFAULT 0,
                    local_file TEXT,
                    pdf_page_offset INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS text_lyrics (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    text_id INTEGER NOT NULL,
                    stanza_no INTEGER NOT NULL,
                    is_refrain INTEGER NOT NULL DEFAULT 0,
                    content TEXT NOT NULL,
                    source_id INTEGER NOT NULL,
                    source_ref TEXT,
                    status TEXT NOT NULL DEFAULT 'draft',
                    published INTEGER NOT NULL DEFAULT 1,
                    import_note TEXT,
                    UNIQUE (text_id, stanza_no, is_refrain)
                );
                CREATE INDEX IF NOT EXISTS ix_text_lyrics_text ON text_lyrics(text_id);";
            c.ExecuteNonQuery();
            AddMissingColumns(conn, "lyric_sources", ("public_domain_declared", "INTEGER NOT NULL DEFAULT 0"),
                              ("local_file", "TEXT"), ("pdf_page_offset", "INTEGER NOT NULL DEFAULT 0"));
            AddMissingColumns(conn, "text_lyrics", ("import_note", "TEXT"), ("pdf_page", "INTEGER"));

            var t = conn.CreateCommand();
            t.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'texts'";
            if (Convert.ToInt32(t.ExecuteScalar()) == 0) return;
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var p = conn.CreateCommand();
            p.CommandText = "PRAGMA table_info(texts)";
            using (var r = p.ExecuteReader()) while (r.Read()) have.Add(r.GetString(1));
            foreach (var col in new[] { "copyright_status", "copyright_basis", "copyright_set_by" })
            {
                if (have.Contains(col)) continue;
                var a = conn.CreateCommand();
                a.CommandText = $"ALTER TABLE texts ADD COLUMN {col} TEXT";
                a.ExecuteNonQuery();
            }
        }
        catch
        {
            // Startup must never fail because of an optional feature.
        }
    }

    private static void AddMissingColumns(SqliteConnection conn, string table, params (string Name, string Type)[] cols)
    {
        var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var p = conn.CreateCommand();
        p.CommandText = $"PRAGMA table_info({table})";
        using (var r = p.ExecuteReader()) while (r.Read()) have.Add(r.GetString(1));
        foreach (var (name, type) in cols)
        {
            if (have.Contains(name)) continue;
            var a = conn.CreateCommand();
            a.CommandText = $"ALTER TABLE {table} ADD COLUMN {name} {type}";
            a.ExecuteNonQuery();
        }
    }

    // ── Public hymn page ──────────────────────────────────────────────────────

    public HymnWords GetHymnWords(int textId)
    {
        var w = new HymnWords();
        try
        {
            using var conn = GetConnection();
            var s = conn.CreateCommand();
            s.CommandText = "SELECT copyright_status, copyright_basis FROM texts WHERE id = $id";
            s.Parameters.AddWithValue("$id", textId);
            using (var r = s.ExecuteReader())
                if (r.Read()) { w.Status = r.IsDBNull(0) ? "" : r.GetString(0); w.Basis = r.IsDBNull(1) ? "" : r.GetString(1); }
            if (w.Status != "public_domain") return w;

            var rows = new List<(LyricStanza Row, LyricSource? Src)>();
            var c = conn.CreateCommand();
            c.CommandText = @"SELECT l.stanza_no, l.is_refrain, l.content, l.source_id, l.source_ref, l.status, l.published,
                                     s.id, s.title, s.year, s.publisher, s.url, s.public_domain_declared
                              FROM text_lyrics l LEFT JOIN lyric_sources s ON s.id = l.source_id
                              WHERE l.text_id = $id ORDER BY l.stanza_no, l.is_refrain";
            c.Parameters.AddWithValue("$id", textId);
            using (var r = c.ExecuteReader())
                while (r.Read())
                {
                    var row = new LyricStanza
                    {
                        StanzaNo = r.GetInt32(0), IsRefrain = r.GetInt64(1) == 1, Content = r.GetString(2),
                        SourceId = r.GetInt32(3), SourceRef = r.IsDBNull(4) ? "" : r.GetString(4),
                        Status = r.GetString(5), Published = r.GetInt64(6) == 1,
                    };
                    LyricSource? src = r.IsDBNull(7) ? null : new LyricSource
                    {
                        Id = r.GetInt32(7), Title = r.IsDBNull(8) ? "" : r.GetString(8),
                        Year = r.IsDBNull(9) ? null : r.GetInt32(9),
                        Publisher = r.IsDBNull(10) ? "" : r.GetString(10), Url = r.IsDBNull(11) ? "" : r.GetString(11),
                        DeclaredPublicDomain = !r.IsDBNull(12) && r.GetInt64(12) == 1,
                    };
                    rows.Add((row, src));
                }

            // All or nothing: a hymn with any stanza that isn't cleared shows no words at all.
            var cutoff = PublicDomainCutoffYear;
            bool Cleared((LyricStanza Row, LyricSource? Src) x) =>
                x.Row.Status == "verified" && x.Row.Published && x.Src != null && x.Src.CountsAsPublicDomain(cutoff);
            if (rows.Count == 0 || !rows.All(Cleared)) return w;

            w.Stanzas = rows.Select(x => x.Row).ToList();
            w.Sources = rows.GroupBy(x => x.Src!.Id)
                .Select(g => (g.First().Src!, string.Join(", ", g.Select(x => x.Row.SourceRef).Where(v => v.Length > 0).Distinct())))
                .ToList();
        }
        catch
        {
            w.Stanzas.Clear();
        }
        return w;
    }

    // ── Admin: overview, sources, the old table ──────────────────────────────

    public LyricsOverview GetLyricsOverview()
    {
        var o = new LyricsOverview { Cutoff = PublicDomainCutoffYear };
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = "SELECT COALESCE(copyright_status, ''), COUNT(*), SUM(copyright_set_by = 'manual') FROM texts GROUP BY 1";
        using (var r = c.ExecuteReader())
            while (r.Read()) { o.StatusCounts[r.GetString(0)] = r.GetInt32(1); o.Manual += r.IsDBNull(2) ? 0 : r.GetInt32(2); }

        long Count(string sql)
        {
            var q = conn.CreateCommand();
            q.CommandText = sql;
            return Convert.ToInt64(q.ExecuteScalar());
        }
        o.HymnsWithWords = (int)Count("SELECT COUNT(DISTINCT text_id) FROM text_lyrics");
        o.HymnsVerified = (int)Count(@"SELECT COUNT(*) FROM (SELECT text_id FROM text_lyrics GROUP BY text_id
                                       HAVING SUM(status <> 'verified') = 0)");
        o.HymnsShown = (int)Count($@"SELECT COUNT(*) FROM (SELECT l.text_id FROM text_lyrics l
                                     JOIN texts t ON t.id = l.text_id LEFT JOIN lyric_sources s ON s.id = l.source_id
                                     WHERE t.copyright_status = 'public_domain' GROUP BY l.text_id
                                     HAVING SUM(l.status <> 'verified' OR l.published <> 1 OR s.id IS NULL
                                                OR (COALESCE(s.public_domain_declared, 0) = 0 AND (s.year IS NULL OR s.year > {o.Cutoff}))) = 0)");
        if (Count("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'stanzas'") > 0)
            o.OldStanzaRows = Count("SELECT COUNT(*) FROM stanzas");
        o.Sources = GetLyricSources(conn);
        return o;
    }

    public List<LyricSource> GetLyricSources() { using var conn = GetConnection(); return GetLyricSources(conn); }

    private static List<LyricSource> GetLyricSources(SqliteConnection conn)
    {
        var list = new List<LyricSource>();
        var c = conn.CreateCommand();
        c.CommandText = @"SELECT s.id, s.title, s.year, s.publisher, s.url, s.notes,
                                 (SELECT COUNT(*) FROM text_lyrics l WHERE l.source_id = s.id),
                                 s.public_domain_declared, s.local_file, s.pdf_page_offset
                          FROM lyric_sources s ORDER BY s.year, s.title";
        using var r = c.ExecuteReader();
        while (r.Read())
            list.Add(new LyricSource
            {
                Id = r.GetInt32(0), Title = r.GetString(1), Year = r.IsDBNull(2) ? null : r.GetInt32(2),
                Publisher = r.IsDBNull(3) ? "" : r.GetString(3), Url = r.IsDBNull(4) ? "" : r.GetString(4),
                Notes = r.IsDBNull(5) ? "" : r.GetString(5), Rows = r.GetInt32(6),
                DeclaredPublicDomain = !r.IsDBNull(7) && r.GetInt64(7) == 1,
                LocalFile = r.IsDBNull(8) ? "" : r.GetString(8), PdfPageOffset = r.IsDBNull(9) ? 0 : r.GetInt32(9),
            });
        return list;
    }

    public void AddLyricSource(string title, int? year, string publisher, string url, string notes,
                               bool declaredPublicDomain = false, string localFile = "", int pdfPageOffset = 0)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A source needs a title.");
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = @"INSERT INTO lyric_sources (title, year, publisher, url, notes, public_domain_declared, local_file, pdf_page_offset)
                          VALUES ($t, $y, $p, $u, $n, $d, $f, $o)";
        c.Parameters.AddWithValue("$d", declaredPublicDomain ? 1 : 0);
        c.Parameters.AddWithValue("$f", localFile?.Trim().Trim('"') ?? "");
        c.Parameters.AddWithValue("$o", pdfPageOffset);
        c.Parameters.AddWithValue("$t", title.Trim());
        c.Parameters.AddWithValue("$y", (object?)year ?? DBNull.Value);
        c.Parameters.AddWithValue("$p", publisher?.Trim() ?? "");
        c.Parameters.AddWithValue("$u", url?.Trim() ?? "");
        c.Parameters.AddWithValue("$n", notes?.Trim() ?? "");
        c.ExecuteNonQuery();
    }

    public void UpdateLyricSource(int id, string title, int? year, string publisher, string url, string notes,
                                  bool declaredPublicDomain, string localFile, int pdfPageOffset)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A source needs a title.");
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = @"UPDATE lyric_sources SET title=$t, year=$y, publisher=$p, url=$u, notes=$n, public_domain_declared=$d,
                          local_file=$f, pdf_page_offset=$o WHERE id=$id";
        c.Parameters.AddWithValue("$id", id);
        c.Parameters.AddWithValue("$d", declaredPublicDomain ? 1 : 0);
        c.Parameters.AddWithValue("$f", localFile?.Trim().Trim('"') ?? "");
        c.Parameters.AddWithValue("$o", pdfPageOffset);
        c.Parameters.AddWithValue("$t", title.Trim());
        c.Parameters.AddWithValue("$y", (object?)year ?? DBNull.Value);
        c.Parameters.AddWithValue("$p", publisher?.Trim() ?? "");
        c.Parameters.AddWithValue("$u", url?.Trim() ?? "");
        c.Parameters.AddWithValue("$n", notes?.Trim() ?? "");
        if (c.ExecuteNonQuery() == 0) throw new ArgumentException($"No source #{id}.");
    }

    // Only a source no stanza cites can be deleted, so a citation can never be left pointing nowhere.
    public void DeleteLyricSource(int id)
    {
        using var conn = GetConnection();
        var n = conn.CreateCommand();
        n.CommandText = "SELECT COUNT(*) FROM text_lyrics WHERE source_id = $id";
        n.Parameters.AddWithValue("$id", id);
        var rows = Convert.ToInt32(n.ExecuteScalar());
        if (rows > 0) throw new ArgumentException($"Source #{id} is cited by {rows:N0} stanzas, so it can't be deleted.");
        var c = conn.CreateCommand();
        c.CommandText = "DELETE FROM lyric_sources WHERE id = $id";
        c.Parameters.AddWithValue("$id", id);
        if (c.ExecuteNonQuery() == 0) throw new ArgumentException($"No source #{id}.");
    }

    // The old stanzas table is read by no page; it holds 931 copies each of the words "title", "stanzas",
    // "refrain" and "note", plus about 670 unsourced rows (some copyrighted). Dropping it is a one-time step.
    public void DropOldStanzasTable()
    {
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = "DROP TABLE IF EXISTS stanzas";
        c.ExecuteNonQuery();
    }

    // ── Admin: copyright status from the dates on file ───────────────────────

    public static (string Status, string Basis) GuessCopyright(int? year, string language, string translator, int? translatorYear, int cutoff)
    {
        var lang = (language ?? "").Trim();
        var english = lang.Length == 0 || lang.Equals("English", StringComparison.OrdinalIgnoreCase);
        var hasTranslator = !string.IsNullOrWhiteSpace(translator);

        if (year is null) return ("check", "no year on file for the text");
        if (year > cutoff) return ("copyrighted", $"text written {year}");
        if (!hasTranslator)
            return english
                ? ("public_domain", $"text {year}, no translator on file")
                : ("check", $"{lang} original from {year}, but no translator on file");
        if (translatorYear is null) return ("check", $"text {year}; translation date unknown ({translator})");
        if (translatorYear > cutoff) return ("copyrighted", $"text {year}; translated {translatorYear} ({translator})");
        return ("public_domain", $"text {year}; translated {translatorYear} ({translator})");
    }

    public List<CopyrightGuess> GetCopyrightGuesses()
    {
        var cutoff = PublicDomainCutoffYear;
        var list = new List<CopyrightGuess>();
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        c.CommandText = @"SELECT t.id, t.title, t.year, t.language, t.translator, t.translator_year,
                                 t.copyright_status, t.copyright_set_by,
                                 (SELECT COUNT(*) FROM text_lyrics l WHERE l.text_id = t.id)
                          FROM texts t ORDER BY t.title";
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            int? Int(int i) => r.IsDBNull(i) ? null : int.TryParse(Convert.ToString(r.GetValue(i)), out var v) ? v : null;
            var g = new CopyrightGuess
            {
                TextId = r.GetInt32(0), Title = r.IsDBNull(1) ? "" : r.GetString(1), Year = Int(2),
                Language = r.IsDBNull(3) ? "" : r.GetString(3), Translator = r.IsDBNull(4) ? "" : r.GetString(4),
                TranslatorYear = Int(5), CurrentStatus = r.IsDBNull(6) ? "" : r.GetString(6),
                SetBy = r.IsDBNull(7) ? "" : r.GetString(7), LyricRows = r.GetInt32(8),
            };
            (g.Status, g.Basis) = GuessCopyright(g.Year, g.Language, g.Translator, g.TranslatorYear, cutoff);
            list.Add(g);
        }
        return list;
    }

    // Writes the guesses to every hymn not set by hand. Returns how many rows changed.
    public int ApplyCopyrightGuesses()
    {
        var guesses = GetCopyrightGuesses().Where(g => g.SetBy != "manual").ToList();
        using var conn = GetConnection();
        using var tx = conn.BeginTransaction();
        var c = conn.CreateCommand();
        c.Transaction = tx;
        c.CommandText = @"UPDATE texts SET copyright_status = $s, copyright_basis = $b, copyright_set_by = 'auto'
                          WHERE id = $id AND COALESCE(copyright_set_by, '') <> 'manual'
                            AND (COALESCE(copyright_status, '') <> $s OR COALESCE(copyright_basis, '') <> $b)";
        var ps = c.Parameters.Add("$s", SqliteType.Text);
        var pb = c.Parameters.Add("$b", SqliteType.Text);
        var pid = c.Parameters.Add("$id", SqliteType.Integer);
        var n = 0;
        foreach (var g in guesses)
        {
            ps.Value = g.Status; pb.Value = g.Basis; pid.Value = g.TextId;
            n += c.ExecuteNonQuery();
        }
        tx.Commit();
        return n;
    }

    // status "" clears a manual choice so the automatic pass can fill it again.
    public void SetCopyrightStatus(int textId, string status, string basis)
    {
        using var conn = GetConnection();
        var c = conn.CreateCommand();
        if (string.IsNullOrEmpty(status))
            c.CommandText = "UPDATE texts SET copyright_status = NULL, copyright_basis = NULL, copyright_set_by = NULL WHERE id = $id";
        else
        {
            if (!CopyrightStatuses.Contains(status)) throw new ArgumentException("Unknown status.");
            c.CommandText = "UPDATE texts SET copyright_status = $s, copyright_basis = $b, copyright_set_by = 'manual' WHERE id = $id";
            c.Parameters.AddWithValue("$s", status);
            c.Parameters.AddWithValue("$b", basis?.Trim() ?? "");
        }
        c.Parameters.AddWithValue("$id", textId);
        c.ExecuteNonQuery();
    }

    // ── Admin: one hymn's words ──────────────────────────────────────────────

    public CopyrightGuess? GetLyricsHymn(int textId) => GetCopyrightGuesses().FirstOrDefault(g => g.TextId == textId);

    public (string Basis, List<LyricStanza> Rows) GetLyricsForEdit(int textId)
    {
        var rows = new List<LyricStanza>();
        var basis = "";
        using var conn = GetConnection();
        var b = conn.CreateCommand();
        b.CommandText = "SELECT copyright_basis FROM texts WHERE id = $id";
        b.Parameters.AddWithValue("$id", textId);
        basis = b.ExecuteScalar() as string ?? "";
        var c = conn.CreateCommand();
        c.CommandText = @"SELECT stanza_no, is_refrain, content, source_id, source_ref, status, published, import_note, pdf_page
                          FROM text_lyrics WHERE text_id = $id ORDER BY stanza_no, is_refrain";
        c.Parameters.AddWithValue("$id", textId);
        using var r = c.ExecuteReader();
        while (r.Read())
            rows.Add(new LyricStanza
            {
                StanzaNo = r.GetInt32(0), IsRefrain = r.GetInt64(1) == 1, Content = r.GetString(2), SourceId = r.GetInt32(3),
                SourceRef = r.IsDBNull(4) ? "" : r.GetString(4), Status = r.GetString(5), Published = r.GetInt64(6) == 1,
                ImportNote = r.IsDBNull(7) ? "" : r.GetString(7), PdfPage = r.IsDBNull(8) ? 0 : r.GetInt32(8),
            });
        return (basis, rows);
    }

    // The editor's text box: stanzas separated by a blank line. A block starting with "Refrain:" is the refrain and
    // is shown after the stanza before it. A leading stanza number ("1 " or "1.") is dropped; stanzas are numbered in order.
    public static List<LyricStanza> ParseLyricsBox(string box)
    {
        var list = new List<LyricStanza>();
        var blocks = System.Text.RegularExpressions.Regex.Split((box ?? "").Replace("\r\n", "\n").Trim(), @"\n\s*\n");
        var n = 0;
        foreach (var raw in blocks)
        {
            var lines = raw.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0).ToList();
            if (lines.Count == 0) continue;
            var first = lines[0].TrimStart();
            var refrain = System.Text.RegularExpressions.Regex.Match(first, @"^(refrain|chorus)\s*:?\s*", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (refrain.Success)
            {
                lines[0] = first.Substring(refrain.Length);
                if (lines[0].Length == 0) lines.RemoveAt(0);
                if (lines.Count == 0) continue;
                if (list.Any(x => x.IsRefrain && x.StanzaNo == n)) throw new ArgumentException($"Two refrains after stanza {n}.");
                list.Add(new LyricStanza { StanzaNo = n, IsRefrain = true, Content = string.Join("\n", lines.Select(l => l.Trim())) });
                continue;
            }
            lines[0] = System.Text.RegularExpressions.Regex.Replace(first, @"^\d{1,2}(\.|\s)\s*", "");
            n++;
            list.Add(new LyricStanza { StanzaNo = n, Content = string.Join("\n", lines.Select(l => l.Trim())) });
        }
        return list;
    }

    public static string LyricsToBox(IEnumerable<LyricStanza> rows) =>
        string.Join("\n\n", rows.Select(r => r.IsRefrain ? "Refrain:\n" + r.Content : $"{r.StanzaNo}. " + r.Content));

    // Replaces all of a hymn's words with the stanzas in the box, from one source.
    public int SaveHymnLyrics(int textId, string box, int sourceId, string sourceRef, string status, bool published)
    {
        if (status is not ("draft" or "verified")) throw new ArgumentException("Status must be draft or verified.");
        var rows = ParseLyricsBox(box);
        using var conn = GetConnection();
        if (rows.Count > 0)
        {
            var s = conn.CreateCommand();
            s.CommandText = "SELECT COUNT(*) FROM lyric_sources WHERE id = $id";
            s.Parameters.AddWithValue("$id", sourceId);
            if (Convert.ToInt32(s.ExecuteScalar()) == 0) throw new ArgumentException("Pick the source these words come from.");
        }
        var keepNote = "";
        if (status != "verified")
        {
            var nq = conn.CreateCommand();
            nq.CommandText = "SELECT import_note FROM text_lyrics WHERE text_id = $id AND import_note <> '' LIMIT 1";
            nq.Parameters.AddWithValue("$id", textId);
            keepNote = nq.ExecuteScalar() as string ?? "";
        }
        var pq = conn.CreateCommand();
        pq.CommandText = "SELECT pdf_page FROM text_lyrics WHERE text_id = $id AND source_id = $s AND pdf_page > 0 LIMIT 1";
        pq.Parameters.AddWithValue("$id", textId);
        pq.Parameters.AddWithValue("$s", sourceId);
        var keepPdfPage = pq.ExecuteScalar();
        using var tx = conn.BeginTransaction();
        var d = conn.CreateCommand();
        d.Transaction = tx;
        d.CommandText = "DELETE FROM text_lyrics WHERE text_id = $id";
        d.Parameters.AddWithValue("$id", textId);
        d.ExecuteNonQuery();
        foreach (var r in rows)
        {
            var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = @"INSERT INTO text_lyrics (text_id, stanza_no, is_refrain, content, source_id, source_ref, status, published, import_note, pdf_page)
                              VALUES ($t, $n, $r, $c, $s, $ref, $st, $p, $note, $pdf)";
            c.Parameters.AddWithValue("$note", keepNote);
            c.Parameters.AddWithValue("$pdf", keepPdfPage ?? DBNull.Value);
            c.Parameters.AddWithValue("$t", textId);
            c.Parameters.AddWithValue("$n", r.StanzaNo);
            c.Parameters.AddWithValue("$r", r.IsRefrain ? 1 : 0);
            c.Parameters.AddWithValue("$c", r.Content);
            c.Parameters.AddWithValue("$s", sourceId);
            c.Parameters.AddWithValue("$ref", sourceRef?.Trim() ?? "");
            c.Parameters.AddWithValue("$st", status);
            c.Parameters.AddWithValue("$p", published ? 1 : 0);
            c.ExecuteNonQuery();
        }
        tx.Commit();
        return rows.Count;
    }
}
