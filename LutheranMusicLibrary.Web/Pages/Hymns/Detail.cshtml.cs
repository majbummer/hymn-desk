using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LutheranMusicLibrary.Web.Pages.Hymns;

public class DetailModel : PageModel
{
    private readonly DatabaseService _db;
    public HymnDetail? Hymn { get; set; }
    public List<ConfessionalSectionStub> ConfessionalConnections { get; set; } = new();
    public string? StanzaArc { get; set; }
    public List<DevotionSummary> HymnDevotions { get; set; } = new();
    public StudyNotes? StudyNotes { get; set; }
    public BackgroundNote? Background { get; set; }
    public HymnTranslations? Translations { get; set; }
    public List<ChurchYearDay> ChurchYear { get; set; } = new();
    public HymnWords Words { get; set; } = new();

    public DetailModel(DatabaseService db) => _db = db;

    public IActionResult OnGet(string slug)
    {
        Hymn = _db.GetHymnBySlug(slug);
        if (Hymn == null)
        {
            // A hymn merged into another (or retitled) keeps its old address working.
            var moved = _db.GetRedirectTextId(slug);
            var target = moved > 0 ? _db.GetTextSlug(moved) : null;
            return target != null && target != slug ? RedirectPermanent($"/hymns/{target}") : NotFound();
        }
        ConfessionalConnections = _db.GetConfessionalSectionsForHymn(Hymn.Id);
        StanzaArc = _db.GetStanzaArcForHymn(Hymn.Id);
        HymnDevotions = _db.GetDevotionsForHymn(Hymn.Id);
        StudyNotes = _db.GetStudyNotes(Hymn.Id);
        Background = _db.GetBackgroundNote(Hymn.Id);
        Translations = _db.GetHymnTranslations(Hymn.Id);
        ChurchYear = _db.GetChurchYearForHymn(Hymn.Id);
        Words = _db.GetHymnWords(Hymn.Id);
        Words.Title = Hymn.Title;
        Words.HymnalCount = Hymn.HymnalNumbers.Count;
        return Page();
    }
}
