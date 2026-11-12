using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Sources;
public class DetailModel : PageModel
{
    private readonly DatabaseService _db;
    public DetailModel(DatabaseService db) => _db = db;
    public SourceUsage? Work { get; set; }
    public IActionResult OnGet(string key)
    {
        var e = SourceCatalog.ByKey(key);
        if (e == null) return NotFound();
        Work = _db.GetSourcesIndex().Works.First(w => w.Entry.Key == e.Key);
        return Page();
    }
}
