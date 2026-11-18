using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;


// Author and translator profiles (import-data/person_profiles.jsonl): a short summary, a life sketch,
// a paragraph on the person's hymn writing, sources, and the person's hymns in TLH/LSB.
// One row per person in person_profiles, keyed to people.id.

public class PersonProfile
{
    public int PersonId { get; set; }
    public string Name { get; set; } = "";
    public string Dates { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Biography { get; set; } = "";
    public string AsHymnwriter { get; set; } = "";
    public List<string> Sources { get; set; } = new();
    public List<ProfileHymn> Hymns { get; set; } = new();
}

public class ProfileHymn
{
    public string Hymnal { get; set; } = "";
    public string Number { get; set; } = "";
    public string Title { get; set; } = "";
    public string Roles { get; set; } = "";
    public string Slug { get; set; } = "";   // empty when the hymn isn't found in texts
}

public class ProfileImportRow
{
    public string Name { get; set; } = "";
    public string Dates { get; set; } = "";
    public int? PersonId { get; set; }
    public string DbName { get; set; } = "";
    public string Status { get; set; } = "";   // name | alias | surname+year | ambiguous | missing
    public string Note { get; set; } = "";
    public bool AlreadyImported { get; set; }
    public JsonElement Data { get; set; }
}

public class ProfileImportPreview
{
    public string FilePath { get; set; } = "";
    public bool FileFound { get; set; }
    public List<ProfileImportRow> Rows { get; set; } = new();
    public int Matched => Rows.Count(r => r.PersonId != null);
}

public partial class DatabaseService
{
    private void EnsurePersonProfileTable(SqliteConnection conn)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS person_profiles (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                person_id INTEGER NOT NULL UNIQUE,
                name TEXT NOT NULL,
                dates TEXT,
                roles TEXT,
                summary TEXT,
                biography TEXT,
                as_hymnwriter TEXT,
                library_hymns TEXT,      -- JSON list of {hymnal, number, title, roles}
                sources TEXT,            -- JSON list of strings
                review_status TEXT,
                published INTEGER NOT NULL DEFAULT 1,
                imported_at TEXT
            );";
        cmd.ExecuteNonQuery();
    }

    // Lowercase ASCII letters and spaces only, so 'Døving', 'Doving' and 'DOVING' compare equal.
    public static string FoldName(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var n = s.Replace("ø", "o").Replace("Ø", "O").Replace("æ", "ae").Replace("ß", "ss").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in n)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetter(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    // "Luther, Martin" -> "martin luther"; otherwise the folded name.
    private static string FoldPersonName(string? s)
    {
        if (s != null && s.Contains(',') && s.Split(',').Length == 2)
        {
            var parts = s.Split(',');
            return FoldName(parts[1] + " " + parts[0]);
        }
        return FoldName(s);
    }

    private static string Surname(string folded) => folded.Split(' ').LastOrDefault() ?? "";

    private List<(int Id, string Name, int Born)> LoadPeople(SqliteConnection conn)
    {
        var list = new List<(int, string, int)>();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, birth_year FROM people";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add((r.GetInt32(0), r.IsDBNull(1) ? "" : r.GetString(1), r.IsDBNull(2) ? 0 : Convert.ToInt32(r.GetValue(2))));
        return list;
    }

    public ProfileImportPreview PreviewPersonProfiles(string path)
    {
        var p = new ProfileImportPreview { FilePath = path, FileFound = File.Exists(path) };
        if (!p.FileFound) return p;
        using var conn = GetConnection();
        EnsurePersonProfileTable(conn);
        var people = LoadPeople(conn);
        var done = new HashSet<int>();
        var dc = conn.CreateCommand();
        dc.CommandText = "SELECT person_id FROM person_profiles";
        using (var r = dc.ExecuteReader()) while (r.Read()) done.Add(r.GetInt32(0));

        var byName = people.GroupBy(x => FoldPersonName(x.Name)).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var e = JsonDocument.Parse(line).RootElement.Clone();
            var row = new ProfileImportRow
            {
                Name = e.GetProperty("name").GetString() ?? "",
                Dates = e.TryGetProperty("dates", out var d) ? d.GetString() ?? "" : "",
                Data = e,
            };
            int born = e.TryGetProperty("birth_year", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt32() : 0;

            void Take(List<(int Id, string Name, int Born)> hits, string status)
            {
                if (hits.Count == 1) { row.PersonId = hits[0].Id; row.DbName = hits[0].Name; row.Status = status; }
                else { row.Status = "ambiguous"; row.Note = string.Join(" | ", hits.Select(h => $"#{h.Id} {h.Name} ({h.Born})")); }
            }

            var key = FoldName(row.Name);
            if (byName.TryGetValue(key, out var exact)) Take(exact, "name");
            else
            {
                var aliasHits = e.TryGetProperty("aliases", out var al)
                    ? al.EnumerateArray().Select(a => FoldPersonName(a.GetString()))
                        .Where(byName.ContainsKey).SelectMany(k => byName[k]).Distinct().ToList()
                    : new();
                if (aliasHits.Count > 0) Take(aliasHits, "alias");
                else
                {
                    var sur = Surname(key);
                    var bySurYear = born > 0
                        ? people.Where(x => x.Born == born && Surname(FoldPersonName(x.Name)) == sur).ToList()
                        : new();
                    if (bySurYear.Count > 0) Take(bySurYear, "surname+year");
                    else
                    {
                        row.Status = "missing";
                        var similar = people.Where(x => Surname(FoldPersonName(x.Name)) == sur).Take(5).ToList();
                        if (similar.Count > 0) row.Note = "Same surname: " + string.Join(" | ", similar.Select(h => $"#{h.Id} {h.Name} ({h.Born})"));
                    }
                }
            }
            if (row.PersonId is int id) row.AlreadyImported = done.Contains(id);
            p.Rows.Add(row);
        }
        // Two profiles must not land on the same person.
        foreach (var g in p.Rows.Where(r => r.PersonId != null).GroupBy(r => r.PersonId).Where(g => g.Count() > 1))
            foreach (var r in g) { r.Note = "Two profiles match this person: " + string.Join(", ", g.Select(x => x.Name)); r.PersonId = null; r.Status = "ambiguous"; }
        return p;
    }

    // Imports matched profiles; with createMissing, adds a people row for each unmatched profile first.
    // Re-importing refreshes the text but keeps the 'published' choice.
    public (int Imported, int Created) RunPersonProfileImport(string path, bool createMissing)
    {
        var preview = PreviewPersonProfiles(path);
        using var conn = GetConnection();
        EnsurePersonProfileTable(conn);
        using var tx = conn.BeginTransaction();
        var peopleCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pc = conn.CreateCommand(); pc.Transaction = tx;
        pc.CommandText = "PRAGMA table_info(people)";
        using (var r = pc.ExecuteReader()) while (r.Read()) peopleCols.Add(r.GetString(1));

        int imported = 0, created = 0;
        foreach (var row in preview.Rows)
        {
            var e = row.Data;
            var id = row.PersonId;
            if (id == null && createMissing && row.Status == "missing")
            {
                var cols = new List<string> { "name" };
                var ins = conn.CreateCommand(); ins.Transaction = tx;
                ins.Parameters.AddWithValue("$name", row.Name);
                if (peopleCols.Contains("sort_name"))
                {
                    var parts = row.Name.Split(' ');
                    cols.Add("sort_name");
                    ins.Parameters.AddWithValue("$sort_name", parts.Length > 1 ? parts[^1] + ", " + string.Join(" ", parts[..^1]) : row.Name);
                }
                foreach (var (col, prop) in new[] { ("birth_year", "birth_year"), ("death_year", "death_year") })
                    if (peopleCols.Contains(col) && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number)
                    { cols.Add(col); ins.Parameters.AddWithValue("$" + col, v.GetInt32()); }
                ins.CommandText = $"INSERT INTO people ({string.Join(", ", cols)}) VALUES ({string.Join(", ", cols.Select(c => "$" + c))}); SELECT last_insert_rowid();";
                id = Convert.ToInt32(ins.ExecuteScalar());
                created++;
            }
            if (id == null) continue;

            var cmd = conn.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO person_profiles (person_id, name, dates, roles, summary, biography, as_hymnwriter, library_hymns, sources, review_status, published, imported_at)
                VALUES ($pid, $name, $dates, $roles, $summary, $bio, $hw, $hymns, $sources, $rs, 1, datetime('now'))
                ON CONFLICT(person_id) DO UPDATE SET
                    name = excluded.name, dates = excluded.dates, roles = excluded.roles, summary = excluded.summary,
                    biography = excluded.biography, as_hymnwriter = excluded.as_hymnwriter, library_hymns = excluded.library_hymns,
                    sources = excluded.sources, review_status = excluded.review_status, imported_at = excluded.imported_at;";
            string S(string prop) => e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            string J(string prop) => e.TryGetProperty(prop, out var v) ? v.GetRawText() : "[]";
            cmd.Parameters.AddWithValue("$pid", id.Value);
            cmd.Parameters.AddWithValue("$name", row.Name);
            cmd.Parameters.AddWithValue("$dates", S("dates"));
            cmd.Parameters.AddWithValue("$roles", e.TryGetProperty("roles", out var ro) ? string.Join(",", ro.EnumerateArray().Select(x => x.GetString())) : "");
            cmd.Parameters.AddWithValue("$summary", S("summary"));
            cmd.Parameters.AddWithValue("$bio", S("biography"));
            cmd.Parameters.AddWithValue("$hw", S("as_hymnwriter"));
            cmd.Parameters.AddWithValue("$hymns", J("library_hymns"));
            cmd.Parameters.AddWithValue("$sources", J("sources"));
            cmd.Parameters.AddWithValue("$rs", S("review_status"));
            cmd.ExecuteNonQuery();
            imported++;
        }
        tx.Commit();
        return (imported, created);
    }

    public PersonProfile? GetPersonProfile(int personId)
    {
        try
        {
            using var conn = GetConnection();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name, dates, summary, biography, as_hymnwriter, library_hymns, sources FROM person_profiles WHERE person_id = $id AND published = 1";
            cmd.Parameters.AddWithValue("$id", personId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            string G(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
            var p = new PersonProfile
            {
                PersonId = personId, Name = G(0), Dates = G(1), Summary = G(2), Biography = G(3), AsHymnwriter = G(4),
            };
            var hymnsJson = G(5); var sourcesJson = G(6);
            r.Close();
            if (sourcesJson.Length > 0)
                p.Sources = JsonSerializer.Deserialize<List<string>>(sourcesJson) ?? new();
            if (hymnsJson.Length > 0)
            {
                using var doc = JsonDocument.Parse(hymnsJson);
                foreach (var h in doc.RootElement.EnumerateArray())
                {
                    var ph = new ProfileHymn
                    {
                        Hymnal = h.GetProperty("hymnal").GetString() ?? "",
                        Number = h.GetProperty("number").GetString() ?? "",
                        Title = h.GetProperty("title").GetString() ?? "",
                        Roles = h.TryGetProperty("roles", out var ro) ? string.Join(", ", ro.EnumerateArray().Select(x => x.GetString())) : "",
                    };
                    // Link to the hymn in this database that carries that hymnal number.
                    var q = conn.CreateCommand();
                    q.CommandText = @"SELECT t.id, t.title FROM text_hymnal_numbers n JOIN hymnals hy ON hy.id = n.hymnal_id
                                      JOIN texts t ON t.id = n.text_id
                                      WHERE hy.code = $c AND n.number = $n ORDER BY t.id LIMIT 1";
                    q.Parameters.AddWithValue("$c", ph.Hymnal);
                    q.Parameters.AddWithValue("$n", ph.Number);
                    using (var qr = q.ExecuteReader()) if (qr.Read()) ph.Slug = HymnSlug(qr.GetInt32(0), qr.GetString(1));
                    p.Hymns.Add(ph);
                }
            }
            return p;
        }
        catch { return null; }   // table not there yet
    }
}
