using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.EmailHub.Configuration;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>
/// Finds a person's email address without asking them for one. In order: the address saved by the Password Reset plugin
/// (the one they confirmed), the one they gave the Account Requests plugin when they signed up, then the one on their Seerr
/// account. Both plugins' files are only read, never changed.
/// </summary>
public class EmailLookup
{
    private readonly string _configs;
    private readonly SeerrAddresses _seerr;
    private readonly ILogger<EmailLookup> _logger;

    public EmailLookup(IApplicationPaths paths, SeerrAddresses seerr, ILogger<EmailLookup> logger)
    {
        _configs = paths.PluginConfigurationsPath;
        _seerr = seerr;
        _logger = logger;
    }

    public static bool LooksLikeEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 254 || value.Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        var at = value.LastIndexOf('@');
        if (at < 1 || value.IndexOf('.', at) < at + 2 || value.EndsWith('.'))
        {
            return false;
        }

        return MailAddress.TryCreate(value.Trim(), out var parsed) && parsed.Address == value.Trim();
    }

    /// <summary>The same for a person who isn't tied to a request. Asks Seerr for its addresses first if they aren't known yet or are old.</summary>
    public async Task<(string Email, string Source)?> FindAsync(PluginConfiguration c, Guid userId, CancellationToken ct)
    {
        if (Find(c, userId, null) is { Source: not "Seerr" } found)
        {
            return found;
        }

        await _seerr.RefreshAsync(c, ct).ConfigureAwait(false);
        return Find(c, userId, null);
    }

    /// <summary>
    /// The address to use and where it came from, or null when there is none. <paramref name="seerrEmail"/> is the one that came
    /// with a request, if there is one.
    /// </summary>
    public (string Email, string Source)? Find(PluginConfiguration c, Guid? userId, string? seerrEmail)
    {
        if (userId is { } id)
        {
            if (c.UsePasswordResetEmail && Read("PasswordReset", "users.json", r => Guid.TryParse(r["UserId"]?.ToString(), out var g) && g == id, "Email") is { } pr)
            {
                return (pr, "Password Reset");
            }

            if (c.UseAccountRequestsEmail && Read("AccountRequests", "requests.json", r => r["Status"]?.ToString() == "Approved" && Guid.TryParse(r["JellyfinUserId"]?.ToString(), out var g) && g == id, "Email") is { } ar)
            {
                return (ar, "Account Requests");
            }
        }

        var fromSeerr = LooksLikeEmail(seerrEmail) ? seerrEmail!.Trim() : userId is { } u ? _seerr.Find(u) : null;
        return fromSeerr is null ? null : (fromSeerr, "Seerr");
    }

    private string? Read(string folder, string file, Func<JsonNode, bool> match, string field)
    {
        var path = Path.Combine(_configs, folder, file);
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonArray list)
            {
                return null;
            }

            foreach (var r in list)
            {
                if (r is not null && match(r) && r[field]?.ToString() is { } e && LooksLikeEmail(e))
                {
                    return e.Trim();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not read {Folder}/{File}: {Message}", folder, file, ex.Message);
        }

        return null;
    }
}
