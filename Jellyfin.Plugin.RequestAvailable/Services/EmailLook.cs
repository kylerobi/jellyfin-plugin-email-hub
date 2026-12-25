using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Jellyfin.Plugin.RequestAvailable.Configuration;

namespace Jellyfin.Plugin.RequestAvailable.Services;

/// <summary>
/// The colours and logo the emails use, and the layout around each message: a header with the logo, a card and a footer.
/// It's the same layout the Account Requests plugin uses, so emails from both look alike.
/// </summary>
public sealed record EmailLook(string Accent, string Header, string LogoUrl, (byte[] Bytes, string Type)? Logo)
{
    public const string DefaultAccent = "#00a4dc";

    private const string AccountRequestsAccent = "#096b48";
    private const int MaxLogoBytes = 1_000_000;
    private const string LogoFile = "logo.bin";
    private const string LogoTypeFile = "logo.type";

    /// <summary>
    /// The look to use: Account Requests' own colours and logo when that's on and the plugin has settings, otherwise this
    /// plugin's. Only the look is read from Account Requests.
    /// </summary>
    public static EmailLook Load(PluginConfiguration c, string configurationsPath)
    {
        try
        {
            if (c.EmailUseAccountRequestsLook && AccountRequestsSettings(configurationsPath) is { } root)
            {
                return FromAccountRequests(root, configurationsPath);
            }
        }
        catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException)
        {
            // Fall back to this plugin's own look: an email that looks different beats one that isn't sent.
        }

        var own = Colour(c.EmailAccentColor, DefaultAccent);
        var url = (c.EmailLogoUrl ?? string.Empty).Trim();
        return new EmailLook(own, Colour(c.EmailHeaderColor, own), url, url.Length > 0 ? null : CopiedLogo(configurationsPath));
    }

    /// <summary>
    /// Copies the look set in Account Requests into this plugin's own settings (not saved here), so it can be changed
    /// separately and stays if that plugin is removed. False if Account Requests has no settings.
    /// </summary>
    public static bool CopyFromAccountRequests(PluginConfiguration c, string configurationsPath)
    {
        if (AccountRequestsSettings(configurationsPath) is not { } root)
        {
            return false;
        }

        var look = FromAccountRequests(root, configurationsPath);
        if (look.Logo is { } logo)
        {
            var dir = OwnFolder(configurationsPath);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, LogoFile), logo.Bytes);
            File.WriteAllText(Path.Combine(dir, LogoTypeFile), logo.Type);
        }
        else
        {
            RemoveCopiedLogo(configurationsPath);
        }

        c.EmailUseAccountRequestsLook = false;
        c.EmailStyled = !string.Equals(root.Element("EmailStyled")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        c.EmailAccentColor = look.Accent;
        c.EmailHeaderColor = look.Header == look.Accent ? string.Empty : look.Header;
        c.EmailLogoUrl = look.Logo is null ? look.LogoUrl : string.Empty;
        return true;
    }

    /// <summary>The logo copied from Account Requests, if there is one.</summary>
    public static (byte[] Bytes, string Type)? CopiedLogo(string configurationsPath)
    {
        try
        {
            return UploadedLogo(OwnFolder(configurationsPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void RemoveCopiedLogo(string configurationsPath)
    {
        var dir = OwnFolder(configurationsPath);
        if (Directory.Exists(dir))
        {
            File.Delete(Path.Combine(dir, LogoFile));
            File.Delete(Path.Combine(dir, LogoTypeFile));
        }
    }

    /// <summary>Wraps a message in the layout. <paramref name="logoSrc"/> is a cid: address, or empty for the server's name.</summary>
    public string Wrap(string body, string serverName, string logoSrc)
    {
        var name = WebUtility.HtmlEncode(serverName);
        var header = logoSrc.Length > 0
            ? $"<img src=\"{WebUtility.HtmlEncode(logoSrc)}\" alt=\"{name}\" height=\"88\" style=\"display:block;margin:0 auto;height:88px;max-width:80%;border:0\">"
            : $"<span style=\"font-size:24px;font-weight:700;color:{(IsLight(Header) ? "#111111" : "#ffffff")};letter-spacing:.01em\">{name}</span>";
        var footer = serverName.Trim().Equals("Jellyfin", StringComparison.OrdinalIgnoreCase)
            ? "Sent by this server. Not affiliated with the official Jellyfin team."
            : $"Sent by {name}";
        return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"color-scheme\" content=\"light\"></head>"
            + "<body style=\"margin:0;padding:0;background:#eef1ef\">"
            + "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#eef1ef\"><tr><td align=\"center\" style=\"padding:28px 12px\">"
            + "<table role=\"presentation\" width=\"560\" cellpadding=\"0\" cellspacing=\"0\" style=\"width:100%;max-width:560px;background:#ffffff;border-radius:18px;overflow:hidden;font-family:-apple-system,'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:16px;line-height:1.6;color:#222\">"
            + $"<tr><td align=\"center\" bgcolor=\"{Header}\" style=\"background:{Header};border-top:6px solid {Accent};padding:28px 24px\">{header}</td></tr>"
            + $"<tr><td style=\"padding:34px 34px 30px\">{body}</td></tr>"
            + $"<tr><td align=\"center\" style=\"padding:16px 34px 26px;border-top:1px solid #edf0ee;font-size:12px;line-height:1.5;color:#8a8f8c\">{footer}</td></tr>"
            + "</table></td></tr></table></body></html>";
    }

    private static string OwnFolder(string configurationsPath) => Path.Combine(configurationsPath, "RequestAvailable");

    private static XElement? AccountRequestsSettings(string configurationsPath)
    {
        var path = Path.Combine(configurationsPath, "Jellyfin.Plugin.AccountRequests.xml");
        return File.Exists(path) ? XDocument.Load(path).Root : null;
    }

    private static EmailLook FromAccountRequests(XElement root, string configurationsPath)
    {
        var accent = Colour(root.Element("EmailAccentColor")?.Value, AccountRequestsAccent);
        return new EmailLook(
            accent,
            Colour(root.Element("EmailHeaderColor")?.Value, accent),
            root.Element("EmailLogoUrl")?.Value.Trim() ?? string.Empty,
            UploadedLogo(Path.Combine(configurationsPath, "AccountRequests")));
    }

    private static string Colour(string? value, string fallback)
    {
        var v = (value ?? string.Empty).Trim();
        return Regex.IsMatch(v, "^#[0-9a-fA-F]{3,8}$") ? v : fallback;
    }

    private static (byte[] Bytes, string Type)? UploadedLogo(string dir)
    {
        var path = Path.Combine(dir, LogoFile);
        var typePath = Path.Combine(dir, LogoTypeFile);
        if (!File.Exists(path) || !File.Exists(typePath) || new FileInfo(path).Length is 0 or > MaxLogoBytes)
        {
            return null;
        }

        var type = File.ReadAllText(typePath).Trim();
        return type is "image/png" or "image/jpeg" or "image/gif" ? (File.ReadAllBytes(path), type) : null;
    }

    private static bool IsLight(string hex)
    {
        var h = hex.TrimStart('#');
        if (h.Length is 3 or 4)
        {
            h = string.Concat(h.Select(ch => new string(ch, 2)));
        }

        if (h.Length < 6)
        {
            return false;
        }

        double Part(int i) => Convert.ToInt32(h.Substring(i, 2), 16);
        return (0.299 * Part(0)) + (0.587 * Part(2)) + (0.114 * Part(4)) > 186;
    }
}
