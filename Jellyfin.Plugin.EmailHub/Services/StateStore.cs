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

public class StateData
{
    public DateTime? BaselineUtc { get; set; }

    /// <summary>When episode emails were turned on. Episodes added before that aren't announced.</summary>
    public DateTime? EpisodesSinceUtc { get; set; }

    public List<Entry> Entries { get; set; } = new();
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
