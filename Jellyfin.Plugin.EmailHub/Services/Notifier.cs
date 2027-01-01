using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.EmailHub.Configuration;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>One title in an email. Seasons and Episodes are the ones being announced (shows only).</summary>
public record ReadyItem(SeerrRequest Request, MediaInfo Info, List<int> Seasons, List<(int Season, int Number)> Episodes);

public record CheckResult(int Sent, int Waiting, int NoEmail, string? Error);

/// <summary>Checks Seerr on a timer and emails each requester once their request is available.</summary>
public class Notifier : BackgroundService
{
    private const int MaxAttempts = 3;
    private const int MaxCards = 20;

    // Older episodes that turn up are the back catalogue being filled in, not this week's.
    private const int RecentEpisodeDays = 14;

    /// <summary>A ready request and where its email goes.</summary>
    private sealed record Pending(Entry Entry, ReadyItem Item, bool Complete, string Email, string Source);

    private readonly SeerrClient _seerr;
    private readonly Mailer _mailer;
    private readonly EmailLookup _lookup;
    private readonly StateStore _state;
    private readonly LogStore _log;
    private readonly IServerApplicationHost _server;
    private readonly ILibraryManager _library;
    private readonly IssueNotifier _issues;
    private readonly DeclineNotifier _declines;
    private readonly ILogger<Notifier> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Notifier(SeerrClient seerr, Mailer mailer, EmailLookup lookup, StateStore state, LogStore log, IServerApplicationHost server, ILibraryManager library, IssueNotifier issues, DeclineNotifier declines, ILogger<Notifier> logger)
    {
        _seerr = seerr;
        _mailer = mailer;
        _lookup = lookup;
        _state = state;
        _log = log;
        HubApi.Log = log;
        _server = server;
        _library = library;
        _issues = issues;
        _declines = declines;
        _logger = logger;
    }

    public string? LastError { get; private set; }

    public DateTime? LastCheckUtc { get; private set; }

    public int HttpPort => _server.HttpPort;

    public string ServerName => string.IsNullOrWhiteSpace(_server.FriendlyName) ? "Jellyfin" : _server.FriendlyName;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged += (_, _) => _ = Task.Run(() => OnSettingsSavedAsync(stoppingToken), stoppingToken);
        }

        // Let Jellyfin finish starting first.
        await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken).ConfigureAwait(false);
        while (!stoppingToken.IsCancellationRequested)
        {
            var c = Plugin.Instance?.Configuration;
            if (c is not null && (c.Enabled || c.NotifyDeclined || IssueNotifier.IsOn(c)) && SeerrClient.HasCredentials(c) && Mailer.IsConfigured(c))
            {
                await CheckAsync(stoppingToken).ConfigureAwait(false);
            }

            await Task.Delay(TimeSpan.FromMinutes(Math.Clamp(c?.CheckMinutes ?? 5, 1, 1440)), stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Notes what is already there as soon as an email about issues or declined requests is turned on. Waiting for the next
    /// check would silently skip a change made in the minutes before it.
    /// </summary>
    private async Task OnSettingsSavedAsync(CancellationToken ct)
    {
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var c = Plugin.Instance!.Configuration;
                _issues.DropWhatIsOff(c);
                if (!c.Enabled)
                {
                    _state.StopRequests();
                }

                if (!c.NotifyDeclined)
                {
                    _declines.Stop();
                }

                if (!SeerrClient.HasCredentials(c) || !Mailer.IsConfigured(c))
                {
                    return;
                }

                if (_issues.NeedsFirstCheck(c))
                {
                    await _issues.CheckAsync(c, ct).ConfigureAwait(false);
                }

                if (_declines.NeedsFirstCheck(c))
                {
                    await _declines.CheckAsync(c, await _seerr.GetRequestsAsync(c, ct).ConfigureAwait(false), 0, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Email Hub couldn't read Seerr yet: {Message}", ex.Message);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>One pass over Seerr's issues and requests, whichever are turned on. Safe to call from the settings page while the timer runs.</summary>
    public async Task<CheckResult> CheckAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var c = Plugin.Instance!.Configuration;
            var sent = 0;
            string? problem = null;
            try
            {
                _issues.DropWhatIsOff(c);
                if (IssueNotifier.IsOn(c))
                {
                    sent = await _issues.CheckAsync(c, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Requests are still checked.
                problem = Problem(ex);
            }

            try
            {
                if (!c.Enabled)
                {
                    _state.StopRequests();
                }

                if (!c.NotifyDeclined)
                {
                    _declines.Stop();
                }

                if (c.Enabled || c.NotifyDeclined)
                {
                    sent = await CheckRequestsAsync(c, sent, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Anything that got past here would end the timer, and .NET then shuts the whole server down.
                problem = Problem(ex);
            }

            // Once, not at every check while it lasts.
            if (problem is null && LastError is not null)
            {
                _log.Add(new LogLine { Kind = "info", What = "Checks are working again" });
            }
            else if (problem is not null && problem != LastError)
            {
                _log.Add(new LogLine { Kind = "failed", What = "Check of Seerr", Detail = problem });
            }

            LastError = problem;
            if (problem is not null)
            {
                _logger.LogWarning("Email Hub check failed: {Message}", problem);
            }

            LastCheckUtc = DateTime.UtcNow;
            return new CheckResult(sent, _state.Count("queued"), _state.Count("no-email"), LastError);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Problem(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException ? "Couldn't reach Seerr: " + ex.Message : ex.Message;

    /// <summary><paramref name="sent"/> is how many emails this check already sent. Returns the new number.</summary>
    private async Task<int> CheckRequestsAsync(PluginConfiguration c, int sent, CancellationToken ct)
    {
        var requests = await _seerr.GetRequestsAsync(c, ct).ConfigureAwait(false);
        if (c.NotifyDeclined)
        {
            sent = await _declines.CheckAsync(c, requests, sent, ct).ConfigureAwait(false);
        }

        if (!c.Enabled)
        {
            // Only the emails about declined requests are on.
        }
        else if (_state.BaselineUtc is null)
        {
            await BaselineAsync(c, requests, ct).ConfigureAwait(false);
        }
        else
        {
            sent = await NotifyAsync(c, requests, sent, ct).ConfigureAwait(false);
        }

        await AddTitlesAsync(c, requests, ct).ConfigureAwait(false);
        return sent;
    }

    /// <summary>Fills in titles for log lines that only have a request number, a few at each check.</summary>
    private async Task AddTitlesAsync(PluginConfiguration c, List<SeerrRequest> requests, CancellationToken ct)
    {
        var untitled = _log.Untitled();
        var titles = new Dictionary<int, string>();
        foreach (var r in requests.Where(r => untitled.Contains(r.Id)).Take(50))
        {
            try
            {
                titles[r.Id] = (await _seerr.GetMediaAsync(c, r, ct).ConfigureAwait(false)).Title;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogDebug("No title for request {Id}: {Message}", r.Id, ex.Message);
            }
        }

        if (titles.Count > 0)
        {
            _log.SetTitles(titles);
        }
    }

    /// <summary>A line about a request, for the Logs tab.</summary>
    private void Log(string kind, Entry e, string? detail) =>
        _log.Add(new LogLine { Kind = kind, What = e.Title, User = e.User, RequestId = e.RequestId, Detail = detail });

    /// <summary>First run: remember what is already available so nobody is emailed about old requests.</summary>
    private async Task BaselineAsync(PluginConfiguration c, List<SeerrRequest> requests, CancellationToken ct)
    {
        var entries = new List<Entry>();
        var notes = new List<LogLine>();
        foreach (var r in requests.Where(r => r.MediaStatus is MediaStatus.Available or MediaStatus.Partial))
        {
            // Known from before these emails were turned off.
            if (_state.Get(r.Id) is { } known && (known.Done || known.Status is "queued" or "retry"))
            {
                continue;
            }

            var e = new Entry { RequestId = r.Id, Status = "baseline", User = r.UserName };
            if (!r.IsMovie && r.MediaStatus == MediaStatus.Partial)
            {
                var info = await _seerr.GetMediaAsync(c, r, ct).ConfigureAwait(false);
                e.Seasons = AvailableSeasons(r, info);
                if (e.Seasons.Count < r.Seasons.Count)
                {
                    // Not finished: keep watching for the rest.
                    e.Status = "waiting";
                    notes.Add(new LogLine { Kind = "noted", What = info.Title, User = e.User, RequestId = e.RequestId, Detail = LogStore.NotedDetail });
                }
            }

            entries.Add(e);
        }

        _state.PutMany(entries, true);
        notes.Add(new LogLine { Kind = "info", What = "First check", Detail = $"{entries.Count(e => e.Status == "baseline")} requests were already available and {notes.Count} shows partly. Nothing was sent for them." });
        _log.Add(notes.ToArray());
        _logger.LogInformation("Email Hub: {Count} requests were already available and won't be emailed about", entries.Count(e => e.Status == "baseline"));
    }

    private async Task<int> NotifyAsync(PluginConfiguration c, List<SeerrRequest> requests, int sent, CancellationToken ct)
    {
        var episodesSince = _state.EpisodesSince(c.NotifyEpisodes);
        var pending = new List<Pending>();
        foreach (var r in requests)
        {
            if (await FindReadyAsync(c, r, episodesSince, ct).ConfigureAwait(false) is { } p)
            {
                pending.Add(p);
            }
        }

        // A message without {items} can only describe one title, so those still go out one by one.
        var combine = CanCombine(c);
        var groups = pending
            .GroupBy(p => (Email: p.Email.ToLowerInvariant(), User: p.Entry.User, Single: combine ? 0 : p.Entry.RequestId))
            .OrderBy(g => g.Min(p => p.Entry.ReadyUtc));
        var due = DateTime.UtcNow.AddMinutes(-Math.Clamp(c.CombineMinutes, 0, 1440));
        foreach (var group in groups)
        {
            var items = group.OrderBy(p => p.Entry.ReadyUtc).ToList();

            // The wait counts from the first title, so a steady stream of arrivals can't hold an email back for good.
            if (sent >= Math.Max(1, c.MaxPerCheck) || (combine && items[0].Entry.ReadyUtc > due))
            {
                foreach (var p in items.Where(p => p.Entry.Status is not ("queued" or "retry")))
                {
                    p.Entry.Status = "queued";
                    p.Entry.Error = null;
                    p.Entry.Utc = DateTime.UtcNow;
                    _state.Put(p.Entry);
                    Log("queued", p.Entry, Details(p.Item));
                }

                continue;
            }

            if (await SendGroupAsync(c, items, ct).ConfigureAwait(false))
            {
                sent++;
            }
        }

        return sent;
    }

    /// <summary>Works out whether a request has something new to email about. Null if not.</summary>
    private async Task<Pending?> FindReadyAsync(PluginConfiguration c, SeerrRequest r, DateTime? episodesSince, CancellationToken ct)
    {
        // Declined, pending or failed requests have nothing to announce.
        if (r.Status is not (2 or 5) || r.MediaStatus is not (MediaStatus.Available or MediaStatus.Partial))
        {
            return null;
        }

        if (r.IsMovie && r.MediaStatus != MediaStatus.Available)
        {
            return null;
        }

        var entry = _state.Get(r.Id);
        if (entry is { Done: true })
        {
            return null;
        }

        if (r.IsMovie ? !c.NotifyMovies : !c.NotifyShows)
        {
            // Old news by the time these are turned on again.
            if (r.MediaStatus == MediaStatus.Available)
            {
                _state.Put(new Entry { RequestId = r.Id, Status = "baseline", User = r.UserName });
            }

            return null;
        }

        entry ??= new Entry { RequestId = r.Id };
        entry.User = r.UserName;

        if (r.JellyfinUserId is { } uid && c.ExcludedUsers.Contains(uid))
        {
            entry.Status = "skipped";
            entry.Utc = DateTime.UtcNow;
            _state.Put(entry);
            Log("skipped", entry, "Emails are turned off for this person.");
            return null;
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
                Log("no-email", entry, entry.Error);
            }

            return null;
        }

        MediaInfo info;
        try
        {
            info = await _seerr.GetMediaAsync(c, r, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogWarning("Couldn't read the title for request {Id}: {Message}", r.Id, ex.Message);
            return null;
        }

        var seasons = new List<int>();
        var episodes = new List<(int Season, int Number)>();
        var complete = true;
        if (!r.IsMovie)
        {
            // Seerr marks a season available only once all its episodes are there, so single episodes never count here.
            var ready = r.MediaStatus == MediaStatus.Available && info.SeasonStatus.Count == 0 ? r.Seasons : AvailableSeasons(r, info);
            var fresh = ready.Except(entry.Seasons).ToList();
            complete = r.Seasons.Count == 0 ? r.MediaStatus == MediaStatus.Available : r.Seasons.All(ready.Contains);
            if (!complete)
            {
                if (episodesSince is { } since)
                {
                    episodes = NewEpisodes(r, info, entry, since);
                }

                if (episodes.Count == 0 && (!c.NotifyPartialShows || fresh.Count == 0))
                {
                    return null;
                }
            }

            if (complete && fresh.Count == 0 && entry.Seasons.Count > 0)
            {
                // Everything was already announced season by season.
                entry.Status = "sent";
                entry.Utc = DateTime.UtcNow;
                _state.Put(entry);
                return null;
            }

            seasons = c.NotifyPartialShows ? fresh : complete ? r.Seasons : [];
        }

        entry.Title = info.Title;
        entry.Source = found.Value.Source;
        entry.ReadyUtc ??= DateTime.UtcNow;
        return new Pending(entry, new ReadyItem(r, info, seasons, episodes), complete, found.Value.Email, found.Value.Source);
    }

    private async Task<bool> SendGroupAsync(PluginConfiguration c, List<Pending> items, CancellationToken ct)
    {
        var user = items[0].Entry.User ?? string.Empty;
        string? error = null;
        try
        {
            var (subject, body) = Render(c, items.Select(p => p.Item).ToList(), user);
            await _mailer.SendAsync(c, items[0].Email, subject, body, ServerName, ct).ConfigureAwait(false);
            _logger.LogInformation("Emailed {User} (address from {Source}) that {Titles} can be watched", user, items[0].Source, string.Join(", ", items.Select(p => $"\"{p.Item.Info.Title}\"")));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.InnerException is null ? ex.Message : ex.Message + " " + ex.InnerException.Message;
            _logger.LogWarning("Couldn't email {User} about {Count} title(s): {Error}", user, items.Count, error);
        }

        foreach (var p in items)
        {
            var e = p.Entry;
            e.Error = error;
            e.Utc = DateTime.UtcNow;
            if (error is null)
            {
                Announced(p, p.Complete ? "sent" : "waiting");
            }
            else if (++e.Attempts < MaxAttempts)
            {
                e.Status = "retry";
            }
            else if (p.Complete)
            {
                e.Status = "failed";
            }
            else
            {
                // Give up on this part only, so the rest of the show is still emailed about.
                Announced(p, "waiting");
            }
        }

        _log.Add(items.Select(p => new LogLine
        {
            Kind = error is null ? "sent" : "failed",
            What = p.Item.Info.Title,
            User = user,
            RequestId = p.Entry.RequestId,
            Detail = error is not null ? error.TrimEnd('.') + (p.Entry.Status == "retry" ? ". Will try again." : ". Gave up.")
                : Details(p.Item) + (items.Count > 1 ? $" · In one email with {items.Count - 1} more" : string.Empty)
        }).ToArray());
        _state.PutMany(items.Select(p => p.Entry), false);
        return error is null;
    }

    private static void Announced(Pending p, string status)
    {
        var e = p.Entry;
        e.Seasons = e.Seasons.Union(p.Item.Seasons).OrderBy(x => x).ToList();
        e.Episodes = e.Episodes.Union(p.Item.Episodes.Select(EpisodeKey)).ToList();
        e.Status = status;
        e.Attempts = 0;
        e.ReadyUtc = null;
    }

    private static string EpisodeKey((int Season, int Number) e) => $"{e.Season}x{e.Number}";

    /// <summary>
    /// This week's episodes: in a requested season that still has episodes to air, aired lately, and added to Jellyfin
    /// since episode emails were turned on. Seerr only knows whole seasons, so these come from Jellyfin's library.
    /// </summary>
    private List<(int Season, int Number)> NewEpisodes(SeerrRequest r, MediaInfo info, Entry entry, DateTime since)
    {
        if (info.AiringSeason is not { } season || !r.Seasons.Contains(season)
            || !Guid.TryParse(r.JellyfinMediaId, out var id) || _library.GetItemById(id) is not Series series)
        {
            return [];
        }

        var aired = DateTime.UtcNow.AddDays(-RecentEpisodeDays);
        return _library.GetItemList(new InternalItemsQuery
            {
                AncestorIds = [series.Id],
                IncludeItemTypes = [BaseItemKind.Episode],
                ParentIndexNumber = season,
                IsVirtualItem = false
            })
            .Where(e => e.IndexNumber is not null && e.PremiereDate >= aired && e.DateCreated >= since)
            .SelectMany(e => Enumerable.Range(e.IndexNumber!.Value, Math.Max(1, ((e as Episode)?.IndexNumberEnd ?? e.IndexNumber.Value) - e.IndexNumber.Value + 1)))
            .Distinct()
            .Order()
            .Select(n => (season, n))
            .Where(e => !entry.Episodes.Contains(EpisodeKey(e)))
            .ToList();
    }

    private static bool CanCombine(PluginConfiguration c) => c.Body.Contains("{items}", StringComparison.OrdinalIgnoreCase);

    private static List<int> AvailableSeasons(SeerrRequest r, MediaInfo info) =>
        r.Seasons.Where(s => info.SeasonStatus.TryGetValue(s, out var st) && st == MediaStatus.Available).ToList();

    /// <summary>The email about one or more titles.</summary>
    public (string Subject, string Body) Render(PluginConfiguration c, List<ReadyItem> items, string username)
    {
        var first = items[0];
        var many = items.Count > 1;
        var kind = first.Request.IsMovie ? "movie" : "show";
        var accent = _mailer.Accent(c);

        // Only episodes of a season that's still airing, not a finished season.
        var episode = first.Episodes.Count > 0 && first.Seasons.Count == 0;
        var recent = RecentUrl(c);
        var values = new Dictionary<string, string>
        {
            ["username"] = username,
            ["title"] = items.Count switch
            {
                1 => first.Info.Title,
                2 => $"{first.Info.Title} and {items[1].Info.Title}",
                _ => $"{first.Info.Title} and {items.Count - 1} more"
            },
            ["year"] = first.Info.Year ?? string.Empty,
            ["type"] = kind,
            ["count"] = items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["heading"] = many ? "Your requests are ready" : !episode ? "Your request is ready" : first.Episodes.Count == 1 ? "A new episode is ready" : "New episodes are ready",
            ["intro"] = many ? $"{items.Count} titles you asked for are" : !episode ? $"the {kind} you asked for is" : first.Episodes.Count == 1 ? "a new episode of the show you asked for is" : "new episodes of the show you asked for are",
            ["details"] = Details(first),
            ["watchUrl"] = WatchUrl(c, first.Request),
            ["buttonUrl"] = recent ?? (many ? HomeUrl(c) : WatchUrl(c, first.Request)),
            ["buttonText"] = recent is not null ? "See what's new" : many ? "Start watching" : "Watch now",
            ["serverName"] = ServerName,
            ["accentColor"] = accent
        };

        // The cards go in last, so a title that happens to contain a {placeholder} stays as it is.
        const string PosterMark = "\u0001", CardsMark = "\u0002";
        var body = c.Body
            .Replace("{posterCell}", PosterMark, StringComparison.OrdinalIgnoreCase)
            .Replace("{items}", CardsMark, StringComparison.OrdinalIgnoreCase);
        body = Mailer.Fill(body, values, true).Replace(PosterMark, PosterCell(first.Info, null), StringComparison.Ordinal);
        if (body.Contains(CardsMark, StringComparison.Ordinal))
        {
            body = body.Replace(CardsMark, Cards(items, i => WatchUrl(c, i.Request)), StringComparison.Ordinal);
        }

        return (Mailer.Fill(c.Subject, values, false), body);
    }

    internal static string Details(ReadyItem item)
    {
        var details = new List<string>();
        if (item.Info.Year is not null)
        {
            details.Add(item.Info.Year);
        }

        if (!item.Request.IsMovie && item.Seasons.Count > 0)
        {
            details.Add((item.Seasons.Count == 1 ? "Season " : "Seasons ") + string.Join(", ", item.Seasons));
        }

        if (item.Episodes.Count > 0)
        {
            details.Add($"Season {item.Episodes[0].Season}, " + (item.Episodes.Count == 1 ? "episode " : "episodes ") + string.Join(", ", item.Episodes.Select(e => e.Number)));
        }

        if (item.Request.Is4k)
        {
            details.Add("4K");
        }

        return string.Join(" · ", details);
    }

    internal static string PosterCell(MediaInfo info, string? link)
    {
        if (info.PosterUrl is null)
        {
            return string.Empty;
        }

        var img = $"<img src=\"{WebUtility.HtmlEncode(info.PosterUrl)}\" width=\"78\" alt=\"\" style=\"display:block;width:78px;border-radius:8px;border:0\">";
        return $"<td width=\"78\" style=\"padding:14px 0 14px 14px;vertical-align:top\">{(link is null ? img : $"<a href=\"{WebUtility.HtmlEncode(link)}\">{img}</a>")}</td>";
    }

    /// <summary>A card for each title. <paramref name="link"/> gives the page a title opens, or null for none.</summary>
    internal static string Cards(List<ReadyItem> items, Func<ReadyItem, string?> link) =>
        string.Concat(items.Take(MaxCards).Select(i => Card(i, link(i))))
        + (items.Count > MaxCards ? $"<p style=\"margin:0 0 12px;color:#555\">and {items.Count - MaxCards} more.</p>" : string.Empty);

    private static string Card(ReadyItem item, string? link)
    {
        var title = WebUtility.HtmlEncode(item.Info.Title);
        return "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:0 0 12px;background:#f4f7f5;border-radius:12px\"><tr>"
            + PosterCell(item.Info, link)
            + "<td style=\"padding:18px 22px;font-size:15px;color:#333;vertical-align:top\">"
            + $"<div style=\"color:#777;font-size:12px;letter-spacing:.06em;text-transform:uppercase\">{(item.Request.IsMovie ? "Movie" : "Show")}</div>"
            + $"<div style=\"font-size:19px;font-weight:700;margin:2px 0 4px\">{(link is null ? title : $"<a href=\"{WebUtility.HtmlEncode(link)}\" style=\"color:#333;text-decoration:none\">{title}</a>")}</div>"
            + $"<div>{WebUtility.HtmlEncode(Details(item))}</div></td></tr></table>";
    }

    /// <summary>The plugin's recently added page, or null if the button should open the title instead.</summary>
    private static string? RecentUrl(PluginConfiguration c)
    {
        var baseUrl = c.PublicUrl.Trim().TrimEnd('/');
        return baseUrl.Length > 0 && c.ButtonOpens != "title" ? baseUrl + "/EmailHub/New" : null;
    }

    private static string HomeUrl(PluginConfiguration c)
    {
        var baseUrl = c.PublicUrl.Trim().TrimEnd('/');
        return baseUrl.Length > 0 ? baseUrl + "/web/" : c.SeerrUrl.Trim().TrimEnd('/') + "/requests";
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
