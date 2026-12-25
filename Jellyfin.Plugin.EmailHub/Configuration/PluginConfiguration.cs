using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.EmailHub.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    public const string DefaultSubject = "{title} is ready to watch on {serverName}";

    public const string DefaultBody =
        "<h1 style=\"margin:0 0 8px;font-size:26px;line-height:1.25;color:#111\">Your request is ready</h1>\n" +
        "<p style=\"margin:0 0 22px;color:#555\">Hi {username}, the {type} you asked for is now available on <strong>{serverName}</strong>.</p>\n" +
        "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:0 0 26px;background:#f4f7f5;border-radius:12px\"><tr>\n" +
        "{posterCell}" +
        "<td style=\"padding:18px 22px;font-size:15px;color:#333;vertical-align:top\">\n" +
        "<div style=\"font-size:20px;font-weight:700;margin:0 0 4px\">{title}</div>\n" +
        "<div style=\"color:#777;font-size:14px\">{details}</div>\n" +
        "</td></tr></table>\n" +
        "<p style=\"margin:0 0 26px\"><a href=\"{watchUrl}\" style=\"display:inline-block;background:{accentColor};color:#ffffff;text-decoration:none;font-weight:700;padding:14px 34px;border-radius:999px\">Watch now</a></p>\n" +
        "<p style=\"margin:0;color:#777;font-size:14px\">Button not working? Copy this address into your browser:<br><a href=\"{watchUrl}\" style=\"color:{accentColor};word-break:break-all\">{watchUrl}</a></p>";

    /// <summary>Key other plugins send with to use this plugin's mail (header X-EmailHub-Key). Made on first start; they read it from this file.</summary>
    public string SendKey { get; set; } = string.Empty;

    /// <summary>Turns the checks and emails on or off.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Minutes between checks of Seerr.</summary>
    public int CheckMinutes { get; set; } = 5;

    /// <summary>The most emails sent in one check, so a big import never floods inboxes.</summary>
    public int MaxPerCheck { get; set; } = 25;

    public bool NotifyMovies { get; set; } = true;

    public bool NotifyShows { get; set; } = true;

    /// <summary>Send an email for each batch of requested seasons, not only when everything requested is there.</summary>
    public bool NotifyPartialShows { get; set; }

    public string SeerrUrl { get; set; } = string.Empty;

    public string SeerrApiKey { get; set; } = string.Empty;

    /// <summary>The address people open Jellyfin on, used for the Watch now link.</summary>
    public string PublicUrl { get; set; } = string.Empty;

    /// <summary>Use the address saved by the Password Reset plugin, when it's installed.</summary>
    public bool UsePasswordResetEmail { get; set; } = true;

    /// <summary>Use the address from the Account Requests plugin's sign-up, when it's installed.</summary>
    public bool UseAccountRequestsEmail { get; set; } = true;

    /// <summary>Jellyfin users who never get these emails.</summary>
    public List<Guid> ExcludedUsers { get; set; } = new();

    // ---- SMTP ----

    public string SmtpHost { get; set; } = string.Empty;

    public int SmtpPort { get; set; } = 587;

    public bool SmtpUseTls { get; set; } = true;

    public string SmtpUsername { get; set; } = string.Empty;

    public string SmtpPassword { get; set; } = string.Empty;

    public string SmtpFromAddress { get; set; } = string.Empty;

    public string SmtpFromName { get; set; } = "Jellyfin";

    public string Subject { get; set; } = DefaultSubject;

    private string _body = DefaultBody;

    public string Body
    {
        get => _body;
        set => _body = string.IsNullOrWhiteSpace(value) ? DefaultBody : value;
    }

    // ---- Email look ----

    public bool EmailStyled { get; set; } = true;

    /// <summary>Use the colours and logo set in the Account Requests plugin, when it's installed.</summary>
    public bool EmailUseAccountRequestsLook { get; set; } = true;

    public string EmailAccentColor { get; set; } = "#00a4dc";

    public string EmailHeaderColor { get; set; } = string.Empty;

    public string EmailLogoUrl { get; set; } = string.Empty;
}
