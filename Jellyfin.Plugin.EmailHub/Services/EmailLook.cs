using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Jellyfin.Plugin.EmailHub.Configuration;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>A picture that travels inside the email.</summary>
public sealed record EmailImage(byte[] Bytes, string Type)
{
    public const int MaxBytes = 1_000_000;

    public string DataUrl => $"data:{Type};base64,{Convert.ToBase64String(Bytes)}";

    /// <summary>Reads a data: address. Null unless it holds a PNG, JPEG or GIF of at most 1 MB.</summary>
    public static EmailImage? FromDataUrl(string? url)
    {
        var comma = url?.IndexOf(";base64,", StringComparison.Ordinal) ?? -1;
        if (comma < 0 || url!.Length > (MaxBytes * 4 / 3) + 100)
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(url[(comma + 8)..]);
            return bytes.Length <= MaxBytes && Sniff(bytes) is { } type ? new EmailImage(bytes, type) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? Sniff(ReadOnlySpan<byte> b) =>
        b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8) ? "image/gif"
        : null;
}

/// <summary>
/// The colours and logo the emails use, and the layout around each message: a header with the logo, a card and a footer.
/// It's the same layout the Account Requests plugin uses, so emails from both look alike.
/// </summary>
public sealed record EmailLook(string Accent, string Header, string LogoUrl, EmailImage? Logo, EmailImage? Banner)
{
    public const string DefaultAccent = "#00a4dc";

    private const string AccountRequestsAccent = "#096b48";
    /// <summary>
    /// The look to use: Account Requests' own colours and logo when that's on and the plugin has settings, otherwise this
    /// plugin's. Only the look is read from Account Requests.
    /// </summary>
    public static EmailLook Load(PluginConfiguration c, string configurationsPath)
    {
        try
        {
            if (c.EmailUseAccountRequestsLook && Settings(configurationsPath, "AccountRequests") is { } root)
            {
                return From(root, "AccountRequests", configurationsPath);
            }
        }
        catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException)
        {
            // Fall back to this plugin's own look: an email that looks different beats one that isn't sent.
        }

        return Own(c, Saved(configurationsPath, "logo"), Saved(configurationsPath, "banner"));
    }

    /// <summary>This plugin's own look, with the given pictures.</summary>
    public static EmailLook Own(PluginConfiguration c, EmailImage? logo, EmailImage? banner)
    {
        var accent = Colour(c.EmailAccentColor, DefaultAccent);
        return new EmailLook(accent, Colour(c.EmailHeaderColor, accent), (c.EmailLogoUrl ?? string.Empty).Trim(), logo, banner);
    }

    /// <summary>The look another plugin's emails have now, to copy into this plugin. Null if it has no settings.</summary>
    public static EmailLook? Of(string plugin, string configurationsPath)
    {
        var root = Settings(configurationsPath, plugin);
        if (root is null)
        {
            return null;
        }

        // Password Reset can follow Account Requests' look, and does by default.
        if (plugin == "PasswordReset"
            && !string.Equals(root.Element("EmailUseAccountRequestsLook")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase)
            && Settings(configurationsPath, "AccountRequests") is { } other)
        {
            return From(other, "AccountRequests", configurationsPath);
        }

        return From(root, plugin, configurationsPath);
    }

    /// <summary>The logo or banner uploaded in this plugin.</summary>
    public static EmailImage? Saved(string configurationsPath, string kind)
    {
        try
        {
            return Uploaded(Path.Combine(configurationsPath, "EmailHub"), kind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Keeps an uploaded logo or banner, or removes it when <paramref name="image"/> is null.</summary>
    public static void Save(string configurationsPath, string kind, EmailImage? image)
    {
        var dir = Path.Combine(configurationsPath, "EmailHub");
        Directory.CreateDirectory(dir);
        if (image is null)
        {
            File.Delete(Path.Combine(dir, kind + ".bin"));
            File.Delete(Path.Combine(dir, kind + ".type"));
            return;
        }

        File.WriteAllBytes(Path.Combine(dir, kind + ".bin"), image.Bytes);
        File.WriteAllText(Path.Combine(dir, kind + ".type"), image.Type);
    }

    /// <summary>Wraps a message in the layout. <paramref name="logoSrc"/> is a cid: address, or empty for the server's name. A banner takes the place of the whole header.</summary>
    public string Wrap(string body, string serverName, string logoSrc, string bannerSrc)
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
            + (bannerSrc.Length > 0
                ? $"<tr><td style=\"padding:0\"><img src=\"{WebUtility.HtmlEncode(bannerSrc)}\" alt=\"{name}\" width=\"560\" style=\"display:block;width:100%;height:auto;border:0\"></td></tr>"
                : $"<tr><td align=\"center\" bgcolor=\"{Header}\" style=\"background:{Header};border-top:6px solid {Accent};padding:28px 24px\">{header}</td></tr>")
            + $"<tr><td style=\"padding:34px 34px 30px\">{body}</td></tr>"
            + $"<tr><td align=\"center\" style=\"padding:16px 34px 26px;border-top:1px solid #edf0ee;font-size:12px;line-height:1.5;color:#8a8f8c\">{footer}</td></tr>"
            + "</table></td></tr></table></body></html>";
    }

    private static XElement? Settings(string configurationsPath, string plugin)
    {
        var path = Path.Combine(configurationsPath, $"Jellyfin.Plugin.{plugin}.xml");
        return File.Exists(path) ? XDocument.Load(path).Root : null;
    }

    private static EmailLook From(XElement root, string plugin, string configurationsPath)
    {
        var accent = Colour(root.Element("EmailAccentColor")?.Value, plugin == "AccountRequests" ? AccountRequestsAccent : DefaultAccent);
        return new EmailLook(
            accent,
            Colour(root.Element("EmailHeaderColor")?.Value, accent),
            root.Element("EmailLogoUrl")?.Value.Trim() ?? string.Empty,
            Uploaded(Path.Combine(configurationsPath, plugin), "logo"),
            null);
    }

    private static string Colour(string? value, string fallback)
    {
        var v = (value ?? string.Empty).Trim();
        return Regex.IsMatch(v, "^#[0-9a-fA-F]{3,8}$") ? v : fallback;
    }

    private static EmailImage? Uploaded(string dir, string kind)
    {
        var path = Path.Combine(dir, kind + ".bin");
        var typePath = Path.Combine(dir, kind + ".type");
        if (!File.Exists(path) || !File.Exists(typePath) || new FileInfo(path).Length is 0 or > EmailImage.MaxBytes)
        {
            return null;
        }

        var type = File.ReadAllText(typePath).Trim();
        return type is "image/png" or "image/jpeg" or "image/gif" ? new EmailImage(File.ReadAllBytes(path), type) : null;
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
