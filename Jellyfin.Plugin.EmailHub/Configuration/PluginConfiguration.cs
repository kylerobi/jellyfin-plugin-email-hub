using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.EmailHub.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    public const string DefaultSubject = "Ready to watch on {serverName}: {title}";

    private const string FirstSubject = "{title} is ready to watch on {serverName}";

    public const string DefaultBody =
        "<h1 style=\"margin:0 0 8px;font-size:26px;line-height:1.25;color:#111\">{heading}</h1>\n" +
        "<p style=\"margin:0 0 22px;color:#555\">Hi {username}, {intro} now available on <strong>{serverName}</strong>.</p>\n" +
        "{items}\n" +
        "<p style=\"margin:26px 0\"><a href=\"{buttonUrl}\" style=\"display:inline-block;background:{accentColor};color:#ffffff;text-decoration:none;font-weight:700;padding:14px 34px;border-radius:999px\">{buttonText}</a></p>\n" +
        "<p style=\"margin:0;color:#777;font-size:14px\">Button not working? Copy this address into your browser:<br><a href=\"{buttonUrl}\" style=\"color:{accentColor};word-break:break-all\">{buttonUrl}</a></p>";

    public const string DefaultIssueSubject = "{heading}: {title}";

    public const string DefaultIssueBody =
        "<h1 style=\"margin:0 0 8px;font-size:26px;line-height:1.25;color:#111\">{heading}</h1>\n" +
        "<p style=\"margin:0 0 22px;color:#555\">Hi {username}, {intro} on <strong>{serverName}</strong>. {statusText}</p>\n" +
        "{issue}\n" +
        "{replies}\n" +
        "<p style=\"margin:26px 0\"><a href=\"{buttonUrl}\" style=\"display:inline-block;background:{accentColor};color:#ffffff;text-decoration:none;font-weight:700;padding:14px 34px;border-radius:999px\">{buttonText}</a></p>\n" +
        "<p style=\"margin:0;color:#777;font-size:14px\">Button not working? Copy this address into your browser:<br><a href=\"{buttonUrl}\" style=\"color:{accentColor};word-break:break-all\">{buttonUrl}</a></p>";

    public const string DefaultDeclinedSubject = "{heading}: {title}";

    public const string DefaultDeclinedNote = "If you have questions about it, ask the person who runs this server.";

    public const string DefaultDeclinedBody =
        "<h1 style=\"margin:0 0 8px;font-size:26px;line-height:1.25;color:#111\">{heading}</h1>\n" +
        "<p style=\"margin:0 0 22px;color:#555\">Hi {username}, {intro} on <strong>{serverName}</strong>.</p>\n" +
        "{items}\n" +
        "{note}\n" +
        "{button}";

    // The default in the first betas. Settings saved with it get the new default; edited messages are left alone.
    private const string FirstBody =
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

    /// <summary>
    /// Who the send address answers: "plugins" (nobody, only other Jellyfin plugins can send), "server" (this machine or container),
    /// "lan" (private addresses, connecting directly) or "any". The default was "server" up to 1.0.0, and stays so where it was saved.
    /// </summary>
    public string SendFrom { get; set; } = "plugins";

    /// <summary>The send address the administrator chose, such as http://172.17.0.1:8096/my-mail. Its path replaces /EmailHub/Send. Empty for the default.</summary>
    public string SendAddress { get; set; } = string.Empty;

    /// <summary>Email people when their request is ready.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Minutes between checks of Seerr.</summary>
    public int CheckMinutes { get; set; } = 5;

    /// <summary>The most emails sent in one check, so a big import never floods inboxes.</summary>
    public int MaxPerCheck { get; set; } = 25;

    public bool NotifyMovies { get; set; } = true;

    public bool NotifyShows { get; set; } = true;

    /// <summary>Send an email as each requested season is complete, not only when every requested season is. Never for single episodes.</summary>
    public bool NotifyPartialShows { get; set; }

    /// <summary>Send an email for new episodes of a requested season that is still airing.</summary>
    public bool NotifyEpisodes { get; set; }

    /// <summary>Email the person who reported an issue in Seerr when someone else replies to it.</summary>
    public bool NotifyIssueReplies { get; set; }

    /// <summary>Email the person who reported an issue when someone else marks it as resolved.</summary>
    public bool NotifyIssueResolved { get; set; }

    /// <summary>Email the person who reported an issue when someone else opens it again.</summary>
    public bool NotifyIssueReopened { get; set; }

    /// <summary>Email people when an administrator declines their request. Not for the ones the Seerr Request Rules plugin declines.</summary>
    public bool NotifyDeclined { get; set; }

    /// <summary>Minutes to wait after a request is ready, so titles that arrive close together go in one email. 0 sends at the next check.</summary>
    public int CombineMinutes { get; set; } = 30;

    /// <summary>What the email's button opens: "recent" (the plugin's recently added page) or "title".</summary>
    public string ButtonOpens { get; set; } = "recent";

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

    private string _subject = DefaultSubject;

    public string Subject
    {
        get => _subject;
        set => _subject = string.IsNullOrWhiteSpace(value) || value.Trim() == FirstSubject ? DefaultSubject : value;
    }

    private string _body = DefaultBody;

    public string Body
    {
        get => _body;
        set => _body = string.IsNullOrWhiteSpace(value) || value.ReplaceLineEndings("\n").Trim() == FirstBody ? DefaultBody : value;
    }

    private string _issueSubject = DefaultIssueSubject;

    public string IssueSubject
    {
        get => _issueSubject;
        set => _issueSubject = string.IsNullOrWhiteSpace(value) ? DefaultIssueSubject : value;
    }

    private string _issueBody = DefaultIssueBody;

    public string IssueBody
    {
        get => _issueBody;
        set => _issueBody = string.IsNullOrWhiteSpace(value) ? DefaultIssueBody : value;
    }

    private string _declinedSubject = DefaultDeclinedSubject;

    public string DeclinedSubject
    {
        get => _declinedSubject;
        set => _declinedSubject = string.IsNullOrWhiteSpace(value) ? DefaultDeclinedSubject : value;
    }

    /// <summary>What people are told about a declined request, as plain text. Seerr doesn't keep a reason. May be empty.</summary>
    public string DeclinedNote { get; set; } = DefaultDeclinedNote;

    private string _declinedBody = DefaultDeclinedBody;

    public string DeclinedBody
    {
        get => _declinedBody;
        set => _declinedBody = string.IsNullOrWhiteSpace(value) ? DefaultDeclinedBody : value;
    }

    // ---- Email look ----

    public bool EmailStyled { get; set; } = true;

    /// <summary>Use the colours and logo set in the Account Requests plugin, when it's installed.</summary>
    public bool EmailUseAccountRequestsLook { get; set; } = true;

    public string EmailAccentColor { get; set; } = "#00a4dc";

    public string EmailHeaderColor { get; set; } = string.Empty;

    public string EmailLogoUrl { get; set; } = string.Empty;
}
