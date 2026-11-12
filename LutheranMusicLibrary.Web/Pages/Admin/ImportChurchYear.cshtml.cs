using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class ImportChurchYearModel : PageModel
{
    private readonly DatabaseService _db;
    private readonly AdminService _admin;
    private readonly IWebHostEnvironment _env;
    public ImportChurchYearModel(DatabaseService db, AdminService admin, IWebHostEnvironment env)
    { _db = db; _admin = admin; _env = env; }

    public ChurchYearImportPreview Preview { get; set; } = new();
    public int? Imported { get; set; }
    public string? Error { get; set; }

    private string Data(string file) => Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "import-data", file));
    private string Placements => Data("lectionary_placements.jsonl");
    private string Official => Data("hymn_of_the_day_official.csv");

    public void OnGet() => Load();

    public IActionResult OnPost()
    {
        try
        {
            _admin.Backup();
            Imported = _db.RunChurchYearImport(Placements, Official);
        }
        catch (Exception ex) { Error = ex.Message; }
        Load();
        return Page();
    }

    private void Load()
    {
        try { Preview = _db.PreviewChurchYearImport(Placements, Official); }
        catch (Exception ex) { Error ??= ex.Message; }
    }
}
