using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Admin;

// Serves a source's local PDF (lyric_sources.local_file) so the editor can show the page beside the words.
// Like every /admin page, this only answers on your own PC.
public class LyricsSourceFileModel : PageModel
{
    private readonly DatabaseService _db;
    public LyricsSourceFileModel(DatabaseService db) => _db = db;

    public IActionResult OnGet(int id)
    {
        var src = _db.GetLyricSource(id);
        if (src == null || string.IsNullOrWhiteSpace(src.LocalFile)) return NotFound();
        var path = Path.GetFullPath(src.LocalFile);
        if (!path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(path)) return NotFound();
        return new PhysicalFileResult(path, "application/pdf") { EnableRangeProcessing = true };
    }
}
