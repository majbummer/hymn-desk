using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.TuneIndex;
public class IndexModel : PageModel
{
    private readonly DatabaseService _db;
    public List<TuneIndexEntry> Entries { get; set; } = new();
    public IndexModel(DatabaseService db) => _db = db;
    public void OnGet() => Entries = _db.GetTuneIndex();
}
