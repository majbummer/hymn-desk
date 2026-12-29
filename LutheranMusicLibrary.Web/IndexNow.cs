using System.Net.Http.Json;

// IndexNow: tells Bing (and other IndexNow engines) which pages are new or changed.
// The key is not a secret. The same text is published at https://hymndesk.com/<key>.txt to prove we own the site.
public static class IndexNow
{
    public const string Key = "4a95015dc798906be9cfb2a640aba61c";
    // The shared endpoint first; Bing's own endpoint is the fallback if the shared one refuses.
    public static readonly string[] Endpoints = { "https://api.indexnow.org/indexnow", "https://www.bing.com/indexnow" };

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
            var done = false;
            foreach (var endpoint in Endpoints)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
                    req.Headers.UserAgent.ParseAdd("HymnDesk/1.0 (+https://hymndesk.com)");
                    using var resp = await http.SendAsync(req);
                    var detail = (await resp.Content.ReadAsStringAsync()).Trim();
                    if (detail.Length > 160) detail = detail[..160];
                    lines.Add($"URLs {i + 1}-{i + batch.Count} via {new Uri(endpoint).Host}: {(int)resp.StatusCode} {resp.ReasonPhrase}{(detail.Length > 0 ? " - " + detail : "")}");
                    if ((int)resp.StatusCode is 200 or 202) { done = true; break; }
                }
                catch (Exception ex)
                {
                    lines.Add($"URLs {i + 1}-{i + batch.Count} via {new Uri(endpoint).Host}: failed ({ex.Message})");
                }
            }
            if (!done) break; // no point sending the remaining batches if every endpoint refused
        }
        return lines;
    }
}
