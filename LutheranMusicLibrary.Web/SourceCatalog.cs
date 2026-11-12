using System.Text;

// The works that background notes and author profiles cite. Each note ends with "Sources: a; b; c." and each
// item starts with one of these labels (or an alias), optionally followed by a detail such as a page title:
// "Hymnary.org, text 'Jesus, my truth, my way'". The /sources page lists these works and the notes that use them.

public record SourceEntry(
    string Key,          // URL slug: /sources/{key}
    string Name,         // display name
    string[] Labels,     // prefixes that identify this work in a "Sources:" line (first one is the standard form)
    string Citation,     // full citation
    string Group,        // "books" or "web"
    string Url,          // "" when there is no web address
    string About);       // one line on what it is and how Hymn Desk uses it

public static class SourceCatalog
{
    public static readonly List<SourceEntry> All = new()
    {
        // ── Books and reference works ──────────────────────────────────────────
        new("companion-to-the-hymnal", "Companion to the Hymnal",
            new[] { "Fred D. Gealy, Austin C. Lovelace and Carlton R. Young, Companion to the Hymnal", "Companion to the Hymnal" },
            "Fred D. Gealy, Austin C. Lovelace and Carlton R. Young, Companion to the Hymnal: A Handbook to the 1964 Methodist Hymnal (Nashville: Abingdon Press, 1970).",
            "books", "",
            "Handbook to the 1964 Methodist hymnal, with histories of each text and tune and biographies of authors and composers. Summarized in our own words."),
        new("lsb-companion-to-the-hymns", "Lutheran Service Book: Companion to the Hymns",
            new[] { "Lutheran Service Book: Companion to the Hymns" },
            "Joseph Herl, Peter C. Reske and Jon D. Vieker, eds., Lutheran Service Book: Companion to the Hymns, 2 vols. (St. Louis: Concordia Publishing House, 2019). ISBN 978-0-7586-1230-4 (vol. 1).",
            "books", "",
            "The official companion to Lutheran Service Book: text background, commentary, tune history and detailed source notes for every hymn. Summarized in our own words."),
        new("hymn-notes-for-church-bulletins", "Hymn Notes for Church Bulletins",
            new[] { "Austin C. Lovelace, Hymn Notes for Church Bulletins" },
            "Austin C. Lovelace, Hymn Notes for Church Bulletins (Chicago: GIA Publications, 1987).",
            "books", "",
            "Short notes on familiar hymns, written for church bulletins. Summarized in our own words."),
        new("with-one-voice-reference-companion", "With One Voice Reference Companion",
            new[] { "With One Voice Reference Companion" },
            "Marilyn Kay Stulken, With One Voice Reference Companion (Minneapolis: Augsburg Fortress, 2000).",
            "books", "",
            "Companion to the With One Voice hymnal supplement: text and tune histories and biographies. Summarized in our own words."),
        new("crusade-hymn-stories", "Crusade Hymn Stories",
            new[] { "Cliff Barrows and Don Hustad, Crusade Hymn Stories" },
            "Cliff Barrows and Don Hustad, eds., Crusade Hymn Stories (Chicago: Hope Publishing, 1967).",
            "books", "",
            "Stories behind hymns sung at the Billy Graham crusades. Summarized in our own words."),
        new("julian-dictionary-of-hymnology", "A Dictionary of Hymnology (Julian)",
            new[] { "John Julian, A Dictionary of Hymnology", "John Julian, Dictionary of Hymnology" },
            "John Julian, ed., A Dictionary of Hymnology: Setting Forth the Origin and History of Christian Hymns of All Ages and Nations, 2nd rev. ed. (London: John Murray, 1907).",
            "books", "",
            "The classic reference on hymn texts and their writers, in public domain. Many web sources (including Hymnary.org) reproduce its entries; where a note says \"citing Julian\", the fact comes from Julian by way of that site."),
        new("story-of-our-hymns", "The Story of Our Hymns (Ryden)",
            new[] { "E. E. Ryden, The Story of Our Hymns" },
            "Ernest Edwin Ryden, The Story of Our Hymns (Rock Island, Ill.: Augustana Book Concern, 1930).",
            "books", "",
            "Augustana Lutheran handbook of hymn stories, with an emphasis on Lutheran and Scandinavian hymnody. Some notes reach it through its CCEL edition."),
        new("lcms-hymn-of-the-day-studies", "The Word in Song: Hymn of the Day Studies",
            new[] { "LCMS Worship, The Word in Song" },
            "The Lutheran Church—Missouri Synod, Office of Worship, The Word in Song: Hymn of the Day Studies (Bible studies on the Lutheran Service Book Hymns of the Day, each written by an LCMS pastor or teacher).",
            "books", "",
            "Bible studies written for congregations. Hymn Desk uses them only for facts, in our own words, with the study's author named."),
        new("elh-handbook", "Evangelical Lutheran Hymnary Handbook",
            new[] { "Handbook to The Lutheran Hymnal", "Evangelical Lutheran Hymnary Handbook" },
            "Evangelical Lutheran Hymnary Handbook (Bethany Lutheran College, Mankato, Minn.), which quotes W. G. Polack, The Handbook to The Lutheran Hymnal (St. Louis: Concordia, 1942), and J. Dahle, Library of Christian Hymns.",
            "books", "https://chapel.blc.edu/comm/gargy/gargy1/elh.hymn.info.abc.html",
            "Online handbook to the Evangelical Lutheran Hymnary, made up largely of quotations from the TLH Handbook and Dahle. Summarized in our own words."),
        new("hymn-for-the-day", "Hymn for the Day (Gracia Grindal)",
            new[] { "Gracia Grindal, Hymn for the Day" },
            "Gracia Grindal, Hymn for the Day.",
            "books", "",
            "Reflections on lectionary hymns by the Lutheran hymnwriter and scholar Gracia Grindal."),
        new("hymns-of-the-eastern-church", "Hymns of the Eastern Church (Neale)",
            new[] { "Neale, Hymns of the Eastern Church" },
            "John Mason Neale, Hymns of the Eastern Church (read in the online editions at Bible Hub and sacred-texts.com).",
            "books", "",
            "Neale's translations from the Greek, with his introductions to each hymn and writer."),

        // ── Websites ───────────────────────────────────────────────────────────
        new("hymnary-org", "Hymnary.org",
            new[] { "Hymnary.org" },
            "Hymnary.org: A Comprehensive Index of Hymns and Hymnals (Hymnary.org).",
            "web", "https://hymnary.org",
            "Database of hymn texts, tunes, people and hymnals. Many of its text and person pages reproduce Julian's Dictionary of Hymnology."),
        new("canterbury-dictionary", "Canterbury Dictionary of Hymnology",
            new[] { "Canterbury Dictionary of Hymnology" },
            "The Canterbury Dictionary of Hymnology (Canterbury Press, online).",
            "web", "https://hymnology.hymnsam.co.uk",
            "The modern successor to Julian. Much of it is available only by subscription; Hymn Desk used the freely viewable parts of its entries."),
        new("hymnology-archive", "Hymnology Archive",
            new[] { "Hymnology Archive" },
            "Hymnology Archive (hymnologyarchive.com).",
            "web", "https://www.hymnologyarchive.com",
            "Detailed research articles on individual hymn texts and tunes."),
        new("ccel", "Christian Classics Ethereal Library (CCEL)",
            new[] { "CCEL" },
            "Christian Classics Ethereal Library (ccel.org).",
            "web", "https://www.ccel.org",
            "Online editions of older books, including Watts's Psalms and Hymns, the Olney Hymns, Winkworth's translations, Ryden's Story of Our Hymns and The Lutheran Hymnal."),
        new("wikipedia", "Wikipedia",
            new[] { "Wikipedia", "German Wikipedia" },
            "Wikipedia (English and German editions).",
            "web", "https://en.wikipedia.org",
            "Articles on individual hymns, chorales and people, used for facts that agree with other sources."),
        new("umc-history-of-hymns", "History of Hymns (UMC Discipleship)",
            new[] { "UMC Discipleship, History of Hymns" },
            "\"History of Hymns\" series, Discipleship Ministries of The United Methodist Church.",
            "web", "https://www.umcdiscipleship.org",
            "Weekly articles on the history of individual hymns."),
        new("lutheran-chorale-book", "Lutheran Chorale Book",
            new[] { "Lutheran Chorale Book" },
            "Lutheran Chorale Book (lutheranchoralebook.com).",
            "web", "https://lutheranchoralebook.com",
            "Texts and tunes of Lutheran chorales, with notes on sources and translations."),
        new("bach-cantatas", "Bach Cantatas Website",
            new[] { "Bach Cantatas Website" },
            "Bach Cantatas Website (bach-cantatas.com).",
            "web", "https://www.bach-cantatas.com",
            "Pages on the chorale texts and melodies Bach set, and on their authors."),
        new("praise-org-uk", "praise.org.uk",
            new[] { "praise.org.uk" },
            "praise.org.uk hymn pages.",
            "web", "https://www.praise.org.uk",
            "Short histories of hymns in British use."),
        new("cyber-hymnal", "The Cyber Hymnal",
            new[] { "Cyber Hymnal" },
            "The Cyber Hymnal (also known as NetHymnal).",
            "web", "https://www.nethymnal.org",
            "Hymn texts with short notes and biographies."),
        new("project-wittenberg", "Project Wittenberg",
            new[] { "Project Wittenberg" },
            "Project Wittenberg, Concordia Theological Seminary, Fort Wayne (CTSFW).",
            "web", "https://www.projectwittenberg.org",
            "Electronic texts of Lutheran writings and hymns, including TLH texts and Norwegian and Danish originals."),
        new("bethany-hymnal-blog", "Bethany Hymnal blog",
            new[] { "Bethany Hymnal blog" },
            "Bethany Hymnal blog (bethanyhymnal.blogspot.com).",
            "web", "https://bethanyhymnal.blogspot.com",
            "Posts on hymns in The Lutheran Hymnal, one hymn at a time."),
        new("lutheran-spokesman", "Lutheran Spokesman",
            new[] { "Lutheran Spokesman" },
            "Lutheran Spokesman (magazine).",
            "web", "",
            "Articles on hymns and hymnwriters."),
        new("deutsche-biographie", "Deutsche Biographie",
            new[] { "Deutsche Biographie" },
            "Deutsche Biographie, including the Allgemeine Deutsche Biographie (ADB).",
            "web", "https://www.deutsche-biographie.de",
            "Standard German biographical dictionary, for the lives of German hymnwriters."),
        new("bible-hub", "Bible Hub",
            new[] { "Bible Hub" },
            "Bible Hub library texts (biblehub.com).",
            "web", "https://biblehub.com",
            "Online texts of older hymn books and commentaries."),
        new("matthaus-glyptes", "Matthäus Glyptes blog",
            new[] { "Matthäus Glyptes blog" },
            "Matthäus Glyptes (blog on Lutheran hymnody).",
            "web", "",
            "Essays on Lutheran hymns and their German originals."),
        new("cpdl", "Choral Public Domain Library (CPDL)",
            new[] { "CPDL" },
            "Choral Public Domain Library (cpdl.org).",
            "web", "https://www.cpdl.org",
            "Free choral scores, with notes on texts and settings."),
        new("imslp", "IMSLP",
            new[] { "IMSLP" },
            "IMSLP / Petrucci Music Library (imslp.org).",
            "web", "https://imslp.org",
            "Free scores, including historical hymnals and chorale settings."),
        new("musicanet", "musicanet",
            new[] { "musicanet" },
            "musicanet choral music database (musicanet.org).",
            "web", "https://www.musicanet.org",
            "Choral settings of hymn texts."),
    };

    public static SourceEntry? ByKey(string key) =>
        All.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

    // The catalog entry a single "Sources:" item belongs to, by its leading label (longest label wins).
    public static SourceEntry? Match(string item)
    {
        var t = item.Trim();
        SourceEntry? best = null; int bestLen = 0;
        foreach (var e in All)
            foreach (var label in e.Labels)
                if (label.Length > bestLen && t.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                {
                    best = e; bestLen = label.Length;
                }
        return best;
    }

    // Split "a; b (c; d); e." into items, ignoring semicolons inside brackets.
    public static List<string> SplitItems(string sources)
    {
        var items = new List<string>();
        var sb = new StringBuilder();
        int depth = 0;
        foreach (var ch in sources.Trim().TrimEnd('.'))
        {
            if (ch == '(' || ch == '[') depth++;
            else if ((ch == ')' || ch == ']') && depth > 0) depth--;
            if (ch == ';' && depth == 0) { Add(); continue; }
            sb.Append(ch);
        }
        Add();
        return items;

        void Add()
        {
            var s = sb.ToString().Trim();
            if (s.Length > 0) items.Add(s);
            sb.Clear();
        }
    }

    // Split a note into its body and its trailing "Sources:" (or "Source:") line.
    public static (string Body, string Sources) SplitNote(string note)
    {
        var a = note.LastIndexOf("Sources:", StringComparison.Ordinal);
        var b = note.LastIndexOf("Source:", StringComparison.Ordinal);
        int i; int len;
        if (a >= 0 && a >= b) { i = a; len = "Sources:".Length; }
        else if (b >= 0) { i = b; len = "Source:".Length; }
        else return (note.Trim(), "");
        if (i == 0) return ("", note.Substring(len).Trim());
        return (note.Substring(0, i).Trim(), note.Substring(i + len).Trim());
    }
}
