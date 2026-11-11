using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class ImportStudyNotesModel : PageModel
{
    private readonly DatabaseService _db;
    private readonly AdminService _admin;
    private readonly IWebHostEnvironment _env;
    public ImportStudyNotesModel(DatabaseService db, AdminService admin, IWebHostEnvironment env)
    { _db = db; _admin = admin; _env = env; }

    public StudyImportPreview Preview { get; set; } = new();
    public StudyImportResult? Result { get; set; }
    public string? Error { get; set; }

    // Which notes file to import. Only these names are accepted.
    public static readonly (string File, string Label)[] Files =
    {
        ("tlh_hymn_analyses_all.jsonl", "TLH hymns (617)"),
        ("lsb_hymn_analyses_phase2.jsonl", "LSB hymns, phase 2 (18)"),
        ("lsb_hotd_analyses_opus.jsonl", "LSB Hymns of the Day (17)"),
    };

    [BindProperty(Name = "file", SupportsGet = true)]
    public string? Src { get; set; }

    public string FileName => Files.Any(f => f.File == Src) ? Src! : Files[0].File;

    private string FilePath =>
        Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "import-data", FileName));

    public void OnGet() => Load();

    public IActionResult OnPost(bool includeCheck)
    {
        try
        {
            _admin.Backup();
            Result = _db.RunStudyImport(FilePath, includeCheck);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        Load();
        return Page();
    }

    private void Load()
    {
        try { Preview = _db.PreviewStudyImport(FilePath); }
        catch (Exception ex) { Error ??= ex.Message; }
    }
}
