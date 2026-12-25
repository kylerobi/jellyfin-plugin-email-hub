using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.RequestAvailable.Configuration;
using MediaBrowser.Controller.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RequestAvailable.Services;

public record CheckResult(int Sent, int Waiting, int NoEmail, string? Error);

/// <summary>Checks Seerr on a timer and emails each requester once their request is available.</summary>
public class Notifier : BackgroundService
{
    private const int MaxAttempts = 3;

    private readonly SeerrClient _seerr;
    private readonly Mailer _mailer;
    private readonly EmailLookup _lookup;
    private readonly StateStore _state;
    private readonly IServerConfigurationManager _server;
    private readonly ILogger<Notifier> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Notifier(SeerrClient seerr, Mailer mailer, EmailLookup lookup, StateStore state, IServerConfigurationManager server, ILogger<Notifier> logger)
    {
        _seerr = seerr;
        _mailer = mailer;
        _lookup = lookup;
        _state = state;
        _server = server;
        _logger = logger;
    }

    public string? LastError { get; private set; }

    public DateTime? LastCheckUtc { get; private set; }

    public string ServerName => string.IsNullOrWhiteSpace(_server.Configuration.ServerName) ? "Jellyfin" : _server.Configuration.ServerName;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let Jellyfin finish starting first.
        await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken).ConfigureAwait(false);
        while (!stoppingToken.IsCancellationRequested)
        {
            var c = Plugin.Instance?.Configuration;
            if (c is { Enabled: true } && SeerrClient.HasCredentials(c) && Mailer.IsConfigured(c))
            {
                await CheckAsync(stoppingToken).ConfigureAwait(false);
            }

            await Task.Delay(TimeSpan.FromMinutes(Math.Clamp(c?.CheckMinutes ?? 5, 1, 1440)), stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>One pass over Seerr's requests. Safe to call from the settings page while the timer runs.</summary>
    public async Task<CheckResult> CheckAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var c = Plugin.Instance!.Configuration;
            var sent = 0;
            try
            {
                var requests = await _seerr.GetRequestsAsync(c, ct).ConfigureAwait(false);
                if (_state.BaselineUtc is null)
                {
                    await BaselineAsync(c, requests, ct).ConfigureAwait(false);
                }
                else
                {
                    sent = await NotifyAsync(c, requests, ct).ConfigureAwait(false);
                }

                LastError = null;
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException or JsonException)
            {
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                LastError = ex is HttpRequestException or TaskCanceledException ? "Couldn't reach Seerr: " + ex.Message : ex.Message;
                _logger.LogWarning("Request Available check failed: {Message}", LastError);
            }

            LastCheckUtc = DateTime.UtcNow;
            return new CheckResult(sent, 0, _state.Count("no-email"), LastError);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>First run: remember what is already available so nobody is emailed about old requests.</summary>
    private async Task BaselineAsync(PluginConfiguration c, List<SeerrRequest> requests, CancellationToken ct)
    {
        var entries = new List<Entry>();
        foreach (var r in requests.Where(r => r.MediaStatus is MediaStatus.Available or MediaStatus.Partial))
        {
            var e = new Entry { RequestId = r.Id, Status = "baseline", User = r.UserName };
            if (!r.IsMovie && r.MediaStatus == MediaStatus.Partial)
            {
                var info = await _seerr.GetMediaAsync(c, r, ct).ConfigureAwait(false);
                e.Seasons = AvailableSeasons(r, info);
                if (e.Seasons.Count < r.Seasons.Count)
                {
                    // Not finished: keep watching for the rest.
                    e.Status = "waiting";
                }
            }

            entries.Add(e);
        }

        _state.PutMany(entries, true);
        _logger.LogInformation("Request Available: {Count} requests were already available and won't be emailed about", entries.Count(e => e.Status == "baseline"));
    }

    private async Task<int> NotifyAsync(PluginConfiguration c, List<SeerrRequest> requests, CancellationToken ct)
    {
        var sent = 0;
        foreach (var r in requests)
        {
            if (sent >= Math.Max(1, c.MaxPerCheck))
            {
                break;
            }

            // Declined, pending or failed requests have nothing to announce.
            if (r.Status is not (2 or 5) || r.MediaStatus is not (MediaStatus.Available or MediaStatus.Partial))
            {
                continue;
            }

            if (r.IsMovie ? !c.NotifyMovies || r.MediaStatus != MediaStatus.Available : !c.NotifyShows)
            {
                continue;
            }

            var entry = _state.Get(r.Id);
            if (entry is { Done: true })
            {
                continue;
            }

            entry ??= new Entry { RequestId = r.Id };
            entry.User = r.UserName;

            if (r.JellyfinUserId is { } uid && c.ExcludedUsers.Contains(uid))
            {
                entry.Status = "skipped";
                entry.Utc = DateTime.UtcNow;
                _state.Put(entry);
                continue;
            }

            var found = _lookup.Find(c, r.JellyfinUserId, r.UserEmail);
            if (found is null)
            {
                if (entry.Status != "no-email")
                {
                    entry.Status = "no-email";
                    entry.Utc = DateTime.UtcNow;
                    entry.Error = "No email address on file for this person.";
                    _state.Put(entry);
                }

                continue;
            }

            MediaInfo info;
            try
            {
                info = await _seerr.GetMediaAsync(c, r, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException)
            {
                _logger.LogWarning("Couldn't read the title for request {Id}: {Message}", r.Id, ex.Message);
                continue;
            }

            var seasons = new List<int>();
            if (!r.IsMovie)
            {
                var ready = r.MediaStatus == MediaStatus.Available && info.SeasonStatus.Count == 0 ? r.Seasons : AvailableSeasons(r, info);
                var fresh = ready.Except(entry.Seasons).ToList();
                var all = r.Seasons.Count == 0 || r.Seasons.All(ready.Contains);
                if (fresh.Count == 0 && !all)
                {
                    continue;
                }

                if (!c.NotifyPartialShows && !all)
                {
                    continue;
                }

                seasons = c.NotifyPartialShows ? fresh : r.Seasons;
                if (c.NotifyPartialShows && fresh.Count == 0)
                {
                    // Everything was already announced piece by piece.
                    entry.Status = "sent";
                    entry.Utc = DateTime.UtcNow;
                    _state.Put(entry);
                    continue;
                }

                entry.Seasons = entry.Seasons.Union(seasons).OrderBy(x => x).ToList();
                if (!all)
                {
                    entry.Status = "waiting";
                }
            }

            entry.Title = info.Title;
            entry.Source = found.Value.Source;
            try
            {
                var (subject, body) = Render(c, r, info, r.UserName, seasons);
                await _mailer.SendAsync(c, found.Value.Email, subject, body, ServerName, ct).ConfigureAwait(false);
                entry.Status = r.IsMovie || entry.Status != "waiting" ? "sent" : "waiting";
                entry.Error = null;
                sent++;
                _logger.LogInformation("Emailed {User} (address from {Source}) that \"{Title}\" is available", r.UserName, found.Value.Source, info.Title);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                entry.Attempts++;
                entry.Status = entry.Attempts >= MaxAttempts ? "failed" : "retry";
                entry.Error = ex.InnerException is null ? ex.Message : ex.Message + " " + ex.InnerException.Message;
                _logger.LogWarning("Couldn't email {User} about \"{Title}\": {Error}", r.UserName, info.Title, entry.Error);
            }

            entry.Utc = DateTime.UtcNow;
            _state.Put(entry);
        }

        return sent;
    }

    private static List<int> AvailableSeasons(SeerrRequest r, MediaInfo info) =>
        r.Seasons.Where(s => info.SeasonStatus.TryGetValue(s, out var st) && st == MediaStatus.Available).ToList();

    public (string Subject, string Body) Render(PluginConfiguration c, SeerrRequest r, MediaInfo info, string username, List<int> seasons)
    {
        var watch = WatchUrl(c, r);
        var kind = r.IsMovie ? "movie" : "show";
        var details = new List<string>();
        if (info.Year is not null)
        {
            details.Add(info.Year);
        }

        if (!r.IsMovie && seasons.Count > 0)
        {
            details.Add((seasons.Count == 1 ? "Season " : "Seasons ") + string.Join(", ", seasons));
        }

        if (r.Is4k)
        {
            details.Add("4K");
        }

        var poster = info.PosterUrl is null
            ? string.Empty
            : $"<td width=\"92\" style=\"padding:14px 0 14px 14px;vertical-align:top\"><img src=\"{WebUtility.HtmlEncode(info.PosterUrl)}\" width=\"78\" alt=\"\" style=\"display:block;width:78px;border-radius:8px;border:0\"></td>";
        var values = new Dictionary<string, string>
        {
            ["username"] = username,
            ["title"] = info.Title,
            ["year"] = info.Year ?? string.Empty,
            ["type"] = kind,
            ["details"] = string.Join(" · ", details),
            ["watchUrl"] = watch,
            ["serverName"] = ServerName,
            ["accentColor"] = _mailer.Accent(c)
        };
        var subject = Mailer.Fill(c.Subject, values, false);
        var body = Mailer.Fill(c.Body.Replace("{posterCell}", poster, StringComparison.OrdinalIgnoreCase), values, true);
        return (subject, body);
    }

    public static string WatchUrl(PluginConfiguration c, SeerrRequest r)
    {
        var baseUrl = c.PublicUrl.Trim().TrimEnd('/');
        if (baseUrl.Length > 0)
        {
            return string.IsNullOrEmpty(r.JellyfinMediaId) ? baseUrl + "/web/" : $"{baseUrl}/web/#/details?id={Uri.EscapeDataString(r.JellyfinMediaId)}";
        }

        // No public Jellyfin address given: Seerr's own page for the title still opens it.
        return $"{c.SeerrUrl.Trim().TrimEnd('/')}/{(r.IsMovie ? "movie" : "tv")}/{r.TmdbId}";
    }
}
