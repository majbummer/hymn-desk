using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages;
public class SitemapModel : PageModel
{
    private readonly DatabaseService _db;
    public SitemapModel(DatabaseService db) => _db = db;

    public IActionResult OnGet()
    {
        var baseUrl = Seo.BaseUrl;
        var urls = _db.GetSitemapUrls();
        urls.Add("/devotions");
        urls.AddRange(_db.GetDevotionSitemapUrls());
        urls.Add("/sources");
        urls.AddRange(SourceCatalog.All.Select(e => $"/sources/{e.Key}"));

        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
        foreach (var path in urls)
        {
            var loc = System.Security.SecurityElement.Escape(baseUrl + path);
            sb.Append($"  <url><loc>{loc}</loc></url>\n");
        }
        sb.Append("</urlset>\n");

        return Content(sb.ToString(), "application/xml");
    }
}
