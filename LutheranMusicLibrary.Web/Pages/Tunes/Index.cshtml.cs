using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Tunes;
public class IndexModel : PageModel
{
    private readonly DatabaseService _db;
    public PagedResult<TuneSummary> Result { get; set; } = new();
    public string Query { get; set; } = "";
    public string Sort { get; set; } = "";
    public IndexModel(DatabaseService db) => _db = db;
    public void OnGet(string? q, string? sort)
    {
        var page = int.TryParse(Request.Query["page"], out var pg) && pg > 0 ? pg : 1; // a handler parameter named "page" never binds in Razor Pages
        Query = q ?? "";
        Sort = sort ?? "";
        Result = _db.SearchTunes(Query, Sort, page, 50);
    }
}
