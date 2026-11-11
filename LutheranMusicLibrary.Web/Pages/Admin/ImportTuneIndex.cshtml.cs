using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class ImportTuneIndexModel : PageModel
{
    private readonly DatabaseService _db;
    private readonly AdminService _admin;
    private readonly IWebHostEnvironment _env;
    public ImportTuneIndexModel(DatabaseService db, AdminService admin, IWebHostEnvironment env)
    { _db = db; _admin = admin; _env = env; }

    public TuneIndexImportPreview Preview { get; set; } = new();
    public int? Imported { get; set; }
    public string? Error { get; set; }
    private string FilePath => Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "import-data", "tune_index.jsonl"));

    public void OnGet() => Load();

    public IActionResult OnPost()
    {
        try { _admin.Backup(); Imported = _db.RunTuneIndexImport(FilePath); }
        catch (Exception ex) { Error = ex.Message; }
        Load();
        return Page();
    }

    private void Load()
    {
        try { Preview = _db.PreviewTuneIndex(FilePath); }
        catch (Exception ex) { Error ??= ex.Message; }
    }
}
