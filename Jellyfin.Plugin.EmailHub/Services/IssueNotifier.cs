using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.EmailHub.Configuration;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>
/// Emails the person who reported an issue in Seerr when someone else replies to it, resolves it or opens it again. Seerr
/// numbers its comments in order, so only the highest number seen is kept, plus which issues are resolved and what still has
/// to be sent. Called by <see cref="Notifier"/>.
/// </summary>
public class IssueNotifier
{
    private const int MaxAttempts = 3;
    private const int MaxReplies = 20;
    private const int MaxReplyLength = 4000;
    private const int MaxReportLength = 400;

    // Something nobody could be emailed about in this time is old news.
    internal static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(7);

    private readonly SeerrClient _seerr;
    private readonly Mailer _mailer;
    private readonly EmailLookup _lookup;
    private readonly StateStore _state;
    private readonly LogStore _log;
    private readonly IServerApplicationHost _server;
    private readonly ILogger<IssueNotifier> _logger;

    public IssueNotifier(SeerrClient seerr, Mailer mailer, EmailLookup lookup, StateStore state, LogStore log, IServerApplicationHost server, ILogger<IssueNotifier> logger)
    {
        _seerr = seerr;
        _mailer = mailer;
        _lookup = lookup;
        _state = state;
        _log = log;
        _server = server;
        _logger = logger;
    }

    private string ServerName => string.IsNullOrWhiteSpace(_server.FriendlyName) ? "Jellyfin" : _server.FriendlyName;

    public const string Resolved = "resolved";
    public const string Reopened = "reopened";

    public static bool IsOn(PluginConfiguration c) => c.NotifyIssueReplies || c.NotifyIssueResolved || c.NotifyIssueReopened;

    /// <summary>Whether an email was turned on since the last check, which then only notes what is already there.</summary>
    public bool NeedsFirstCheck(PluginConfiguration c) => IsOn(c) && _state.Read(d => d.IssueSeerr != c.SeerrUrl
        || (c.NotifyIssueReplies && d.IssueCommentSeen is null)
        || (c.NotifyIssueResolved && !d.IssueResolvedOn)
        || (c.NotifyIssueReopened && !d.IssueReopenedOn));

    /// <summary>Forgets what belongs to emails that are off: changes made meanwhile aren't emailed when they're turned on again.</summary>
    public void DropWhatIsOff(PluginConfiguration c) => _state.Update(d =>
    {
        var changed = d.IssueReplies.RemoveAll(r => !(r.Change switch { Resolved => c.NotifyIssueResolved, Reopened => c.NotifyIssueReopened, _ => c.NotifyIssueReplies })) > 0;
        if (!c.NotifyIssueReplies && d.IssueCommentSeen is not null)
        {
            d.IssueCommentSeen = null;
            changed = true;
        }

        if ((!c.NotifyIssueResolved && d.IssueResolvedOn) || (!c.NotifyIssueReopened && d.IssueReopenedOn))
        {
            d.IssueResolvedOn &= c.NotifyIssueResolved;
            d.IssueReopenedOn &= c.NotifyIssueReopened;
            changed = true;
        }

        if (!c.NotifyIssueResolved && !c.NotifyIssueReopened && d.ResolvedIssues is not null)
        {
            d.ResolvedIssues = null;
            changed = true;
        }

        return changed;
    });

    /// <summary>Compares Seerr's issues with the last check and adds what is new to the list of things to send.</summary>
    private void Collect(PluginConfiguration c, Dictionary<int, ListedIssue> issues)
    {
        var first = NeedsFirstCheck(c);
        _state.UseSeerr(c.SeerrUrl);
        DropWhatIsOff(c);
        _state.Update(d =>
        {
            var changed = false;
            var newest = issues.Values.SelectMany(i => i.Comments).DefaultIfEmpty(0).Max();
            if (c.NotifyIssueReplies && newest > (d.IssueCommentSeen ?? -1))
            {
                if (d.IssueCommentSeen is { } seen)
                {
                    d.IssueReplies.AddRange(issues.SelectMany(i => i.Value.Comments.Where(id => id > seen).Select(id => new IssueReply { CommentId = id, IssueId = i.Key })));
                }

                d.IssueCommentSeen = newest;
                changed = true;
            }

            if (!c.NotifyIssueResolved && !c.NotifyIssueReopened)
            {
                return changed;
            }

            var known = d.ResolvedIssues?.ToHashSet();
            var resolved = known ?? new HashSet<int>();
            foreach (var (id, issue) in issues)
            {
                if (!(issue.Resolved ? resolved.Add(id) : resolved.Remove(id)))
                {
                    continue;
                }

                changed = true;
                if (known is null)
                {
                    continue;
                }

                // Only how it stands now counts.
                d.IssueReplies.RemoveAll(r => r.IssueId == id && r.Change is not null);
                var on = issue.Resolved ? c.NotifyIssueResolved && d.IssueResolvedOn : c.NotifyIssueReopened && d.IssueReopenedOn;
                if (on && issue.ChangedBy != issue.ReporterId && !(issue.Updated < DateTime.UtcNow - GiveUpAfter))
                {
                    d.IssueReplies.Add(new IssueReply { IssueId = id, Change = issue.Resolved ? Resolved : Reopened });
                }
            }

            changed |= d.ResolvedIssues is null || d.IssueResolvedOn != c.NotifyIssueResolved || d.IssueReopenedOn != c.NotifyIssueReopened;
            d.ResolvedIssues = resolved.Order().ToList();
            d.IssueResolvedOn = c.NotifyIssueResolved;
            d.IssueReopenedOn = c.NotifyIssueReopened;
            return changed;
        });

        if (first)
        {
            _log.Add(new LogLine { Kind = "info", What = "First check of issues", Detail = "What is already there isn't emailed, later changes are." });
        }
    }

    private void Remove(List<IssueReply> done) => _state.Update(d => d.IssueReplies.RemoveAll(done.Contains) > 0);

    private static bool IsGone(IssueReply r, Dictionary<int, ListedIssue> issues) =>
        !issues.TryGetValue(r.IssueId, out var issue)
        || (r.Change is null ? !issue.Comments.Contains(r.CommentId) : issue.Resolved != (r.Change == Resolved))
        || r.FoundUtc < DateTime.UtcNow - GiveUpAfter;

    /// <summary>One pass over Seerr's issues. Returns how many emails were sent.</summary>
    public async Task<int> CheckAsync(PluginConfiguration c, CancellationToken ct)
    {
        var issues = await _seerr.GetIssuesAsync(c, ct).ConfigureAwait(false);
        Collect(c, issues);

        var sent = 0;
        string? issueSite = null;
        foreach (var group in _state.Read(d => d.IssueReplies.ToList()).GroupBy(r => r.IssueId).OrderBy(g => g.Min(r => r.FoundUtc)))
        {
            // The rest wait for the next check.
            if (sent >= Math.Max(1, c.MaxPerCheck))
            {
                break;
            }

            // Deleted in Seerr since, or too old.
            var replies = group.ToList();
            var gone = replies.Where(r => IsGone(r, issues)).ToList();
            Remove(gone);
            replies = replies.Except(gone).ToList();
            if (replies.Count == 0)
            {
                continue;
            }

            try
            {
                issueSite ??= await _seerr.GetPublicAddressAsync(c, ct).ConfigureAwait(false) ?? string.Empty;
                if (await HandleAsync(c, group.Key, replies, issueSite, ct).ConfigureAwait(false))
                {
                    sent++;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is (HttpRequestException or InvalidOperationException or JsonException or FormatException or OperationCanceledException))
            {
                // One issue that can't be read doesn't hold up the others. It's tried again at the next check.
                _logger.LogWarning("Couldn't read issue {Id} in Seerr: {Message}", group.Key, ex.Message);
            }
        }

        return sent;
    }

    private async Task<bool> HandleAsync(PluginConfiguration c, int issueId, List<IssueReply> waiting, string issueSite, CancellationToken ct)
    {
        var issue = await _seerr.GetIssueAsync(c, issueId, ct).ConfigureAwait(false);
        var ids = waiting.Select(r => r.CommentId).ToHashSet();
        var replies = issue.Comments.Where(m => ids.Contains(m.Id) && m.UserId != issue.ReporterId && !string.IsNullOrWhiteSpace(m.Message)).ToList();
        var change = waiting.Find(r => r.Change is not null)?.Change;
        if (replies.Count == 0 && change is null)
        {
            // The report itself, or the person's own replies.
            Remove(waiting);
            return false;
        }

        // Their own messages don't need to wait for an email.
        var own = waiting.Where(w => w.Change is null && replies.All(r => r.Id != w.CommentId)).ToList();
        Remove(own);
        waiting = waiting.Except(own).ToList();

        var info = await _seerr.GetMediaAsync(c, issue.Media, ct).ConfigureAwait(false);
        var what = LogText(change, replies.Count);
        var line = new LogLine { What = info.Title, User = issue.ReporterName };
        if (issue.Media.JellyfinUserId is { } uid && c.ExcludedUsers.Contains(uid))
        {
            Remove(waiting);
            line.Kind = "skipped";
            line.Detail = what + ". Emails are turned off for this person.";
            _log.Add(line);
            return false;
        }

        var found = _lookup.Find(c, issue.Media.JellyfinUserId, issue.Media.UserEmail);
        if (found is null)
        {
            if (waiting.Any(w => !w.NoEmail))
            {
                _state.Update(_ =>
                {
                    waiting.ForEach(w => w.NoEmail = true);
                    return true;
                });
                line.Kind = "no-email";
                line.Detail = what + ". No email address on file for this person.";
                _log.Add(line);
            }

            return false;
        }

        try
        {
            var (subject, body) = Render(c, issue, replies, change, info, issueSite);
            await _mailer.SendAsync(c, found.Value.Email, subject, body, ServerName, ct).ConfigureAwait(false);
            _logger.LogInformation("Emailed {User} (address from {Source}) about their issue with \"{Title}\"", issue.ReporterName, found.Value.Source, info.Title);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var error = (ex.InnerException is null ? ex.Message : ex.Message + " " + ex.InnerException.Message).TrimEnd('.');
            _state.Update(_ =>
            {
                waiting.ForEach(w => w.Attempts++);
                return true;
            });
            var giveUp = waiting.Where(w => w.Attempts >= MaxAttempts).ToList();
            Remove(giveUp);
            _logger.LogWarning("Couldn't email {User} about their issue: {Error}", issue.ReporterName, error);
            line.Kind = "failed";
            line.Detail = $"{what}. {error}. {(giveUp.Count == waiting.Count ? "Gave up." : "Will try again.")}";
            _log.Add(line);
            return false;
        }

        Remove(waiting);
        line.Kind = "sent";
        line.Detail = what;
        _log.Add(line);
        return true;
    }

    private static string LogText(string? change, int replies)
    {
        var said = replies == 1 ? "reply" : $"{replies} replies";
        return change is not null ? $"Issue {change}" + (replies == 0 ? string.Empty : $", with {(replies == 1 ? "a reply" : said)}")
            : replies == 1 ? "Reply to an issue" : said + " to an issue";
    }

    /// <summary>
    /// The email about an issue: new replies, that it was resolved or reopened (<paramref name="change"/>), or both. <paramref name="issueSite"/> is the address people open Seerr on, or empty.
    /// </summary>
    public (string Subject, string Body) Render(PluginConfiguration c, SeerrIssue issue, List<SeerrComment> replies, string? change, MediaInfo info, string issueSite)
    {
        // Without Seerr's public address the button opens Jellyfin: the address this server uses often works only in here.
        var toIssue = issueSite.Length > 0 || c.PublicUrl.Trim().Length == 0;
        var url = toIssue
            ? $"{(issueSite.Length > 0 ? issueSite : c.SeerrUrl.Trim()).TrimEnd('/')}/issues/{issue.Id}"
            : Notifier.WatchUrl(c, issue.Media);
        var accent = _mailer.Accent(c);
        var values = new Dictionary<string, string>
        {
            ["username"] = issue.ReporterName,
            ["title"] = info.Title,
            ["year"] = info.Year ?? string.Empty,
            ["issueType"] = issue.TypeName,
            ["details"] = Details(issue),
            ["status"] = issue.Resolved ? "resolved" : "open",
            ["count"] = replies.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["heading"] = change switch { Resolved => "Your issue is resolved", Reopened => "Your issue was reopened", _ => replies.Count == 1 ? "New reply to your issue" : "New replies to your issue" },
            ["intro"] = change is null
                ? (replies.Count == 1 ? "there's a new reply" : $"there are {replies.Count} new replies") + " to an issue you reported"
                : "an issue you reported was marked as " + (change == Resolved ? "resolved" : "open again"),
            ["statusText"] = change is null && issue.Resolved ? "The issue is marked as resolved." : string.Empty,
            ["buttonUrl"] = url,
            ["buttonText"] = toIssue ? "View the issue" : "Open " + info.Title,
            ["serverName"] = ServerName,
            ["accentColor"] = accent
        };

        // What people typed goes in last, so a {placeholder} in it stays as it is.
        const string IssueMark = "\u0001", RepliesMark = "\u0002";
        var body = c.IssueBody
            .Replace("{issue}", IssueMark, StringComparison.OrdinalIgnoreCase)
            .Replace("{replies}", RepliesMark, StringComparison.OrdinalIgnoreCase);
        var filled = Mailer.Fill(body, values, true).Split(IssueMark);
        var cards = string.Concat(replies.TakeLast(MaxReplies).Select(r => Reply(r, accent)));
        body = string.Join(IssueCard(issue, info, url), filled.Select(part => part.Replace(RepliesMark, cards, StringComparison.Ordinal)));
        return (Mailer.Fill(c.IssueSubject, values, false), body);
    }

    private static string Details(SeerrIssue issue)
    {
        var details = new List<string>();
        if (!issue.Media.IsMovie && issue.Season > 0)
        {
            details.Add($"Season {issue.Season}" + (issue.Episode > 0 ? $", episode {issue.Episode}" : string.Empty));
        }

        if (issue.Resolved)
        {
            details.Add("Resolved");
        }

        return string.Join(" · ", details);
    }

    private static string IssueCard(SeerrIssue issue, MediaInfo info, string link)
    {
        var details = Details(issue);
        var report = issue.Comments.FirstOrDefault(m => m.UserId == issue.ReporterId)?.Message;
        return "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:0 0 18px;background:#f4f7f5;border-radius:12px\"><tr>"
            + Notifier.PosterCell(info, link)
            + "<td style=\"padding:18px 22px;font-size:15px;color:#333;vertical-align:top\">"
            + $"<div style=\"color:#777;font-size:12px;letter-spacing:.06em;text-transform:uppercase\">{WebUtility.HtmlEncode(issue.TypeName)}</div>"
            + $"<div style=\"font-size:19px;font-weight:700;margin:2px 0 4px\"><a href=\"{WebUtility.HtmlEncode(link)}\" style=\"color:#333;text-decoration:none\">{WebUtility.HtmlEncode(info.Title)}</a></div>"
            + (details.Length > 0 ? $"<div>{WebUtility.HtmlEncode(details)}</div>" : string.Empty)
            + (string.IsNullOrWhiteSpace(report) ? string.Empty : $"<div style=\"margin-top:8px;color:#777;font-size:14px;word-break:break-word\">You wrote: {Text(report, MaxReportLength)}</div>")
            + "</td></tr></table>";
    }

    private static string Reply(SeerrComment r, string accent) =>
        $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:0 0 14px\"><tr><td style=\"border-left:4px solid {WebUtility.HtmlEncode(accent)};padding:4px 0 4px 16px\">"
        + $"<div style=\"color:#777;font-size:13px;margin:0 0 2px\">{WebUtility.HtmlEncode(r.UserName)} replied</div>"
        + $"<div style=\"font-size:16px;color:#222;word-break:break-word\">{Text(r.Message, MaxReplyLength)}</div></td></tr></table>";

    /// <summary>What someone typed, as safe HTML with its line breaks.</summary>
    internal static string Text(string text, int max)
    {
        text = text.Trim();
        if (text.Length > max)
        {
            text = text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)].TrimEnd() + "…";
        }

        return WebUtility.HtmlEncode(text.ReplaceLineEndings("\n")).Replace("\n", "<br>", StringComparison.Ordinal);
    }
}
