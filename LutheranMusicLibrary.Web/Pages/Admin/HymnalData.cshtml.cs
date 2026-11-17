using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

public class HymnalDataModel : PageModel
{
    private readonly DatabaseService _db;
    private readonly AdminService _admin;
    private readonly IWebHostEnvironment _env;
    public HymnalDataModel(DatabaseService db, AdminService admin, IWebHostEnvironment env)
    { _db = db; _admin = admin; _env = env; }

    public CrossrefPreview Crossref { get; set; } = new();
    public List<NumberFix> Fixes { get; set; } = new();
    public List<NumberAdd> Adds { get; set; } = new();
    public List<CorrectionRow> Corrections { get; set; } = new();
    public string? Message { get; set; }
    public string? Error { get; set; }

    private string Data(string file) => Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "import-data", file));
    private string CrossrefPath => Data("hymn_crossref_lcms_index_2022.csv");
    private string CorrectionsPath => Data("tlh_index_corrections.csv");

    public void OnGet() => Load();

    public IActionResult OnPostFixes()
    {
        Run(() => Message = $"Removed or replaced {_db.RunNumberFixes()} wrong hymnal numbers.");
        return Page();
    }

    public IActionResult OnPostAdds()
    {
        Run(() => Message = $"Added {_db.RunNumberAdds()} missing hymnal numbers.");
        return Page();
    }

    public IActionResult OnPostCrossref()
    {
        Run(() =>
        {
            var (n, s, h) = _db.RunCrossref(CrossrefPath);
            Message = $"Added {n} hymnal numbers, {s} Scripture references and {h} new hymnals.";
        });
        return Page();
    }

    public IActionResult OnPostYears()
    {
        Run(() => Message = $"Updated the year on {_db.ApplyCorrectionYears(CorrectionsPath)} hymn(s).");
        return Page();
    }

    private void Run(Action a)
    {
        try { _admin.Backup(); a(); }
        catch (Exception ex) { Error = ex.Message; }
        Load();
    }

    private void Load()
    {
        try { Fixes = _db.PreviewNumberFixes(); } catch (Exception ex) { Error ??= ex.Message; }
        try { Adds = _db.PreviewNumberAdds(); } catch (Exception ex) { Error ??= ex.Message; }
        try { Crossref = _db.PreviewCrossref(CrossrefPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { Corrections = _db.PreviewCorrections(CorrectionsPath); } catch (Exception ex) { Error ??= ex.Message; }
    }
}
