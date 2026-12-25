using System.Text.Json;
using Jellyfin.Plugin.EmailHub.Configuration;
using Jellyfin.Plugin.EmailHub.Services;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.EmailHub.Api;

/// <summary>Everything here is for administrators; the plugin has no public pages.</summary>
[ApiController]
[Route("EmailHub")]
[Authorize(Policy = "RequiresElevation")]
public class EmailHubController : ControllerBase
{
    private readonly Notifier _notifier;
    private readonly SeerrClient _seerr;
    private readonly Mailer _mailer;
    private readonly StateStore _state;
    private readonly EmailLookup _lookup;
    private readonly IUserManager _users;

    public EmailHubController(Notifier notifier, SeerrClient seerr, Mailer mailer, StateStore state, EmailLookup lookup, IUserManager users)
    {
        _notifier = notifier;
        _seerr = seerr;
        _mailer = mailer;
        _state = state;
        _lookup = lookup;
        _users = users;
    }

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    public class TestEmailBody
    {
        public string? To { get; set; }
    }

    public class PreviewBody
    {
        public string? Subject { get; set; }

        public string? Body { get; set; }
    }

    public class SendBody
    {
        public string? To { get; set; }

        public Guid? UserId { get; set; }

        public string? Subject { get; set; }

        public string? Html { get; set; }
    }

    /// <summary>
    /// Lets another plugin or script send an email in this server's look. Needs the key in the X-EmailHub-Key header.
    /// Takes an address, or a user id to use the address this plugin finds for that person.
    /// </summary>
    [HttpPost("Send")]
    [AllowAnonymous]
    public async Task<IActionResult> Send([FromBody] SendBody body, CancellationToken ct)
    {
        var key = Config.SendKey;
        var given = Request.Headers["X-EmailHub-Key"].ToString();
        if (string.IsNullOrEmpty(key) || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(key), System.Text.Encoding.UTF8.GetBytes(given)))
        {
            return Unauthorized(new { error = "Missing or wrong X-EmailHub-Key." });
        }

        if (string.IsNullOrWhiteSpace(body.Subject) || string.IsNullOrWhiteSpace(body.Html))
        {
            return BadRequest(new { error = "Subject and Html are required." });
        }

        var to = body.To?.Trim();
        if (string.IsNullOrEmpty(to) && body.UserId is { } id)
        {
            to = _lookup.Find(Config, id, null)?.Email;
        }

        if (!EmailLookup.LooksLikeEmail(to))
        {
            return BadRequest(new { error = "No valid address: give To, or a UserId that has an address on file." });
        }

        try
        {
            await _mailer.SendAsync(Config, to!, body.Subject, body.Html, _notifier.ServerName, ct).ConfigureAwait(false);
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
            sent = _state.Count("sent"),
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

    [HttpGet("Users")]
    public IActionResult Users()
    {
        var c = Config;
        return Ok(_users.GetUsers().OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(u => new
        {
            id = u.Id,
            name = u.Username,
            excluded = c.ExcludedUsers.Contains(u.Id),
            source = _lookup.Find(c, u.Id, null)?.Source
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

        var first = _state.BaselineUtc is null;
        var r = await _notifier.CheckAsync(ct).ConfigureAwait(false);
        if (r.Error is not null)
        {
            return BadRequest(new { error = r.Error });
        }

        return Ok(new
        {
            message = first
                ? "First check done. Requests that are already available were noted and won't be emailed about; later ones will."
                : $"Checked. {r.Sent} email{(r.Sent == 1 ? " was" : "s were")} sent."
        });
    }

    /// <summary>Forgets what was handled. The next check notes what is available then and emails only about later requests.</summary>
    [HttpPost("Reset")]
    public IActionResult Reset()
    {
        _state.Reset();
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
            var (subject, html) = _notifier.Render(Config, Sample, SampleInfo, "Sample", new List<int>());
            await _mailer.SendAsync(Config, body.To.Trim(), "Test: " + subject, html, _notifier.ServerName, ct).ConfigureAwait(false);
            return Ok(new { message = "Sent. Check that inbox (and its spam folder)." });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return BadRequest(new { error = ex.InnerException is null ? ex.Message : ex.Message + " " + ex.InnerException.Message });
        }
    }

    [HttpPost("Email/Preview")]
    public async Task<IActionResult> Preview([FromBody] PreviewBody body, CancellationToken ct)
    {
        var c = new PluginConfiguration
        {
            Subject = string.IsNullOrWhiteSpace(body.Subject) ? PluginConfiguration.DefaultSubject : body.Subject,
            Body = body.Body ?? string.Empty,
            PublicUrl = Config.PublicUrl,
            EmailStyled = Config.EmailStyled,
            EmailUseAccountRequestsLook = Config.EmailUseAccountRequestsLook,
            EmailAccentColor = Config.EmailAccentColor,
            EmailHeaderColor = Config.EmailHeaderColor,
            EmailLogoUrl = Config.EmailLogoUrl
        };
        var (subject, html) = _notifier.Render(c, Sample, SampleInfo, "Sample", new List<int>());
        return Ok(new { subject, html = await _mailer.PreviewAsync(c, html, _notifier.ServerName, ct).ConfigureAwait(false) });
    }

    [HttpGet("Email/Default")]
    public IActionResult Default() => Ok(new { subject = PluginConfiguration.DefaultSubject, body = PluginConfiguration.DefaultBody });
}
