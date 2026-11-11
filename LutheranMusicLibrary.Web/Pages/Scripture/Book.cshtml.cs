using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Scripture;
public class BookModel : PageModel
{
    private readonly DatabaseService _db;
    public ScriptureBookDetail? Detail { get; set; }
    public BookModel(DatabaseService db) => _db = db;
    public IActionResult OnGet(string book)
    {
        Detail = _db.GetScriptureBook(book);
        if (Detail == null) return NotFound();
        return Page();
    }
}
