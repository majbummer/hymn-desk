using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Scripture;
public class IndexModel : PageModel
{
    private readonly DatabaseService _db;
    public List<ScriptureBookCount> Books { get; set; } = new();
    public IndexModel(DatabaseService db) => _db = db;
    public void OnGet() => Books = _db.GetScriptureBooks();
}
