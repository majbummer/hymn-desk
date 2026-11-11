using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class ImportPersonProfilesModel : PageModel
{
    private readonly DatabaseService _db;
    private readonly AdminService _admin;
    private readonly IWebHostEnvironment _env;
    public ImportPersonProfilesModel(DatabaseService db, AdminService admin, IWebHostEnvironment env)
    { _db = db; _admin = admin; _env = env; }

    public ProfileImportPreview Preview { get; set; } = new();
    public (int Imported, int Created)? Result { get; set; }
    public string? Error { get; set; }

    [BindProperty] public bool CreateMissing { get; set; }

    private string FilePath => Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "import-data", "person_profiles.jsonl"));

    public void OnGet() => Load();

    public IActionResult OnPost()
    {
        try
        {
            _admin.Backup();
            Result = _db.RunPersonProfileImport(FilePath, CreateMissing);
        }
        catch (Exception ex) { Error = ex.Message; }
        Load();
        return Page();
    }

    private void Load()
    {
        try { Preview = _db.PreviewPersonProfiles(FilePath); }
        catch (Exception ex) { Error ??= ex.Message; }
    }
}
