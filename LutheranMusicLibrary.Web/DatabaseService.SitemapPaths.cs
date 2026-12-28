// Every public path in the sitemap, in one place so the sitemap page and the IndexNow button agree.
public partial class DatabaseService
{
    public List<string> GetAllSitemapPaths()
    {
        var urls = GetSitemapUrls();
        urls.Add("/devotions");
        urls.AddRange(GetDevotionSitemapUrls());
        urls.Add("/sources");
        urls.AddRange(SourceCatalog.All.Select(e => $"/sources/{e.Key}"));
        return urls;
    }
}
