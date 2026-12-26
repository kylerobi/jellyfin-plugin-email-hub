using System.Text.Json;
using Jellyfin.Plugin.EmailHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>
/// The addresses on people's Seerr accounts, by Jellyfin user. Kept in memory only, so looking someone up doesn't
/// have to wait for Seerr each time.
/// </summary>
public class SeerrAddresses
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly SeerrClient _seerr;
    private readonly ILogger<SeerrAddresses> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Dictionary<Guid, string> _known = new();
    private string _readFrom = string.Empty;
    private DateTime _nextRead;

    public SeerrAddresses(SeerrClient seerr, ILogger<SeerrAddresses> logger)
    {
        _seerr = seerr;
        _logger = logger;
    }

    /// <summary>Whether the last read worked, so someone without an address here really has none in Seerr.</summary>
    public bool IsCurrent { get; private set; }

    public string? Find(Guid userId) => _known.GetValueOrDefault(userId);

    /// <summary>Reads the addresses again if they're old. Seerr being away isn't an error here: the last known ones stay.</summary>
    public async Task RefreshAsync(PluginConfiguration c, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var from = c.SeerrUrl + "\n" + c.SeerrApiKey;
            if (from != _readFrom)
            {
                // Another Seerr: its users aren't the ones known so far.
                _known = new();
                _readFrom = from;
                _nextRead = default;
                IsCurrent = false;
            }

            if (!SeerrClient.HasCredentials(c) || DateTime.UtcNow < _nextRead)
            {
                return;
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Timeout);
            try
            {
                _known = await _seerr.GetAddressesAsync(c, limit.Token).ConfigureAwait(false);
                _nextRead = DateTime.UtcNow + MaxAge;
                IsCurrent = true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or JsonException))
            {
                _nextRead = DateTime.UtcNow + RetryAfter;
                IsCurrent = false;
                _logger.LogWarning("Could not read the addresses in Seerr: {Message}", ex.Message);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
