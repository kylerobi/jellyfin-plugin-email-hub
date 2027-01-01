using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.EmailHub.Configuration;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>
/// Emails the person who reported an issue in Seerr when someone else replies to it. Seerr numbers its comments in order, so
/// only the highest number seen is kept, plus the replies that still have to be sent. Called by <see cref="Notifier"/>.
/// </summary>
public class IssueNotifier
{
    private const int MaxAttempts = 3;
    private const int MaxReplies = 20;
    private const int MaxReplyLength = 4000;
    private const int MaxReportLength = 400;

    // A reply nobody could be emailed about in this time is old news.
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(7);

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

    /// <summary>Whether the next check only notes the replies that are already there.</summary>
    public bool NeedsFirstCheck(PluginConfiguration c) => _state.IssueCommentSeen(c.SeerrUrl) is null;

    /// <summary>One pass over Seerr's issues. Returns how many emails were sent.</summary>
    public async Task<int> CheckAsync(PluginConfiguration c, CancellationToken ct)
    {
        var issues = await _seerr.GetIssueCommentsAsync(c, ct).ConfigureAwait(false);
        var newest = issues.Values.SelectMany(x => x).DefaultIfEmpty(0).Max();
        if (_state.IssueCommentSeen(c.SeerrUrl) is not { } seen)
        {
            _state.StartIssues(c.SeerrUrl, newest);
            _log.Add(new LogLine { Kind = "info", What = "First check of issues", Detail = "Replies that are already there aren't emailed, later ones are." });
            return 0;
        }

        _state.AddIssueReplies(issues.SelectMany(i => i.Value.Where(id => id > seen).Select(id => new IssueReply { CommentId = id, IssueId = i.Key })), Math.Max(seen, newest));

        var sent = 0;
        string? issueSite = null;
        foreach (var group in _state.IssueReplies().GroupBy(r => r.IssueId).OrderBy(g => g.Min(r => r.CommentId)))
        {
            // The rest wait for the next check.
            if (sent >= Math.Max(1, c.MaxPerCheck))
            {
                break;
            }

            // Deleted in Seerr since, or too old.
            var replies = group.ToList();
            var gone = replies.Where(r => !issues.TryGetValue(r.IssueId, out var ids) || !ids.Contains(r.CommentId) || r.FoundUtc < DateTime.UtcNow - GiveUpAfter).ToList();
            _state.RemoveIssueReplies(gone);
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
        if (replies.Count == 0)
        {
            // The report itself, or the person's own replies.
            _state.RemoveIssueReplies(waiting);
            return false;
        }

        // Their own messages don't need to wait for an email.
        var own = waiting.Where(w => replies.All(r => r.Id != w.CommentId)).ToList();
        _state.RemoveIssueReplies(own);
        waiting = waiting.Except(own).ToList();

        var info = await _seerr.GetMediaAsync(c, issue.Media, ct).ConfigureAwait(false);
        var line = new LogLine { What = info.Title, User = issue.ReporterName };
        if (issue.Media.JellyfinUserId is { } uid && c.ExcludedUsers.Contains(uid))
        {
            _state.RemoveIssueReplies(waiting);
            line.Kind = "skipped";
            line.Detail = "Reply to an issue. Emails are turned off for this person.";
            _log.Add(line);
            return false;
        }

        var found = _lookup.Find(c, issue.Media.JellyfinUserId, issue.Media.UserEmail);
        if (found is null)
        {
            if (waiting.Any(w => !w.NoEmail))
            {
                waiting.ForEach(w => w.NoEmail = true);
                _state.SaveIssueReplies();
                line.Kind = "no-email";
                line.Detail = "Reply to an issue. No email address on file for this person.";
                _log.Add(line);
            }

            return false;
        }

        try
        {
            var (subject, body) = Render(c, issue, replies, info, issueSite);
            await _mailer.SendAsync(c, found.Value.Email, subject, body, ServerName, ct).ConfigureAwait(false);
            _logger.LogInformation("Emailed {User} (address from {Source}) about a reply to their issue with \"{Title}\"", issue.ReporterName, found.Value.Source, info.Title);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var error = (ex.InnerException is null ? ex.Message : ex.Message + " " + ex.InnerException.Message).TrimEnd('.');
            waiting.ForEach(w => w.Attempts++);
            var giveUp = waiting.Where(w => w.Attempts >= MaxAttempts).ToList();
            _state.RemoveIssueReplies(giveUp);
            _state.SaveIssueReplies();
            _logger.LogWarning("Couldn't email {User} about a reply to their issue: {Error}", issue.ReporterName, error);
            line.Kind = "failed";
            line.Detail = $"Reply to an issue. {error}. {(giveUp.Count == waiting.Count ? "Gave up." : "Will try again.")}";
            _log.Add(line);
            return false;
        }

        _state.RemoveIssueReplies(waiting);
        line.Kind = "sent";
        line.Detail = replies.Count == 1 ? "Reply to an issue" : $"{replies.Count} replies to an issue";
        _log.Add(line);
        return true;
    }

    /// <summary>The email about one or more replies to an issue. <paramref name="issueSite"/> is the address people open Seerr on, or empty.</summary>
    public (string Subject, string Body) Render(PluginConfiguration c, SeerrIssue issue, List<SeerrComment> replies, MediaInfo info, string issueSite)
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
            ["heading"] = replies.Count == 1 ? "New reply to your issue" : "New replies to your issue",
            ["intro"] = (replies.Count == 1 ? "there's a new reply" : $"there are {replies.Count} new replies") + " to an issue you reported",
            ["statusText"] = issue.Resolved ? "The issue is marked as resolved." : string.Empty,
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
    private static string Text(string text, int max)
    {
        text = text.Trim();
        if (text.Length > max)
        {
            text = text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)].TrimEnd() + "…";
        }

        return WebUtility.HtmlEncode(text.ReplaceLineEndings("\n")).Replace("\n", "<br>", StringComparison.Ordinal);
    }
}
