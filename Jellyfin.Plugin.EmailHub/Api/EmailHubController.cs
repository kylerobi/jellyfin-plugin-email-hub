using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Jellyfin.Plugin.EmailHub.Configuration;
using Jellyfin.Plugin.EmailHub.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.EmailHub.Api;

/// <summary>For administrators, except Send (needs the key) and the recently added page (shows nothing without a Jellyfin sign-in).</summary>
[ApiController]
[Route("EmailHub")]
[Authorize(Policy = "RequiresElevation")]
public class EmailHubController : ControllerBase
{
    private readonly Notifier _notifier;
    private readonly IssueNotifier _issues;
    private readonly DeclineNotifier _declines;
    private readonly SeerrClient _seerr;
    private readonly Mailer _mailer;
    private readonly StateStore _state;
    private readonly LogStore _log;
    private readonly EmailLookup _lookup;
    private readonly SeerrAddresses _seerrAddresses;
    private readonly IUserManager _users;
    private readonly string _configurationsPath;

    public EmailHubController(Notifier notifier, IssueNotifier issues, DeclineNotifier declines, SeerrClient seerr, Mailer mailer, StateStore state, LogStore log, EmailLookup lookup, SeerrAddresses seerrAddresses, IUserManager users, IApplicationPaths paths)
    {
        _notifier = notifier;
        _issues = issues;
        _declines = declines;
        _seerr = seerr;
        _mailer = mailer;
        _state = state;
        _log = log;
        _lookup = lookup;
        _seerrAddresses = seerrAddresses;
        _users = users;
        _configurationsPath = paths.PluginConfigurationsPath;
    }

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    public class TestEmailBody
    {
        public string? To { get; set; }

        /// <summary>Which email, see <see cref="SampleEmail"/>.</summary>
        public string? Show { get; set; }
    }

    public class PreviewBody
    {
        /// <summary>Which email, see <see cref="SampleEmail"/>.</summary>
        public string? Show { get; set; }

        public string? DeclinedSubject { get; set; }

        public string? DeclinedNote { get; set; }

        public string? DeclinedBody { get; set; }

        public string? IssueSubject { get; set; }

        public string? IssueBody { get; set; }

        public string? ButtonOpens { get; set; }

        public string? Subject { get; set; }

        public string? Body { get; set; }

        public string? PublicUrl { get; set; }

        public bool EmailStyled { get; set; }

        public bool EmailUseAccountRequestsLook { get; set; }

        public string? EmailAccentColor { get; set; }

        public string? EmailHeaderColor { get; set; }

        public string? EmailLogoUrl { get; set; }

        /// <summary>Pictures on the page as data: addresses. Null means the saved one, empty means none.</summary>
        public string? Logo { get; set; }

        public string? Banner { get; set; }
    }

    public class ImageBody
    {
        /// <summary>A data: address, or empty to remove the picture.</summary>
        public string? Data { get; set; }
    }

    public class SendBody
    {
        public string? To { get; set; }

        public Guid? UserId { get; set; }

        public string? Subject { get; set; }

        public string? Html { get; set; }
    }

    private const int MaxSendBytes = 2_000_000;

    /// <summary>Checks where the call comes from and its key before the message is read, so nothing is done for anyone else.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    private sealed class SendKeyAttribute : Attribute, IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext context)
        {
            if (!SendAccess.Allowed(Config.SendFrom, context.HttpContext) || !SendAddressHook.RightAddress(Config.SendAddress, context.HttpContext))
            {
                // As if there were nothing here.
                context.Result = new NotFoundResult();
                return;
            }

            var key = Config.SendKey;
            var given = context.HttpContext.Request.Headers["X-EmailHub-Key"].ToString();
            if (string.IsNullOrEmpty(key) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(given)))
            {
                context.Result = new UnauthorizedObjectResult(new { error = "Missing or wrong X-EmailHub-Key." });
            }
        }
    }

    /// <summary>
    /// Lets another plugin or script send an email in this server's look. Needs the key in the X-EmailHub-Key header.
    /// Takes an address, or a user id to use the address this plugin finds for that person.
    /// </summary>
    [HttpPost("Send")]
    [AllowAnonymous]
    [SendKey]
    [RequestSizeLimit(MaxSendBytes)]
    public async Task<IActionResult> Send([FromBody] SendBody body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Subject) || string.IsNullOrWhiteSpace(body.Html))
        {
            return BadRequest(new { error = "Subject and Html are required." });
        }

        var to = body.To?.Trim();
        if (string.IsNullOrEmpty(to) && body.UserId is { } id)
        {
            to = (await _lookup.FindAsync(Config, id, ct).ConfigureAwait(false))?.Email;
        }

        if (!EmailLookup.LooksLikeEmail(to))
        {
            return BadRequest(new { error = "No valid address: give To, or a UserId that has an address on file." });
        }

        try
        {
            await HubApi.SendLoggedAsync(_mailer, _log, "Sent with the key", to!, body.Subject, body.Html, _notifier.ServerName, ct).ConfigureAwait(false);
            return Ok(new { ok = true });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return BadRequest(new { error = ex.InnerException is null ? ex.Message : ex.Message + " " + ex.InnerException.Message });
        }
    }

    [HttpPost("Key/New")]
    public IActionResult NewKey()
    {
        var c = Config;
        c.SendKey = Plugin.NewKey();
        Plugin.Instance!.SaveConfiguration();
        return Ok(new { key = c.SendKey, message = "New key made. Plugins that read it from this plugin's settings pick it up by themselves." });
    }

    private static readonly SeerrRequest Sample = new(0, 2, true, false, 603, MediaStatus.Available, null, new List<int>(), null, "Sample", null);

    private static readonly MediaInfo SampleInfo = new("The Matrix", "1999", null, new Dictionary<int, int>());

    // Only for the preview on the settings page: a plain picture where the poster goes.
    private static readonly MediaInfo PreviewInfo = SampleInfo with
    {
        PosterUrl = "data:image/svg+xml;base64," + Convert.ToBase64String("<svg xmlns='http://www.w3.org/2000/svg' width='78' height='117'><rect width='78' height='117' fill='#cfd8d3'/><path d='M30 44l22 14.500-22 14.500z' fill='#fff'/></svg>"u8)
    };

    private static List<ReadyItem> SampleItems(bool several, bool preview)
    {
        var poster = preview ? PreviewInfo.PosterUrl : null;
        var items = new List<ReadyItem> { new(Sample, SampleInfo with { PosterUrl = poster }, new List<int>(), []) };
        if (several)
        {
            items.Add(new(Sample with { IsMovie = false, TmdbId = 1396 }, new MediaInfo("Breaking Bad", "2008", poster, new Dictionary<int, int>()), new List<int> { 1 }, []));
            items.Add(new(Sample with { TmdbId = 438631 }, new MediaInfo("Dune", "2021", poster, new Dictionary<int, int>()), new List<int>(), []));
        }

        return items;
    }

    private const string LookSample =
        "<h1 style=\"margin:0 0 8px;font-size:26px;line-height:1.25;color:#111\">This is how your emails look</h1>\n" +
        "<p style=\"margin:0 0 22px;color:#555\">Every email sent through Email Hub on <strong>{serverName}</strong> gets this design, also the ones from other plugins.</p>\n" +
        "<p style=\"margin:0\"><span style=\"display:inline-block;background:{accentColor};color:#ffffff;font-weight:700;padding:14px 34px;border-radius:999px\">A button</span></p>";

    private const string SampleSite = "https://seerr.example.com";

    /// <summary>An example of an email: "look" (no email in particular), "" (one title ready), "several", "declined", "reply", "resolved" or "reopened".</summary>
    private (string Subject, string Body) SampleEmail(PluginConfiguration c, string? show, bool preview) => show switch
    {
        "look" => ("Example email", Mailer.Fill(LookSample, new Dictionary<string, string> { ["serverName"] = _notifier.ServerName, ["accentColor"] = _mailer.Accent(c) }, true)),
        "declined" => _declines.Render(c, SampleItems(false, preview), "alex", SampleSite),
        "reply" or IssueNotifier.Resolved or IssueNotifier.Reopened => SampleIssue(c, show, preview),
        _ => _notifier.Render(c, SampleItems(show == "several", preview), "alex")
    };

    private (string Subject, string Body) SampleIssue(PluginConfiguration c, string show, bool preview)
    {
        var change = show == "reply" ? null : show;
        var media = Sample with { IsMovie = false, TmdbId = 1396, UserName = "alex" };
        var replies = new List<SeerrComment> { new(2, 2, "Sam", "Thanks for letting me know. I've replaced the subtitles, so they should line up now.\nTell me if they're still off.") };
        var issue = new SeerrIssue(1, 3, change == IssueNotifier.Resolved, 1, 2, 1, media, [new(1, 1, "alex", "The subtitles are about two seconds late."), .. replies]);
        var info = new MediaInfo("Breaking Bad", "2008", preview ? PreviewInfo.PosterUrl : null, new Dictionary<int, int>());
        return _issues.Render(c, issue, change is null ? replies : [], change, info, SampleSite);
    }

    /// <summary>The recently added page the emails link to. The list itself is read by the browser with the person's own sign-in.</summary>
    [HttpGet("New")]
    [AllowAnonymous]
    public IActionResult RecentlyAdded()
    {
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.EmailHub.Web.new.html")!;
        using var reader = new StreamReader(stream);
        var html = reader.ReadToEnd()
            .Replace("{accentColor}", _mailer.Accent(Config), StringComparison.Ordinal)
            .Replace("{serverName}", System.Net.WebUtility.HtmlEncode(_notifier.ServerName), StringComparison.Ordinal);
        Response.Headers.CacheControl = "no-cache";
        return Content(html, "text/html; charset=utf-8");
    }

    [HttpGet("Status")]
    public IActionResult Status()
    {
        var c = Config;
        return Ok(new
        {
            seerr = SeerrClient.HasCredentials(c),
            email = Mailer.IsConfigured(c),
            lastCheck = _notifier.LastCheckUtc,
            lastError = _notifier.LastError,
            baseline = _state.BaselineUtc,
            sendPort = _notifier.HttpPort,
            sendPath = Request.PathBase + SendAddressHook.DefaultPath,
            sent = _state.EmailedCount(),
            noEmail = _state.Count("no-email"),
            recent = _state.Recent(50).Select(e => new
            {
                id = e.RequestId,
                status = e.Status,
                utc = e.Utc,
                title = e.Title,
                user = e.User,
                source = e.Source,
                error = e.Error
            })
        });
    }

    [HttpGet("Log")]
    public IActionResult Log() => Ok(_log.All().Select(l => new
    {
        utc = l.Utc,
        kind = l.Kind,
        what = l.What ?? (l.RequestId is { } id ? $"Request {id}" : string.Empty),
        user = l.User,
        detail = l.Detail
    }));

    [HttpDelete("Log")]
    public IActionResult ClearLog()
    {
        _log.Clear();
        return Ok(new { message = "Log cleared." });
    }

    [HttpGet("Users")]
    public async Task<IActionResult> Users(CancellationToken ct)
    {
        var c = Config;
        await _seerrAddresses.RefreshAsync(c, ct).ConfigureAwait(false);
        return Ok(_users.GetUsers().OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(u => new
        {
            id = u.Id,
            name = u.Username,
            excluded = c.ExcludedUsers.Contains(u.Id),
            source = _lookup.Find(c, u.Id, null)?.Source,
            seerrRead = _seerrAddresses.IsCurrent
        }));
    }

    [HttpPost("Seerr/Test")]
    public async Task<IActionResult> TestSeerr(CancellationToken ct)
    {
        try
        {
            var version = await _seerr.TestAsync(Config, ct).ConfigureAwait(false);
            var count = (await _seerr.GetRequestsAsync(Config, ct).ConfigureAwait(false)).Count;
            return Ok(new { message = $"Connected to Seerr {version}. It has {count} request{(count == 1 ? string.Empty : "s")}." });
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException or JsonException)
        {
            return BadRequest(new { error = ex is HttpRequestException or TaskCanceledException ? "Couldn't reach Seerr: " + ex.Message : ex.Message });
        }
    }

    [HttpPost("Check")]
    public async Task<IActionResult> Check(CancellationToken ct)
    {
        var c = Config;
        if (!SeerrClient.HasCredentials(c) || !Mailer.IsConfigured(c))
        {
            return BadRequest(new { error = "Fill in the Seerr address and key and the email settings first." });
        }

        var first = c.Enabled && _state.BaselineUtc is null;
        var r = await _notifier.CheckAsync(ct).ConfigureAwait(false);
        if (r.Error is not null)
        {
            return BadRequest(new { error = r.Error });
        }

        return Ok(new
        {
            message = first
                ? "First check done. Requests that are already available were noted and won't be emailed about; later ones will." + (r.Sent > 0 ? $" {r.Sent} about issues or declined requests {(r.Sent == 1 ? "was" : "were")} sent." : string.Empty)
                : $"Checked. {r.Sent} email{(r.Sent == 1 ? " was" : "s were")} sent." + (r.Waiting > 0 ? $" {r.Waiting} title{(r.Waiting == 1 ? " is" : "s are")} waiting to be combined." : string.Empty)
        });
    }

    /// <summary>Forgets what was handled. The next check notes what is available then and emails only about later requests.</summary>
    [HttpPost("Reset")]
    public IActionResult Reset()
    {
        _state.Reset();
        _log.Add(new LogLine { Kind = "info", What = "Started over", Detail = "The next check notes what's available then." });
        return Ok(new { message = "Done. The next check starts fresh from what is available then." });
    }

    [HttpPost("Email/Test")]
    public async Task<IActionResult> TestEmail([FromBody] TestEmailBody body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.To))
        {
            return BadRequest(new { error = "Enter an address to send the test to." });
        }

        try
        {
            var (subject, html) = SampleEmail(Config, body.Show, false);
            await HubApi.SendLoggedAsync(_mailer, _log, "Test from the settings page", body.To.Trim(), "Test: " + subject, html, _notifier.ServerName, ct).ConfigureAwait(false);
            return Ok(new { message = "Sent. Check that inbox (and its spam folder)." });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return BadRequest(new { error = ex.InnerException is null ? ex.Message : ex.Message + " " + ex.InnerException.Message });
        }
    }

    /// <summary>One of the emails with sample details, using the settings on the page (saved or not).</summary>
    [HttpPost("Email/Preview")]
    public async Task<IActionResult> Preview([FromBody] PreviewBody body, CancellationToken ct)
    {
        var c = new PluginConfiguration
        {
            Subject = string.IsNullOrWhiteSpace(body.Subject) ? PluginConfiguration.DefaultSubject : body.Subject,
            Body = body.Body ?? string.Empty,
            IssueSubject = body.IssueSubject ?? string.Empty,
            IssueBody = body.IssueBody ?? string.Empty,
            DeclinedSubject = body.DeclinedSubject ?? string.Empty,
            DeclinedNote = body.DeclinedNote ?? string.Empty,
            DeclinedBody = body.DeclinedBody ?? string.Empty,
            PublicUrl = body.PublicUrl ?? string.Empty,
            ButtonOpens = body.ButtonOpens ?? string.Empty,
            SeerrUrl = Config.SeerrUrl,
            EmailStyled = body.EmailStyled,
            EmailUseAccountRequestsLook = body.EmailUseAccountRequestsLook,
            EmailAccentColor = body.EmailAccentColor ?? string.Empty,
            EmailHeaderColor = body.EmailHeaderColor ?? string.Empty,
            EmailLogoUrl = body.EmailLogoUrl ?? string.Empty
        };
        var (subject, html) = SampleEmail(c, body.Show, true);
        EmailImage? Picture(string kind, string? data) => data is null ? EmailLook.Saved(_configurationsPath, kind) : EmailImage.FromDataUrl(data);
        var look = c.EmailUseAccountRequestsLook ? null : EmailLook.Own(c, Picture("logo", body.Logo), Picture("banner", body.Banner));
        return Ok(new { subject, html = await _mailer.PreviewAsync(c, look, html, _notifier.ServerName, ct).ConfigureAwait(false) });
    }

    /// <summary>The logo and banner uploaded for the emails, as data: addresses.</summary>
    [HttpGet("Email/Images")]
    public IActionResult Images() => Ok(new
    {
        logo = EmailLook.Saved(_configurationsPath, "logo")?.DataUrl ?? string.Empty,
        banner = EmailLook.Saved(_configurationsPath, "banner")?.DataUrl ?? string.Empty
    });

    [HttpPost("Email/Images/{kind}")]
    public IActionResult SaveImage([FromRoute] string kind, [FromBody] ImageBody body)
    {
        if (kind is not ("logo" or "banner"))
        {
            return NotFound(new { error = "Unknown picture." });
        }

        EmailImage? image = null;
        if (!string.IsNullOrEmpty(body.Data) && (image = EmailImage.FromDataUrl(body.Data)) is null)
        {
            return BadRequest(new { error = $"The {kind} must be a PNG, JPEG or GIF of at most 1 MB." });
        }

        try
        {
            EmailLook.Save(_configurationsPath, kind, image);
            return Ok(new { ok = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BadRequest(new { error = $"Couldn't save the {kind}: " + ex.Message });
        }
    }

    [HttpGet("Email/Default")]
    public IActionResult Default() => Ok(new { subject = PluginConfiguration.DefaultSubject, body = PluginConfiguration.DefaultBody, issueSubject = PluginConfiguration.DefaultIssueSubject, issueBody = PluginConfiguration.DefaultIssueBody, declinedSubject = PluginConfiguration.DefaultDeclinedSubject, declinedNote = PluginConfiguration.DefaultDeclinedNote, declinedBody = PluginConfiguration.DefaultDeclinedBody });

    /// <summary>The mail server, Seerr and look settings saved in Account Requests or Password Reset, to copy into this plugin.</summary>
    [HttpGet("Import/{plugin}")]
    public IActionResult Import([FromRoute] string plugin)
    {
        var name = plugin switch { "AccountRequests" => "Account Requests", "PasswordReset" => "Password Reset", _ => null };
        if (name is null)
        {
            return NotFound(new { error = "Unknown plugin." });
        }

        var path = Path.Combine(_configurationsPath, $"Jellyfin.Plugin.{plugin}.xml");
        if (!System.IO.File.Exists(path))
        {
            return NotFound(new { error = $"The {name} plugin's settings weren't found." });
        }

        try
        {
            var root = XDocument.Load(path).Root!;
            string Get(string n) => root.Element(n)?.Value ?? string.Empty;
            var result = new Dictionary<string, object> { ["SeerrUrl"] = Get("SeerrUrl"), ["SeerrApiKey"] = Get("SeerrApiKey"), ["PublicUrl"] = Get("PublicUrl") };
            if (Get("SmtpHost").Length > 0)
            {
                foreach (var key in new[] { "SmtpHost", "SmtpUsername", "SmtpPassword", "SmtpFromAddress", "SmtpFromName" })
                {
                    result[key] = Get(key);
                }

                result["SmtpPort"] = int.TryParse(Get("SmtpPort"), out var port) ? port : 587;
                result["SmtpUseTls"] = !string.Equals(Get("SmtpUseTls"), "false", StringComparison.OrdinalIgnoreCase);
            }

            if (EmailLook.Of(plugin, _configurationsPath) is { } look)
            {
                result["EmailAccentColor"] = look.Accent;
                result["EmailHeaderColor"] = look.Header == look.Accent ? string.Empty : look.Header;
                result["EmailLogoUrl"] = look.Logo is null ? look.LogoUrl : string.Empty;
                result["logo"] = look.Logo?.DataUrl ?? string.Empty;
            }

            return Ok(result);
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            return BadRequest(new { error = $"Couldn't read the {name} settings: " + ex.Message });
        }
    }
}
