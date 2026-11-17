using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Sources;
public class IndexModel : PageModel
{
    private readonly DatabaseService _db;
    public IndexModel(DatabaseService db) => _db = db;
    public SourcesIndex Index { get; set; } = new();
    public void OnGet() => Index = _db.GetSourcesIndex();
}
