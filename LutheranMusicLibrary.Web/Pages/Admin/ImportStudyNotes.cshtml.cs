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

    private string FilePath =>
        Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "import-data", "tlh_hymn_analyses_all.jsonl"));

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
