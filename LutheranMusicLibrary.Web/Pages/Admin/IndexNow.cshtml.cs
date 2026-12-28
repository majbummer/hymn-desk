using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class IndexNowModel : PageModel
{
    private readonly DatabaseService _db;
    public IndexNowModel(DatabaseService db) => _db = db;

    public int UrlCount { get; set; }
    public List<string>? Results { get; set; }

    public void OnGet() => UrlCount = _db.GetAllSitemapPaths().Count;

    public async Task<IActionResult> OnPostAsync()
    {
        var paths = _db.GetAllSitemapPaths();
        UrlCount = paths.Count;
        Results = await IndexNow.SubmitAsync(paths.Select(p => Seo.BaseUrl + p));
        return Page();
    }
}
