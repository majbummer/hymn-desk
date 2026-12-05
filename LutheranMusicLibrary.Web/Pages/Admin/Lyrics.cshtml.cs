using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class LyricsModel : PageModel
{
    private readonly DatabaseService _db;
    private readonly AdminService _admin;
    public LyricsModel(DatabaseService db, AdminService admin) { _db = db; _admin = admin; }

    public LyricsOverview Overview { get; set; } = new();
    public List<CopyrightGuess> Guesses { get; set; } = new();
    public List<CopyrightGuess> Shown { get; set; } = new();
    public int Pending { get; set; }   // hymns whose automatic status would change
    public string? Message { get; set; }
    public string? Error { get; set; }

    [BindProperty(SupportsGet = true)] public string Status { get; set; } = "check";
    [BindProperty(SupportsGet = true)] public string Q { get; set; } = "";

    public void OnGet() => Load();

    public IActionResult OnPostApply()
    {
        Run(() => { _admin.Backup(); Message = $"Copyright status set from the dates on {_db.ApplyCopyrightGuesses():N0} hymns. Hymns you set by hand were left alone."; });
        return Page();
    }

    public IActionResult OnPostAddSource(string title, int? year, string publisher, string url, string notes,
                                         bool declaredPublicDomain, string localFile, int pdfPageOffset)
    {
        Run(() =>
        {
            if (!string.IsNullOrWhiteSpace(localFile) && !System.IO.File.Exists(localFile.Trim().Trim('"')))
                throw new ArgumentException($"Couldn't find the file {localFile}.");
            _admin.Backup();
            _db.AddLyricSource(title, year, publisher, url, notes, declaredPublicDomain, localFile, pdfPageOffset);
            Message = $"Added source “{title}”.";
        });
        return Page();
    }

    public IActionResult OnPostEditSource(int id, string title, int? year, string publisher, string url, string notes,
                                          bool declaredPublicDomain, string localFile, int pdfPageOffset)
    {
        Run(() =>
        {
            if (!string.IsNullOrWhiteSpace(localFile) && !System.IO.File.Exists(localFile.Trim().Trim('"')))
                throw new ArgumentException($"Couldn't find the file {localFile}.");
            _admin.Backup();
            _db.UpdateLyricSource(id, title, year, publisher, url, notes, declaredPublicDomain, localFile, pdfPageOffset);
            Message = $"Saved source #{id}.";
        });
        return Page();
    }

    public IActionResult OnPostDeleteSource(int id)
    {
        Run(() => { _admin.Backup(); _db.DeleteLyricSource(id); Message = $"Deleted source #{id}."; });
        return Page();
    }

    public IActionResult OnPostDropOld(bool confirm)
    {
        Run(() =>
        {
            if (!confirm) throw new ArgumentException("Tick the box to confirm.");
            _admin.Backup();
            _db.DropOldStanzasTable();
            Message = "The old stanzas table is gone. A copy is in the admin-backups folder.";
        });
        return Page();
    }

    private void Run(Action a)
    {
        try { a(); } catch (Exception ex) { Error = ex.Message; }
        Load();
    }

    private void Load()
    {
        try
        {
            Overview = _db.GetLyricsOverview();
            Guesses = _db.GetCopyrightGuesses();
            Pending = Guesses.Count(g => g.SetBy != "manual" && g.CurrentStatus != g.Status);
            IEnumerable<CopyrightGuess> list = Guesses;
            var current = (CopyrightGuess g) => string.IsNullOrEmpty(g.CurrentStatus) ? g.Status : g.CurrentStatus;
            if (Status == "words") list = list.Where(g => g.LyricRows > 0);
            else if (Status == "manual") list = list.Where(g => g.SetBy == "manual");
            else if (Status != "all") list = list.Where(g => current(g) == Status);
            if (!string.IsNullOrWhiteSpace(Q))
                list = list.Where(g => g.Title.Contains(Q.Trim(), StringComparison.OrdinalIgnoreCase)
                                    || g.Translator.Contains(Q.Trim(), StringComparison.OrdinalIgnoreCase));
            Shown = list.ToList();
        }
        catch (Exception ex) { Error ??= ex.Message; }
    }
}
