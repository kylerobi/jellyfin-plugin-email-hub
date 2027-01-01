using System.Text.Json;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.EmailHub.Data;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>What happened to one request.</summary>
public class Entry
{
    public int RequestId { get; set; }

    /// <summary>sent, queued (ready, waiting to be combined), baseline (already available when the plugin first ran), skipped, failed (gave up) or no-email (will retry).</summary>
    public string Status { get; set; } = string.Empty;

    public DateTime Utc { get; set; } = DateTime.UtcNow;

    /// <summary>When the plugin first saw something new to email about; cleared once it's emailed.</summary>
    public DateTime? ReadyUtc { get; set; }

    public string? Title { get; set; }

    public string? User { get; set; }

    /// <summary>Where the address was found (never the address itself).</summary>
    public string? Source { get; set; }

    public string? Error { get; set; }

    public int Attempts { get; set; }

    /// <summary>Seasons already emailed about (shows only).</summary>
    public List<int> Seasons { get; set; } = new();

    /// <summary>Episodes already emailed about while their season was airing, as "season x episode".</summary>
    public List<string> Episodes { get; set; } = new();

    /// <summary>Only noted by the first check as partly available. A title is saved once there's something to email, so these have none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Noted => Status == "waiting" && Title is null;

    public bool Done => Status is "sent" or "baseline" or "skipped" or "failed";
}

/// <summary>Something new about an issue that the person who reported it may still have to be emailed about.</summary>
public class IssueReply
{
    /// <summary>0 when it isn't a comment.</summary>
    public int CommentId { get; set; }

    /// <summary>"resolved" or "reopened". Null for a comment.</summary>
    public string? Change { get; set; }

    public int IssueId { get; set; }

    public DateTime FoundUtc { get; set; } = DateTime.UtcNow;

    public int Attempts { get; set; }

    /// <summary>The log already says there's no address for this person.</summary>
    public bool NoEmail { get; set; }
}

/// <summary>A declined request that someone may still have to be emailed about.</summary>
public class DeclinedRequest
{
    public int RequestId { get; set; }

    public DateTime FoundUtc { get; set; } = DateTime.UtcNow;

    public int Attempts { get; set; }

    /// <summary>The log already says there's no address for this person.</summary>
    public bool NoEmail { get; set; }
}

public class StateData
{
    public DateTime? BaselineUtc { get; set; }

    /// <summary>When episode emails were turned on. Episodes added before that aren't announced.</summary>
    public DateTime? EpisodesSinceUtc { get; set; }

    public List<Entry> Entries { get; set; } = new();

    /// <summary>The newest issue comment that was looked at. Null until reply emails are turned on and the first check is done.</summary>
    public int? IssueCommentSeen { get; set; }

    /// <summary>The Seerr that the issues and declined requests belong to. Another Seerr starts over.</summary>
    public string? IssueSeerr { get; set; }

    public List<IssueReply> IssueReplies { get; set; } = new();

    /// <summary>The issues that were resolved at the last check. Null while neither email about that is on.</summary>
    public List<int>? ResolvedIssues { get; set; }

    /// <summary>Which of the two emails about that were on at the last check, so turning one on doesn't send older changes.</summary>
    public bool IssueResolvedOn { get; set; }

    public bool IssueReopenedOn { get; set; }

    /// <summary>The declined requests that were looked at. Null until emails about them are turned on and the first check is done.</summary>
    public List<int>? DeclinedSeen { get; set; }

    public List<DeclinedRequest> DeclinedWaiting { get; set; } = new();
}

/// <summary>Keeps which requests were handled in state.json in the plugin's data folder.</summary>
public class StateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _lock = new();
    private readonly string _path;
    private readonly ILogger<StateStore> _logger;
    private StateData _data;

    public StateStore(IApplicationPaths paths, ILogger<StateStore> logger)
    {
        _logger = logger;
        var dir = Path.Combine(paths.PluginConfigurationsPath, "EmailHub");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "state.json");
        PrivateFile.RestrictAll(_path);
        _data = Load();
    }

    public DateTime? BaselineUtc
    {
        get { lock (_lock) { return _data.BaselineUtc; } }
    }

    /// <summary>Notes when episode emails were turned on or off, and returns when they were turned on.</summary>
    public DateTime? EpisodesSince(bool on)
    {
        lock (_lock)
        {
            if (on != _data.EpisodesSinceUtc.HasValue)
            {
                _data.EpisodesSinceUtc = on ? DateTime.UtcNow : null;
                Save();
            }

            return _data.EpisodesSinceUtc;
        }
    }

    public Entry? Get(int requestId)
    {
        lock (_lock)
        {
            return _data.Entries.FirstOrDefault(e => e.RequestId == requestId);
        }
    }

    public void Put(Entry entry)
    {
        lock (_lock)
        {
            _data.Entries.RemoveAll(e => e.RequestId == entry.RequestId);
            _data.Entries.Add(entry);
            Save();
        }
    }

    public void PutMany(IEnumerable<Entry> entries, bool setBaseline)
    {
        lock (_lock)
        {
            foreach (var entry in entries)
            {
                _data.Entries.RemoveAll(e => e.RequestId == entry.RequestId);
                _data.Entries.Add(entry);
            }

            if (setBaseline)
            {
                _data.BaselineUtc = DateTime.UtcNow;
            }

            Save();
        }
    }

    /// <summary>
    /// The emails about ready requests are off: what becomes available now is noted without emailing when they're turned on again.
    /// </summary>
    public void StopRequests() => Update(d =>
    {
        var changed = d.BaselineUtc is not null;
        d.BaselineUtc = null;
        return changed;
    });

    public T Read<T>(Func<StateData, T> read)
    {
        lock (_lock)
        {
            return read(_data);
        }
    }

    /// <summary>Changes what is remembered. Saved when <paramref name="change"/> says something changed.</summary>
    public void Update(Func<StateData, bool> change)
    {
        lock (_lock)
        {
            if (change(_data))
            {
                Save();
            }
        }
    }

    /// <summary>Another Seerr has other issues and requests, so what is known about the last one is dropped.</summary>
    public void UseSeerr(string address) => Update(d =>
    {
        if (d.IssueSeerr == address)
        {
            return false;
        }

        d.IssueSeerr = address;
        d.IssueCommentSeen = null;
        d.ResolvedIssues = null;
        d.IssueReplies.Clear();
        d.DeclinedSeen = null;
        d.DeclinedWaiting.Clear();
        return true;
    });

    /// <summary>Forgets everything, so the next check starts again from what is available then.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _data = new StateData();
            Save();
        }
    }

    /// <summary>What was emailed, or tried, lately. Requests only noted by the first check are left out: nothing was sent for them.</summary>
    public List<Entry> Recent(int count)
    {
        lock (_lock)
        {
            return _data.Entries.Where(e => e.Status != "baseline" && !e.Noted).OrderByDescending(e => e.Utc).Take(count).ToList();
        }
    }

    /// <summary>Shows the first check found partly available and that are still being watched.</summary>
    public List<Entry> Noted()
    {
        lock (_lock)
        {
            return _data.Entries.Where(e => e.Noted).ToList();
        }
    }

    /// <summary>Requests someone was emailed about, including shows with more seasons to come.</summary>
    public int EmailedCount()
    {
        lock (_lock)
        {
            return _data.Entries.Count(e => e.Status == "sent" || (e.Status == "waiting" && !e.Noted && e.Error is null));
        }
    }

    public int Count(string status)
    {
        lock (_lock)
        {
            return _data.Entries.Count(e => e.Status == status);
        }
    }

    private StateData Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize<StateData>(File.ReadAllText(_path)) ?? new();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Starting from nothing would email everyone about everything, so keep the broken file and start a new baseline.
            _logger.LogError(ex, "Could not read {Path}; starting again from what is available now", _path);
            try
            {
                File.Move(_path, _path + ".broken-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
            }
            catch (IOException)
            {
            }
        }

        return new();
    }

    private void Save() => PrivateFile.Write(_path, JsonSerializer.Serialize(_data, JsonOptions));
}
