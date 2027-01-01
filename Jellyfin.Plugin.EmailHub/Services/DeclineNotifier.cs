using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.EmailHub.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>
/// Emails people when an administrator declines their request. Requests the Seerr Request Rules plugin declines are left out:
/// it has an email of its own that says what to watch first. Called by <see cref="Notifier"/>.
/// </summary>
public class DeclineNotifier
{
    private const int DeclinedStatus = 3;
    private const int MaxAttempts = 3;
    private const int MaxNoteLength = 4000;

    // That plugin writes down what it declined just after Seerr has done it, so something declined this recently waits a check.
    private static readonly TimeSpan RulesWrite = TimeSpan.FromSeconds(30);

    private readonly SeerrClient _seerr;
    private readonly Mailer _mailer;
    private readonly EmailLookup _lookup;
    private readonly StateStore _state;
    private readonly LogStore _log;
    private readonly IServerApplicationHost _server;
    private readonly ILogger<DeclineNotifier> _logger;
    private readonly string _rulesPath;

    public DeclineNotifier(SeerrClient seerr, Mailer mailer, EmailLookup lookup, StateStore state, LogStore log, IServerApplicationHost server, IApplicationPaths paths, ILogger<DeclineNotifier> logger)
    {
        _seerr = seerr;
        _mailer = mailer;
        _lookup = lookup;
        _state = state;
        _log = log;
        _server = server;
        _logger = logger;
        _rulesPath = Path.Combine(paths.PluginConfigurationsPath, "SeerrRequestRules", "state.json");
    }

    private string ServerName => string.IsNullOrWhiteSpace(_server.FriendlyName) ? "Jellyfin" : _server.FriendlyName;

    /// <summary>Whether the next check only notes the requests that are already declined.</summary>
    public bool NeedsFirstCheck(PluginConfiguration c) => c.NotifyDeclined && _state.Read(d => d.IssueSeerr != c.SeerrUrl || d.DeclinedSeen is null);

    /// <summary>Forgets what is known: requests declined while this is off aren't emailed when it's turned on again.</summary>
    public void Stop() => _state.Update(d =>
    {
        if (d.DeclinedSeen is null)
        {
            return false;
        }

        d.DeclinedSeen = null;
        d.DeclinedWaiting.Clear();
        return true;
    });

    private void Remove(List<DeclinedRequest> done) => _state.Update(d => d.DeclinedWaiting.RemoveAll(done.Contains) > 0);

    private void Collect(PluginConfiguration c, List<SeerrRequest> declined)
    {
        var first = NeedsFirstCheck(c);
        _state.UseSeerr(c.SeerrUrl);
        _state.Update(d =>
        {
            var seen = d.DeclinedSeen?.ToHashSet() ?? new HashSet<int>();
            var fresh = declined.Where(r => seen.Add(r.Id)).ToList();
            if (d.DeclinedSeen is not null)
            {
                // Nobody needs an email about what they declined themselves, or about something from long ago that Seerr didn't list before.
                d.DeclinedWaiting.AddRange(fresh
                    .Where(r => r.ChangedBy != r.UserId && !(r.Updated < DateTime.UtcNow - IssueNotifier.GiveUpAfter))
                    .Select(r => new DeclinedRequest { RequestId = r.Id }));
            }
            else
            {
                d.DeclinedSeen = new();
            }

            d.DeclinedSeen.AddRange(fresh.Select(r => r.Id));
            return first || fresh.Count > 0;
        });

        if (first)
        {
            _log.Add(new LogLine { Kind = "info", What = "First check of declined requests", Detail = $"{declined.Count} were already declined. Nothing was sent for them." });
        }
    }

    /// <summary>One pass over the requests. <paramref name="sent"/> is how many emails this check already sent. Returns the new number.</summary>
    public async Task<int> CheckAsync(PluginConfiguration c, List<SeerrRequest> requests, int sent, CancellationToken ct)
    {
        var declined = requests.Where(r => r.Status == DeclinedStatus).DistinctBy(r => r.Id).ToDictionary(r => r.Id);
        Collect(c, declined.Values.ToList());

        var waiting = _state.Read(d => d.DeclinedWaiting.ToList());
        var gone = waiting.Where(w => !declined.ContainsKey(w.RequestId) || w.FoundUtc < DateTime.UtcNow - IssueNotifier.GiveUpAfter).ToList();
        Remove(gone);
        waiting = waiting.Except(gone).ToList();
        if (waiting.Count == 0)
        {
            return sent;
        }

        if (DeclinedByRules() is not { } byRules)
        {
            // Better late than an email that shouldn't have been sent.
            return sent;
        }

        var skip = waiting.Where(w => byRules.Contains(w.RequestId)).ToList();
        Remove(skip);
        _log.Add(skip.Select(w => new LogLine { Kind = "noted", User = declined[w.RequestId].UserName, RequestId = w.RequestId, Detail = "Declined by Seerr Request Rules, which has its own email for this." }).ToArray());

        // By the time something found earlier is looked at again, that plugin has written it down. Seerr's clock may be off.
        var now = DateTime.UtcNow;
        waiting = waiting.Except(skip).Where(w => !File.Exists(_rulesPath) || w.FoundUtc < now - RulesWrite || declined[w.RequestId].Updated < now - RulesWrite).ToList();

        string? site = null;
        foreach (var group in waiting.GroupBy(w => declined[w.RequestId].UserId))
        {
            // The rest wait for the next check.
            if (sent >= Math.Max(1, c.MaxPerCheck))
            {
                break;
            }

            try
            {
                site ??= await _seerr.GetPublicAddressAsync(c, ct).ConfigureAwait(false) ?? string.Empty;
                if (await HandleAsync(c, group.ToList(), declined, site, ct).ConfigureAwait(false))
                {
                    sent++;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is (HttpRequestException or InvalidOperationException or JsonException or FormatException or OperationCanceledException))
            {
                _logger.LogWarning("Couldn't read a declined request in Seerr: {Message}", ex.Message);
            }
        }

        return sent;
    }

    /// <summary>One email for everything that was declined for one person.</summary>
    private async Task<bool> HandleAsync(PluginConfiguration c, List<DeclinedRequest> waiting, Dictionary<int, SeerrRequest> declined, string site, CancellationToken ct)
    {
        var person = declined[waiting[0].RequestId];
        void Log(string kind, IEnumerable<(DeclinedRequest W, string? Title)> lines, string detail) =>
            _log.Add(lines.Select(l => new LogLine { Kind = kind, What = l.Title, User = person.UserName, RequestId = l.W.RequestId, Detail = detail }).ToArray());

        if (person.JellyfinUserId is { } uid && c.ExcludedUsers.Contains(uid))
        {
            Remove(waiting);
            Log("skipped", waiting.Select(w => (w, (string?)null)), "Request declined. Emails are turned off for this person.");
            return false;
        }

        var found = _lookup.Find(c, person.JellyfinUserId, person.UserEmail);
        if (found is null)
        {
            var news = waiting.Where(w => !w.NoEmail).ToList();
            if (news.Count > 0)
            {
                _state.Update(_ =>
                {
                    news.ForEach(w => w.NoEmail = true);
                    return true;
                });
                Log("no-email", news.Select(w => (w, (string?)null)), "Request declined. No email address on file for this person.");
            }

            return false;
        }

        var items = new List<(DeclinedRequest W, ReadyItem Item)>();
        foreach (var w in waiting)
        {
            var r = declined[w.RequestId];
            try
            {
                items.Add((w, new ReadyItem(r, await _seerr.GetMediaAsync(c, r, ct).ConfigureAwait(false), r.Seasons.Order().ToList(), [])));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is (HttpRequestException or InvalidOperationException or JsonException or OperationCanceledException))
            {
                // Only this title waits for the next check.
                _logger.LogWarning("Couldn't read the title for request {Id}: {Message}", r.Id, ex.Message);
            }
        }

        if (items.Count == 0)
        {
            return false;
        }

        var lines = items.Select(i => (i.W, (string?)i.Item.Info.Title)).ToList();
        try
        {
            var (subject, body) = Render(c, items.Select(i => i.Item).ToList(), person.UserName, site);
            await _mailer.SendAsync(c, found.Value.Email, subject, body, ServerName, ct).ConfigureAwait(false);
            _logger.LogInformation("Emailed {User} (address from {Source}) about {Count} declined request(s)", person.UserName, found.Value.Source, items.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var error = (ex.InnerException is null ? ex.Message : ex.Message + " " + ex.InnerException.Message).TrimEnd('.');
            _state.Update(_ =>
            {
                items.ForEach(i => i.W.Attempts++);
                return true;
            });
            Remove(items.Where(i => i.W.Attempts >= MaxAttempts).Select(i => i.W).ToList());
            _logger.LogWarning("Couldn't email {User} about a declined request: {Error}", person.UserName, error);
            foreach (var end in lines.GroupBy(l => l.W.Attempts >= MaxAttempts))
            {
                Log("failed", end, $"Request declined. {error}. {(end.Key ? "Gave up." : "Will try again.")}");
            }

            return false;
        }

        Remove(items.Select(i => i.W).ToList());
        Log("sent", lines, "Request declined" + (items.Count > 1 ? $" · In one email with {items.Count - 1} more" : string.Empty));
        return true;
    }

    /// <summary>The email about one or more declined requests. <paramref name="site"/> is the address people open Seerr on, or empty.</summary>
    public (string Subject, string Body) Render(PluginConfiguration c, List<ReadyItem> items, string username, string site)
    {
        var first = items[0];
        var many = items.Count > 1;
        var accent = _mailer.Accent(c);
        site = site.TrimEnd('/');
        var url = site.Length > 0 ? site + "/requests" : string.Empty;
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
            ["type"] = first.Request.IsMovie ? "movie" : "show",
            ["details"] = Notifier.Details(first),
            ["count"] = items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["heading"] = many ? "Your requests were declined" : "Your request was declined",
            ["intro"] = many ? $"{items.Count} of your requests were declined" : $"your request for {(first.Request.IsMovie ? "a movie" : "a show")} was declined",
            ["buttonUrl"] = url,
            ["buttonText"] = "View your requests",
            ["serverName"] = ServerName,
            ["accentColor"] = accent
        };

        const string ItemsMark = "\u0001", NoteMark = "\u0002", ButtonMark = "\u0003";
        var body = Mailer.Fill(
            c.DeclinedBody
                .Replace("{items}", ItemsMark, StringComparison.OrdinalIgnoreCase)
                .Replace("{note}", NoteMark, StringComparison.OrdinalIgnoreCase)
                .Replace("{button}", ButtonMark, StringComparison.OrdinalIgnoreCase),
            values,
            true);

        // There is nothing to open without Seerr's public address.
        var button = url.Length == 0 ? string.Empty : Mailer.Fill(
            "<p style=\"margin:26px 0 0\"><a href=\"{buttonUrl}\" style=\"display:inline-block;background:{accentColor};color:#ffffff;text-decoration:none;font-weight:700;padding:14px 34px;border-radius:999px\">{buttonText}</a></p>",
            values,
            true);
        var note = string.IsNullOrWhiteSpace(c.DeclinedNote) ? string.Empty : $"<p style=\"margin:22px 0 0;color:#333\">{IssueNotifier.Text(c.DeclinedNote, MaxNoteLength)}</p>";
        var cards = Notifier.Cards(items, i => site.Length > 0 ? $"{site}/{(i.Request.IsMovie ? "movie" : "tv")}/{i.Request.TmdbId}" : null);

        // Split, so a mark can't come from a title.
        body = string.Concat(System.Text.RegularExpressions.Regex.Split(body, "([\u0001\u0002\u0003])").Select(part => part switch { ItemsMark => cards, NoteMark => note, ButtonMark => button, _ => part }));
        return (Mailer.Fill(c.DeclinedSubject, values, false), body);
    }

    /// <summary>
    /// The requests Seerr Request Rules declined, from its state.json (the newest 5,000). Empty when that plugin was never here,
    /// null when its file can't be read right now.
    /// </summary>
    private HashSet<int>? DeclinedByRules()
    {
        try
        {
            if (!File.Exists(_rulesPath))
            {
                return new();
            }

            return ((JsonNode.Parse(File.ReadAllText(_rulesPath)) as JsonObject)?["Declined"] as JsonArray ?? new JsonArray()).Select(n => n!.GetValue<int>()).ToHashSet();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or NullReferenceException)
        {
            _logger.LogWarning("Emails about declined requests wait: can't read what Seerr Request Rules declined ({Message})", ex.Message);
            return null;
        }
    }
}
