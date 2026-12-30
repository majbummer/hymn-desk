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
    public List<FieldFix> FieldFixes { get; set; } = new();
    public List<AuditRow> Audit { get; set; } = new();
    public List<FileFieldFix> AuthorFixes { get; set; } = new();
    public List<LyricFix> LyricFixes { get; set; } = new();
    public List<PersonFix> PeopleFixes { get; set; } = new();
    public List<PersonMerge> Merges { get; set; } = new();
    public RoleResync Roles { get; set; } = new();
    public List<HiddenPerson> HiddenPeople { get; set; } = new();
    public List<NoteClear> NoteClears { get; set; } = new();
    public List<TuneAuditRow> TuneAudit { get; set; } = new();
    public List<TextMergeRow> TextMerges { get; set; } = new();
    public List<TuneFixRow> TuneFixes { get; set; } = new();
    public List<TextVersionRow> TextVersions { get; set; } = new();
    public List<TextAddition> TextAdditions { get; set; } = new();
    public List<NumberChange> NumberChanges { get; set; } = new();
    public List<(string From, string To, int Count)> CreditRenames { get; set; } = new();
    public string AuditFile => AuditPath;
    public List<CorrectionRow> Corrections { get; set; } = new();
    public string? Message { get; set; }
    public string? Error { get; set; }

    private string Data(string file) => Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "import-data", file));
    private string CrossrefPath => Data("hymn_crossref_lcms_index_2022.csv");
    private string CorrectionsPath => Data("tlh_index_corrections.csv");
    private string AuditPath => Data("hymnal_number_audit.csv");
    private string AuthorFixPath => Data("text_field_fixes.csv");
    private string LyricFixPath => Data("lyric_fixes.csv");
    private string PeopleFixPath => Data("people_fixes.csv");
    private string MergePath => Data("people_merges.csv");
    private string HiddenPath => Data("people_hidden.csv");
    private string NoteClearPath => Data("text_note_clears.csv");
    private string TuneAuditPath => Data("tune_audit.csv");
    private string TextMergePath => Data("text_merges.csv");
    private string TuneFixPath => Data("tune_fixes.csv");
    private string TextVersionPath => Data("text_translations.csv");
    private string TextAdditionPath => Data("text_additions.csv");
    private string NumberChangePath => Data("hymnal_number_changes.csv");

    public void OnGet() => Load();

    public IActionResult OnPostFixes()
    {
        Run(() => Message = $"Removed or replaced {_db.RunNumberFixes()} wrong hymnal numbers.");
        return Page();
    }

    public IActionResult OnPostFields()
    {
        Run(() => Message = $"Corrected {_db.RunFieldFixes()} fields.");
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

    public IActionResult OnPostAudit()
    {
        Run(() => Message = $"Removed {_db.RunAuditRemovals(AuditPath)} hymnal numbers that belong to other hymns. Now run step 3 to fill in the right numbers.");
        return Page();
    }

    public IActionResult OnPostAuthors()
    {
        Run(() =>
        {
            var n = _db.RunFileFieldFixes(AuthorFixPath);
            var cleared = _db.ClearEmptyCredits();
            Message = $"Corrected {n} author, date and year fields." + (cleared > 0 ? $" Also cleared {cleared} hymns whose author or translator was an empty string." : "");
        });
        return Page();
    }

    public IActionResult OnPostLyricFixes()
    {
        Run(() => Message = $"Corrected the words of {_db.RunLyricFixes(LyricFixPath)} stanzas.");
        return Page();
    }

    public IActionResult OnPostPeople()
    {
        Run(() => Message = $"Added or corrected {_db.RunPeopleFixes(PeopleFixPath)} people.");
        return Page();
    }

    public IActionResult OnPostMerges()
    {
        Run(() => Message = $"Merged {_db.RunPeopleMerges(MergePath)} duplicate people into their usual spelling. Now resync the author roles below.");
        return Page();
    }

    public IActionResult OnPostHide()
    {
        Run(() => Message = $"Hid {_db.RunHidePeople(HiddenPath)} entries from the people list. Nothing was deleted.");
        return Page();
    }

    public IActionResult OnPostNoteClears()
    {
        Run(() => Message = $"Cleared {_db.RunNoteClears(NoteClearPath)} written notes that told the story of a wrong credit.");
        return Page();
    }

    public IActionResult OnPostCredits()
    {
        Run(() => Message = $"Respelled {_db.RunCreditRenames()} joint credits.");
        return Page();
    }

    public IActionResult OnPostTunes()
    {
        Run(() => Message = $"Changed {_db.RunTuneAudit(TuneAuditPath)} hymn–tune links.");
        return Page();
    }

    public IActionResult OnPostTextMerges()
    {
        Run(() => Message = $"Merged {_db.RunTextMerges(TextMergePath)} duplicate hymns into the kept record; their old addresses now redirect.");
        return Page();
    }

    public IActionResult OnPostTuneFixes()
    {
        Run(() => Message = $"Applied {_db.RunTuneFixes(TuneFixPath)} tune fixes. Renamed and merged tunes keep their old addresses.");
        return Page();
    }

    public IActionResult OnPostTextVersions()
    {
        Run(() => Message = $"Linked {_db.RunTextVersions(TextVersionPath, TextMergePath)} pairs of translations.");
        return Page();
    }

    public IActionResult OnPostRoles()
    {
        Run(() =>
        {
            var (removed, added) = _db.RunRoleResync();
            Message = $"Removed {removed} author roles on hymns the person didn't write and added {added} missing ones.";
        });
        return Page();
    }

    public IActionResult OnPostTextAdditions()
    {
        Run(() => Message = $"Added {_db.RunTextAdditions(TextAdditionPath)} hymns. Run Set status on the words & copyright page to give them a status.");
        return Page();
    }

    public IActionResult OnPostNumberChanges()
    {
        Run(() => Message = $"Added, moved or removed {_db.RunNumberChanges(NumberChangePath)} hymnal numbers.");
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
        try { FieldFixes = _db.PreviewFieldFixes(); } catch (Exception ex) { Error ??= ex.Message; }
        try { Crossref = _db.PreviewCrossref(CrossrefPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { Corrections = _db.PreviewCorrections(CorrectionsPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { Audit = _db.PreviewAudit(AuditPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { AuthorFixes = _db.PreviewFileFieldFixes(AuthorFixPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { LyricFixes = _db.PreviewLyricFixes(LyricFixPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { PeopleFixes = _db.PreviewPeopleFixes(PeopleFixPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { Merges = _db.PreviewPeopleMerges(MergePath); } catch (Exception ex) { Error ??= ex.Message; }
        try { HiddenPeople = _db.PreviewHiddenPeople(HiddenPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { NoteClears = _db.PreviewNoteClears(NoteClearPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { TextMerges = _db.PreviewTextMerges(TextMergePath); } catch (Exception ex) { Error ??= ex.Message; }
        try { TextVersions = _db.PreviewTextVersions(TextVersionPath, TextMergePath); } catch (Exception ex) { Error ??= ex.Message; }
        try { TuneAudit = _db.PreviewTuneAudit(TuneAuditPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { TuneFixes = _db.PreviewTuneFixes(TuneFixPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { TextAdditions = _db.PreviewTextAdditions(TextAdditionPath); } catch (Exception ex) { Error ??= ex.Message; }
        try { NumberChanges = _db.PreviewNumberChanges(NumberChangePath); } catch (Exception ex) { Error ??= ex.Message; }
        try { CreditRenames = _db.PreviewCreditRenames(); } catch (Exception ex) { Error ??= ex.Message; }
        try { Roles = _db.PreviewRoleResync(); } catch (Exception ex) { Error ??= ex.Message; }
    }
}
