using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Tunes;
public class DetailModel : PageModel
{
    private readonly DatabaseService _db;
    public TuneDetail? Tune { get; set; }
    public List<TuneIndexHymn> TlhHymns { get; set; } = new();
    public List<TuneIndexNote> TuneNotes { get; set; } = new();
    public DetailModel(DatabaseService db) => _db = db;
    public IActionResult OnGet(string slug)
    {
        Tune = _db.GetTuneBySlug(slug);
        if (Tune == null)
        {
            // A renamed or merged tune keeps its old address working.
            var moved = _db.GetTuneRedirect(slug);
            return moved != null && moved != slug ? RedirectPermanent($"/tunes/{moved}") : NotFound();
        }
        (TlhHymns, TuneNotes) = _db.GetTuneIndexForTune(Tune.Id); return Page(); }
}
