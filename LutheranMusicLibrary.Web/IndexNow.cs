using System.Net.Http.Json;

// IndexNow: tells Bing (and other IndexNow engines) which pages are new or changed.
// The key is not a secret. The same text is published at https://hymndesk.com/<key>.txt to prove we own the site.
public static class IndexNow
{
    public const string Key = "4a95015dc798906be9cfb2a640aba61c";
    public const string Endpoint = "https://api.indexnow.org/indexnow";

    public static string KeyLocation => Seo.BaseUrl + "/" + Key + ".txt";

    /// <summary>Sends the URLs in batches of up to 10,000. Returns one line per batch.</summary>
    public static async Task<List<string>> SubmitAsync(IEnumerable<string> urls)
    {
        var all = urls.ToList();
        var lines = new List<string>();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        for (int i = 0; i < all.Count; i += 10000)
        {
            var batch = all.Skip(i).Take(10000).ToList();
            var body = new { host = new Uri(Seo.BaseUrl).Host, key = Key, keyLocation = KeyLocation, urlList = batch };
            try
            {
                var resp = await http.PostAsJsonAsync(Endpoint, body);
                lines.Add($"URLs {i + 1}-{i + batch.Count}: {(int)resp.StatusCode} {resp.ReasonPhrase}");
            }
            catch (Exception ex)
            {
                lines.Add($"URLs {i + 1}-{i + batch.Count}: failed ({ex.Message})");
            }
        }
        return lines;
    }
}
