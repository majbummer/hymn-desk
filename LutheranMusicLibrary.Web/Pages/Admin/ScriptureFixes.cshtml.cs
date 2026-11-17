using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class ScriptureFixesModel : PageModel
{
    private readonly DatabaseService _db;
    private readonly AdminService _admin;
    private readonly IWebHostEnvironment _env;
    public ScriptureFixesModel(DatabaseService db, AdminService admin, IWebHostEnvironment env)
    { _db = db; _admin = admin; _env = env; }

    public List<ScriptureFixRow> Fixes { get; set; } = new();
    public string? Message { get; set; }
    public string? Error { get; set; }
    private string FixPath => Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "import-data", "scripture_fixes.csv"));

    public void OnGet() => Load();

    public IActionResult OnPost()
    {
        try { _admin.Backup(); Message = $"Fixed or removed {_db.RunScriptureFixes(FixPath)} Scripture references."; }
        catch (Exception ex) { Error = ex.Message; }
        Load();
        return Page();
    }

    private void Load()
    {
        try { Fixes = _db.PreviewScriptureFixes(FixPath); } catch (Exception ex) { Error ??= ex.Message; }
    }
}
