using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.EmailHub.Data;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>One line on the Logs tab.</summary>
public class LogLine
{
    public DateTime Utc { get; set; } = DateTime.UtcNow;

    /// <summary>sent, queued, noted (found by the first check, nothing sent), skipped, no-email, failed or info.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The title, or the subject for emails that aren't about a request.</summary>
    public string? What { get; set; }

    public string? User { get; set; }

    public string? Detail { get; set; }

    public int? RequestId { get; set; }
}

/// <summary>
/// What the plugin did, for the Logs tab: log.json in the plugin's data folder, newest lines kept. Email addresses are never
/// written to it. A problem with the log never gets in the way of an email.
/// </summary>
public partial class LogStore
{
    private const int MaxLines = 1000;

    private readonly object _lock = new();
    private readonly string _path;
    private readonly ILogger<LogStore> _logger;
    private List<LogLine> _lines = new();

    public LogStore(IApplicationPaths paths, StateStore state, ILogger<LogStore> logger)
    {
        _logger = logger;
        var dir = Path.Combine(paths.PluginConfigurationsPath, "EmailHub");
        _path = Path.Combine(dir, "log.json");
        PrivateFile.RestrictAll(_path);
        try
        {
            if (File.Exists(_path))
            {
                _lines = JsonSerializer.Deserialize<List<LogLine>>(File.ReadAllText(_path)) ?? new();
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not read the Email Hub log, starting a new one: {Message}", ex.Message);
            return;
        }

        // Updating from a version without a log: start it with what is still known.
        Add(state.Recent(MaxLines).Concat(state.Noted()).Select(e => new LogLine
        {
            Utc = e.Utc,
            Kind = e.Noted ? "noted" : e.Status is "waiting" ? "sent" : e.Status is "retry" ? "failed" : e.Status,
            What = e.Title,
            User = e.User,
            Detail = e.Noted ? NotedDetail : e.Error,
            RequestId = e.RequestId
        }).OrderBy(l => l.Utc).ToArray());
    }

    public const string NotedDetail = "Already partly available at the first check. Nothing was sent. Watching for the rest.";

    /// <summary>Newest first.</summary>
    public List<LogLine> All()
    {
        lock (_lock)
        {
            return Enumerable.Reverse(_lines).ToList();
        }
    }

    public void Add(params LogLine[] lines)
    {
        if (lines.Length == 0)
        {
            return;
        }

        lock (_lock)
        {
            foreach (var l in lines)
            {
                // Mail servers like to repeat the address in their errors.
                l.Detail = l.Detail is null ? null : Address().Replace(l.Detail, "(address)");
                l.What = l.What is null ? null : Address().Replace(l.What, "(address)");
                _lines.Add(l);
            }

            if (_lines.Count > MaxLines)
            {
                _lines.RemoveRange(0, _lines.Count - MaxLines);
            }

            Save();
        }
    }

    /// <summary>Request numbers whose title isn't known yet.</summary>
    public HashSet<int> Untitled()
    {
        lock (_lock)
        {
            return _lines.Where(l => l.What is null && l.RequestId is not null).Select(l => l.RequestId!.Value).ToHashSet();
        }
    }

    public void SetTitles(IReadOnlyDictionary<int, string> titles)
    {
        lock (_lock)
        {
            foreach (var l in _lines)
            {
                if (l.What is null && l.RequestId is { } id && titles.TryGetValue(id, out var title))
                {
                    l.What = title;
                }
            }

            Save();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _lines.Clear();
            Save();
        }
    }

    private void Save()
    {
        try
        {
            PrivateFile.Write(_path, JsonSerializer.Serialize(_lines));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not save the Email Hub log: {Message}", ex.Message);
        }
    }

    [GeneratedRegex(@"[^\s<>""'(),;:]+@[^\s<>""'(),;:]+")]
    private static partial Regex Address();
}
