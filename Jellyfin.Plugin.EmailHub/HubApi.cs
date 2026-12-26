using Jellyfin.Plugin.EmailHub.Services;

namespace Jellyfin.Plugin.EmailHub;

/// <summary>
/// For other plugins on this server. They hand over only their message; the mail server and the look are Email Hub's.
/// Plugins can't reference each other's DLLs, so they find this class by name with reflection. Keep the names and
/// signatures as they are, and use only .NET's own types in them. Scripts use POST /EmailHub/Send instead.
/// </summary>
public static class HubApi
{
    internal static Mailer? Mailer { get; set; }

    internal static LogStore? Log { get; set; }

    /// <summary>Whether Email Hub is running and its mail server is filled in.</summary>
    public static bool IsReady => Mailer is not null && Plugin.Instance is { } p && Mailer.IsConfigured(p.Configuration);

    /// <summary>The colour for buttons and links in a message.</summary>
    public static string AccentColor => Ready().Accent(Plugin.Instance!.Configuration);

    /// <summary>Sends a message in Email Hub's look. Throws with a readable reason if it can't be sent.</summary>
    public static Task SendAsync(string to, string subject, string html, string serverName, CancellationToken ct) =>
        SendLoggedAsync(Ready(), Log, "From another plugin", to, subject, html, serverName, ct);

    /// <summary>Sends an email that isn't about a request, and notes on the Logs tab how it went.</summary>
    internal static async Task SendLoggedAsync(Mailer mailer, LogStore? log, string source, string to, string subject, string html, string serverName, CancellationToken ct)
    {
        try
        {
            await mailer.SendAsync(Plugin.Instance!.Configuration, to, subject, html, serverName, ct).ConfigureAwait(false);
            log?.Add(new LogLine { Kind = "sent", What = subject, Detail = source });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.Add(new LogLine { Kind = "failed", What = subject, Detail = $"{source}. {ex.Message} {ex.InnerException?.Message}".Trim() });
            throw;
        }
    }

    /// <summary>The message as a web page in Email Hub's look, for a preview.</summary>
    public static Task<string> PreviewAsync(string html, string serverName, CancellationToken ct) =>
        Ready().PreviewAsync(Plugin.Instance!.Configuration, null, html, serverName, ct);

    private static Mailer Ready() => Mailer ?? throw new InvalidOperationException("Email Hub isn't running.");
}
