using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
namespace LutheranMusicLibrary.Web.Pages.Correct;

// "Suggest a correction": emails the suggestion to the support inbox through Resend.
// Nothing is stored on the site and nothing is applied automatically; every suggestion is read by a person.
// Needs two Railway variables: RESEND_API_KEY and CORRECTIONS_TO. Optional: CORRECTIONS_FROM.
public class IndexModel : PageModel
{
    private readonly ILogger<IndexModel> _log;
    public IndexModel(ILogger<IndexModel> log) => _log = log;

    private static readonly ConcurrentDictionary<string, List<DateTime>> Recent = new();
    private static readonly List<DateTime> AllRecent = new();
    private static readonly object Gate = new();
    private const int PerVisitorPerHour = 3;
    private const int AllPerHour = 30;

    private static string ApiKey => Environment.GetEnvironmentVariable("RESEND_API_KEY") ?? "";
    private static string To => Environment.GetEnvironmentVariable("CORRECTIONS_TO") ?? "";
    private static string From => Environment.GetEnvironmentVariable("CORRECTIONS_FROM")
        ?? "Hymn Desk Corrections <corrections@updates.hymndesk.com>";

    public bool Available => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(To);
    public bool Sent { get; set; }
    public string? Error { get; set; }

    [BindProperty(SupportsGet = true, Name = "page")] public string? FromPath { get; set; }
    [BindProperty] public string? Wrong { get; set; }
    [BindProperty] public string? Right { get; set; }
    [BindProperty] public string? Source { get; set; }
    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string? Website { get; set; }   // honeypot: real visitors never see or fill it

    public void OnGet(int sent = 0)
    {
        Sent = sent == 1;
        FromPath = CleanPath(FromPath);
    }

    public async Task<IActionResult> OnPostAsync()
    {
        FromPath = CleanPath(FromPath);

        // A bot filled in the hidden field: act as if it worked and do nothing.
        if (!string.IsNullOrWhiteSpace(Website)) return Redirect("/correct?sent=1");

        if (!Available) { Error = "Suggestions are not available right now. Please try again later."; return Page(); }

        Wrong = (Wrong ?? "").Trim(); Right = (Right ?? "").Trim();
        Source = (Source ?? "").Trim(); Email = (Email ?? "").Trim();
        if (Wrong.Length < 3 || Right.Length < 3) { Error = "Please tell us what is wrong and what it should say."; return Page(); }
        if (Wrong.Length > 2000 || Right.Length > 2000 || Source.Length > 500 || Email.Length > 200)
        { Error = "One of the boxes is too long. Please shorten it."; return Page(); }

        string? replyTo = null;
        if (Email.Length > 0)
        {
            try { replyTo = new MailAddress(Email).Address; }
            catch { Error = "That email address does not look right. You can also leave it blank."; return Page(); }
        }

        if (!Allow(Visitor())) { Error = "Too many suggestions just now. Please try again in an hour."; return Page(); }

        // A bare path, not a full address: Microsoft rewrites full links in incoming mail into long safelinks URLs.
        var where = FromPath.Length > 0 ? FromPath + "   (on hymndesk.com)" : "(not given)";
        var text = new StringBuilder();
        text.AppendLine("Page: " + where);
        text.AppendLine();
        text.AppendLine("WHAT IS WRONG:");
        text.AppendLine(Wrong);
        text.AppendLine();
        text.AppendLine("WHAT IT SHOULD SAY:");
        text.AppendLine(Right);
        text.AppendLine();
        text.AppendLine("SOURCE: " + (Source.Length > 0 ? Source : "(none given)"));
        text.AppendLine("REPLY TO: " + (replyTo ?? "(no email given)"));

        var subject = ("Correction: " + (FromPath.Length > 0 ? FromPath : "general")).Replace("\r", " ").Replace("\n", " ");
        if (subject.Length > 150) subject = subject.Substring(0, 150);

        if (!await SendAsync(subject, text.ToString(), replyTo))
        { Error = "Sorry, that could not be sent. Please try again later."; return Page(); }

        return Redirect("/correct?sent=1");
    }

    private async Task<bool> SendAsync(string subject, string text, string? replyTo)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("HymnDesk/1.0");
            var payload = new Dictionary<string, object?>
            {
                ["from"] = From, ["to"] = new[] { To }, ["subject"] = subject, ["text"] = text,
            };
            if (replyTo != null) payload["reply_to"] = replyTo;
            var resp = await http.PostAsJsonAsync("https://api.resend.com/emails", payload);
            if (resp.IsSuccessStatusCode) return true;
            _log.LogWarning("Resend refused a correction email: {Status} {Body}", (int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
            return false;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not send a correction email");
            return false;
        }
    }

    private string Visitor()
    {
        var xff = Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(xff)) return xff.Split(',')[0].Trim();
        return HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    private static bool Allow(string who)
    {
        var now = DateTime.UtcNow;
        var cutoff = now.AddHours(-1);
        lock (Gate)
        {
            if (Recent.Count > 5000) Recent.Clear();
            AllRecent.RemoveAll(t => t < cutoff);
            if (AllRecent.Count >= AllPerHour) return false;
            var list = Recent.GetOrAdd(who, _ => new List<DateTime>());
            list.RemoveAll(t => t < cutoff);
            if (list.Count >= PerVisitorPerHour) return false;
            list.Add(now);
            AllRecent.Add(now);
            return true;
        }
    }

    /// <summary>Keeps only a plain site path such as /hymns/o-little-town-of-bethlehem; anything else becomes empty.</summary>
    private static string CleanPath(string? p)
    {
        p = (p ?? "").Trim();
        if (p.Length == 0 || p.Length > 200 || !p.StartsWith("/") || p.StartsWith("//")) return "";
        foreach (var c in p) if (c < 32 || c == '\\' || c == '<' || c == '>' || c == '"') return "";
        return p;
    }
}
