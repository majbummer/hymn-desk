using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class LyricsEditModel : PageModel
{
    private readonly DatabaseService _db;
    private readonly AdminService _admin;
    public LyricsEditModel(DatabaseService db, AdminService admin) { _db = db; _admin = admin; }

    public int Id { get; set; }
    public CopyrightGuess? Hymn { get; set; }
    public string SavedBasis { get; set; } = "";
    public List<LyricStanza> Rows { get; set; } = new();
    public List<LyricSource> Sources { get; set; } = new();
    public string Box { get; set; } = "";
    public int SourceId { get; set; }
    public string SourceRef { get; set; } = "";
    public int PdfPage { get; set; }
    public string WordsStatus { get; set; } = "draft";
    public bool Published { get; set; } = true;
    public HymnWords Public { get; set; } = new();
    public string? Message { get; set; }
    public string? Error { get; set; }

    public IActionResult OnGet(int id) { Id = id; Load(); return Hymn == null ? NotFound() : Page(); }

    public IActionResult OnPostStatus(int id, string status, string basis)
    {
        Id = id;
        try
        {
            _admin.Backup();
            _db.SetCopyrightStatus(id, status, basis);
            Message = string.IsNullOrEmpty(status) ? "Cleared. The next “set status from dates” run will fill it." : "Copyright status saved.";
        }
        catch (Exception ex) { Error = ex.Message; }
        Load();
        return Page();
    }

    public IActionResult OnPostWords(int id, string box, int sourceId, string sourceRef, string wordsStatus, bool published)
    {
        Id = id;
        try
        {
            _admin.Backup();
            var n = _db.SaveHymnLyrics(id, box, sourceId, sourceRef, wordsStatus, published);
            Message = n == 0 ? "All words removed for this hymn." : $"Saved {n} stanza/refrain rows.";
            Load();
        }
        catch (Exception ex)
        {
            // Keep what was typed so nothing is lost.
            Error = ex.Message;
            Load();
            Box = box ?? ""; SourceId = sourceId; SourceRef = sourceRef ?? ""; WordsStatus = wordsStatus; Published = published;
        }
        return Page();
    }

    private void Load()
    {
        Hymn = _db.GetLyricsHymn(Id);
        if (Hymn == null) return;
        Sources = _db.GetLyricSources();
        (SavedBasis, Rows) = _db.GetLyricsForEdit(Id);
        Box = DatabaseService.LyricsToBox(Rows);
        if (Rows.Count > 0)
        {
            SourceId = Rows[0].SourceId; SourceRef = Rows[0].SourceRef; PdfPage = Rows.Select(r => r.PdfPage).FirstOrDefault(p => p > 0);
            WordsStatus = Rows.All(r => r.Status == "verified") ? "verified" : "draft";
            Published = Rows.All(r => r.Published);
        }
        Public = _db.GetHymnWords(Id);
    }
}
