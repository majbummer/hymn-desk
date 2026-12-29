using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Search;

// The header search box: hymns (title, author, first line), tunes (name, meter, origin) and people (name, country) in one place.
public class IndexModel : PageModel
{
    private readonly DatabaseService _db;
    public string Query { get; private set; } = "";
    public PagedResult<HymnSummary> Hymns { get; private set; } = new();
    public PagedResult<TuneSummary> Tunes { get; private set; } = new();
    public PagedResult<PersonSummary> People { get; private set; } = new();
    public const int Show = 8;
    public IndexModel(DatabaseService db) => _db = db;

    public void OnGet(string? q)
    {
        Query = (q ?? "").Trim();
        if (Query.Length == 0) return;
        Hymns = _db.SearchHymns(Query, "", "", "", 1, Show);
        Tunes = _db.SearchTunes(Query, "", 1, Show);
        People = _db.SearchPeople(Query, "", "", "", 1, Show);
    }
}
