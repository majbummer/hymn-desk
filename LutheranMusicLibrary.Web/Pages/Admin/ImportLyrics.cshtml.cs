using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class ImportLyricsModel : PageModel
{
    private readonly DatabaseService _db;
    private readonly AdminService _admin;
    private readonly IWebHostEnvironment _env;
    public ImportLyricsModel(DatabaseService db, AdminService admin, IWebHostEnvironment env) { _db = db; _admin = admin; _env = env; }

    [BindProperty(SupportsGet = true)] public string File { get; set; } = "openhymnal_2026.11_words.jsonl";
    public List<string> Files { get; set; } = new();
    public List<LyricSource> Sources { get; set; } = new();
    public LyricsImportPreview Preview { get; set; } = new();
    public string? Message { get; set; }
    public string? Error { get; set; }

    private string Dir => Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "import-data"));
    private string FilePath => Path.Combine(Dir, Path.GetFileName(File));

    public void OnGet() => Load();

    public IActionResult OnPost(int sourceId)
    {
        try
        {
            _admin.Backup();
            Message = $"Loaded words for {_db.RunLyricsImport(FilePath, sourceId)} hymns as drafts.";
        }
        catch (Exception ex) { Error = ex.Message; }
        Load();
        return Page();
    }

    public IActionResult OnPostRecite(int sourceId)
    {
        try
        {
            _admin.Backup();
            Message = $"Updated the citation and PDF page on {_db.ReciteHymnNumbers(FilePath, sourceId)} hymns.";
        }
        catch (Exception ex) { Error = ex.Message; }
        Load();
        return Page();
    }

    private void Load()
    {
        try
        {
            Files = Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*_words.jsonl").Select(Path.GetFileName).OfType<string>().OrderBy(f => f).ToList() : new();
            Sources = _db.GetLyricSources();
            Preview = _db.PreviewLyricsImport(FilePath);
        }
        catch (Exception ex) { Error ??= ex.Message; }
    }
}
