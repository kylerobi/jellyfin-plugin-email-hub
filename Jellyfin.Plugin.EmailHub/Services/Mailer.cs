using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using Jellyfin.Plugin.EmailHub.Configuration;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>Sends email over SMTP.</summary>
public class Mailer
{
    private const string LogoId = "serverlogo";
    private const string BannerId = "serverbanner";

    private readonly ILogger<Mailer> _logger;
    private readonly IHttpClientFactory _httpFactory;
    private readonly string _configurationsPath;

    public Mailer(ILogger<Mailer> logger, IHttpClientFactory httpFactory, IApplicationPaths paths)
    {
        _logger = logger;
        _httpFactory = httpFactory;
        _configurationsPath = paths.PluginConfigurationsPath;
        HubApi.Mailer = this;
    }

    /// <summary>The colour of buttons and links, for the {accentColor} placeholder.</summary>
    public string Accent(PluginConfiguration c) => EmailLook.Load(c, _configurationsPath).Accent;

    public static bool IsConfigured(PluginConfiguration c) =>
        !string.IsNullOrWhiteSpace(c.SmtpHost) && !string.IsNullOrWhiteSpace(c.SmtpFromAddress);

    /// <summary>Fills {placeholders} in a template. Values are HTML-encoded unless the template is plain text.</summary>
    public static string Fill(string template, IReadOnlyDictionary<string, string> values, bool html)
    {
        var result = template ?? string.Empty;
        foreach (var (key, value) in values)
        {
            result = result.Replace("{" + key + "}", html ? WebUtility.HtmlEncode(value) : value, StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    public async Task SendAsync(PluginConfiguration c, string to, string subject, string htmlBody, string serverName, CancellationToken ct)
    {
        if (!IsConfigured(c))
        {
            throw new InvalidOperationException("Email isn't set up. Fill in the SMTP server and From address.");
        }

        if (c.SmtpPort == 465)
        {
            // System.Net.Mail only does STARTTLS, not TLS-on-connect.
            throw new InvalidOperationException("Port 465 isn't supported. Use port 587 with \"Use TLS\" on (most providers offer it).");
        }

        using var message = new MailMessage
        {
            From = new MailAddress(c.SmtpFromAddress.Trim(), string.IsNullOrWhiteSpace(c.SmtpFromName) ? null : c.SmtpFromName.Trim()),
            Subject = subject.ReplaceLineEndings(" "),
            IsBodyHtml = true
        };
        message.To.Add(new MailAddress(to));

        var (html, images) = await RenderAsync(c, null, htmlBody, serverName, ct).ConfigureAwait(false);
        var view = AlternateView.CreateAlternateViewFromString(html, null, MediaTypeNames.Text.Html);
        foreach (var (id, image) in images)
        {
            view.LinkedResources.Add(new LinkedResource(new MemoryStream(image.Bytes), new ContentType(image.Type)) { ContentId = id, TransferEncoding = TransferEncoding.Base64 });
        }

        message.AlternateViews.Add(view);

        using var client = new SmtpClient(c.SmtpHost.Trim(), c.SmtpPort <= 0 ? 587 : c.SmtpPort)
        {
            EnableSsl = c.SmtpUseTls,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = 30000
        };
        if (!string.IsNullOrEmpty(c.SmtpUsername))
        {
            client.Credentials = new NetworkCredential(c.SmtpUsername, c.SmtpPassword);
        }

        await client.SendMailAsync(message, ct).ConfigureAwait(false);
        _logger.LogInformation("Sent \"{Subject}\" email", message.Subject);
    }

    /// <summary>The email as a web page, with its pictures built in, for previews. <paramref name="look"/> is the saved look unless given.</summary>
    public async Task<string> PreviewAsync(PluginConfiguration c, EmailLook? look, string htmlBody, string serverName, CancellationToken ct)
    {
        var (html, images) = await RenderAsync(c, look, htmlBody, serverName, ct).ConfigureAwait(false);
        return images.Aggregate(html, (h, i) => h.Replace("cid:" + i.Id, i.Image.DataUrl, StringComparison.Ordinal));
    }

    private async Task<(string Html, List<(string Id, EmailImage Image)> Images)> RenderAsync(PluginConfiguration c, EmailLook? look, string htmlBody, string serverName, CancellationToken ct)
    {
        if (htmlBody.Contains("<html", StringComparison.OrdinalIgnoreCase))
        {
            // The administrator wrote a complete email of their own.
            return (htmlBody, []);
        }

        if (!c.EmailStyled)
        {
            return ("<!DOCTYPE html><html><body style=\"font-family:sans-serif;line-height:1.5\">" + htmlBody + "</body></html>", []);
        }

        look ??= EmailLook.Load(c, _configurationsPath);
        if (look.Banner is { } banner)
        {
            return (look.Wrap(htmlBody, serverName, string.Empty, "cid:" + BannerId), [(BannerId, banner)]);
        }

        var logo = look.Logo ?? await FetchLogoAsync(look.LogoUrl, ct).ConfigureAwait(false);
        return (look.Wrap(htmlBody, serverName, logo is null ? string.Empty : "cid:" + LogoId, string.Empty), logo is null ? [] : [(LogoId, logo)]);
    }

    /// <summary>Fetches the logo so it can travel inside the email. Null if there's none, or it isn't a PNG, JPEG or GIF.</summary>
    private async Task<EmailImage?> FetchLogoAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        try
        {
            using var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(8);
            client.MaxResponseContentBufferSize = EmailImage.MaxBytes;
            using var resp = await client.GetAsync(uri, ct).ConfigureAwait(false);
            var type = resp.Content.Headers.ContentType?.MediaType;
            if (!resp.IsSuccessStatusCode || type is not ("image/png" or "image/jpeg" or "image/gif"))
            {
                return null;
            }

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return bytes.Length > 0 ? new EmailImage(bytes, type) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            _logger.LogInformation("Couldn't load the email logo: {Message}", ex.Message);
            return null;
        }
    }
}
