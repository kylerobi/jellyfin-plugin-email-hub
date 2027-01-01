using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.EmailHub.Configuration;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>Seerr's media status numbers.</summary>
public static class MediaStatus
{
    public const int Partial = 4;
    public const int Available = 5;
}

/// <summary>One request, as the plugin needs it.</summary>
public record SeerrRequest(
    int Id,
    int Status,
    bool IsMovie,
    bool Is4k,
    int TmdbId,
    int MediaStatus,
    string? JellyfinMediaId,
    List<int> Seasons,
    Guid? JellyfinUserId,
    string UserName,
    string? UserEmail,
    int UserId = 0,
    int? ChangedBy = null,
    DateTime? Updated = null);

/// <summary>An issue someone reported. Media holds the title, and the person who reported it where a request has the person who asked.</summary>
public record SeerrIssue(int Id, int Type, bool Resolved, int Season, int Episode, int ReporterId, SeerrRequest Media, List<SeerrComment> Comments)
{
    public string ReporterName => Media.UserName;

    public string TypeName => Type switch { 1 => "Video issue", 2 => "Audio issue", 3 => "Subtitle issue", _ => "Issue" };
}

/// <summary>An issue as Seerr lists it. ChangedBy is who last resolved or reopened it.</summary>
public record ListedIssue(List<int> Comments, bool Resolved, int ReporterId, int? ChangedBy, DateTime? Updated);

public record SeerrComment(int Id, int UserId, string UserName, string Message);

public record MediaInfo(string Title, string? Year, string? PosterUrl, Dictionary<int, int> SeasonStatus, int? AiringSeason = null);

/// <summary>Reads requests and titles from Seerr (or Jellyseerr) with its API key.</summary>
public class SeerrClient
{
    private readonly IHttpClientFactory _httpFactory;

    public SeerrClient(IHttpClientFactory httpFactory)
    {
        _httpFactory = httpFactory;
    }

    public static bool HasCredentials(PluginConfiguration c) =>
        !string.IsNullOrWhiteSpace(c.SeerrUrl) && !string.IsNullOrWhiteSpace(c.SeerrApiKey);

    /// <summary>Checks the address and key. Returns the Seerr version or throws with a readable reason.</summary>
    public async Task<string> TestAsync(PluginConfiguration config, CancellationToken ct)
    {
        using var client = Create(config);
        using (var me = await client.GetAsync("api/v1/auth/me", ct).ConfigureAwait(false))
        {
            await EnsureOk(me, "checking the API key", ct).ConfigureAwait(false);
        }

        var status = await client.GetFromJsonAsync<JsonObject>("api/v1/settings/about", ct).ConfigureAwait(false);
        return status?["version"]?.GetValue<string>() ?? "unknown";
    }

    /// <summary>Every request, newest change first.</summary>
    public async Task<List<SeerrRequest>> GetRequestsAsync(PluginConfiguration config, CancellationToken ct)
    {
        using var client = Create(config);
        var result = new List<SeerrRequest>();
        for (var skip = 0; skip < 10000; skip += 100)
        {
            using var resp = await client.GetAsync($"api/v1/request?take=100&skip={skip}&filter=all&sort=modified", ct).ConfigureAwait(false);
            await EnsureOk(resp, "listing requests", ct).ConfigureAwait(false);
            var page = await resp.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
            var results = page?["results"]?.AsArray();
            if (results is null || results.Count == 0)
            {
                break;
            }

            foreach (var r in results)
            {
                if (r is JsonObject o && Parse(o) is { } req)
                {
                    result.Add(req);
                }
            }

            if (results.Count < 100)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>The address of every Seerr user linked to a Jellyfin account. Seerr puts the user name there when it has none, so those are left out.</summary>
    public async Task<Dictionary<Guid, string>> GetAddressesAsync(PluginConfiguration config, CancellationToken ct)
    {
        using var client = Create(config);
        var result = new Dictionary<Guid, string>();
        for (var skip = 0; skip < 20000; skip += 100)
        {
            using var resp = await client.GetAsync($"api/v1/user?take=100&skip={skip}", ct).ConfigureAwait(false);
            await EnsureOk(resp, "listing users", ct).ConfigureAwait(false);
            var results = (await resp.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false))?["results"] as JsonArray;
            foreach (var u in results ?? new JsonArray())
            {
                if (Guid.TryParse(u?["jellyfinUserId"]?.ToString(), out var id) && u!["email"]?.ToString() is { } email && EmailLookup.LooksLikeEmail(email))
                {
                    result[id] = email.Trim();
                }
            }

            if (results is null || results.Count < 100)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>Every issue, with the numbers of its comments. This list doesn't say who wrote them; <see cref="GetIssueAsync"/> does.</summary>
    public async Task<Dictionary<int, ListedIssue>> GetIssuesAsync(PluginConfiguration config, CancellationToken ct)
    {
        using var client = Create(config);
        var result = new Dictionary<int, ListedIssue>();
        for (var skip = 0; skip < 10000; skip += 100)
        {
            using var resp = await client.GetAsync($"api/v1/issue?take=100&skip={skip}&filter=all&sort=modified", ct).ConfigureAwait(false);
            await EnsureOk(resp, "listing issues", ct).ConfigureAwait(false);
            var results = (await resp.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false))?["results"] as JsonArray;
            foreach (var i in results ?? new JsonArray())
            {
                if (i?["id"] is { } id)
                {
                    result[id.GetValue<int>()] = new ListedIssue(
                        (i["comments"] as JsonArray ?? new JsonArray()).Where(m => m?["id"] is not null).Select(m => m!["id"]!.GetValue<int>()).ToList(),
                        i["status"]?.GetValue<int>() == 2,
                        i["createdBy"]?["id"]?.GetValue<int>() ?? 0,
                        i["modifiedBy"]?["id"]?.GetValue<int>(),
                        Time(i["updatedAt"]));
                }
            }

            if (results is null || results.Count < 100)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>One issue with its comments and who wrote them, oldest first.</summary>
    public async Task<SeerrIssue> GetIssueAsync(PluginConfiguration config, int id, CancellationToken ct)
    {
        using var client = Create(config);
        using var resp = await client.GetAsync($"api/v1/issue/{id}", ct).ConfigureAwait(false);
        await EnsureOk(resp, "reading an issue", ct).ConfigureAwait(false);
        var o = await resp.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
        var by = o?["createdBy"] as JsonObject;
        var media = o?["media"] as JsonObject;
        if (by?["id"] is null || media is null)
        {
            throw new InvalidOperationException("Seerr's answer has no title or person.");
        }

        var comments = (o!["comments"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Where(m => m["id"] is not null && m["user"]?["id"] is not null)
            .Select(m => new SeerrComment(m["id"]!.GetValue<int>(), m["user"]!["id"]!.GetValue<int>(), PersonName(m["user"]!, "An administrator"), m["message"]?.ToString() ?? string.Empty))
            .OrderBy(m => m.Id)
            .ToList();
        return new SeerrIssue(
            id,
            o["issueType"]?.GetValue<int>() ?? 0,
            o["status"]?.GetValue<int>() == 2,
            o["problemSeason"]?.GetValue<int>() ?? 0,
            o["problemEpisode"]?.GetValue<int>() ?? 0,
            by["id"]!.GetValue<int>(),
            new SeerrRequest(
                0,
                0,
                string.Equals(media["mediaType"]?.ToString(), "movie", StringComparison.OrdinalIgnoreCase),
                false,
                media["tmdbId"]?.GetValue<int>() ?? 0,
                0,
                (media["jellyfinMediaId"] ?? media["jellyfinMediaId4k"])?.ToString(),
                new List<int>(),
                Guid.TryParse(by["jellyfinUserId"]?.ToString(), out var jf) ? jf : null,
                PersonName(by, "there"),
                by["email"]?.ToString()),
            comments);
    }

    /// <summary>The address people open Seerr on, from its own settings. Null if it isn't filled in there.</summary>
    public async Task<string?> GetPublicAddressAsync(PluginConfiguration config, CancellationToken ct)
    {
        using var client = Create(config);
        using var resp = await client.GetAsync("api/v1/settings/public", ct).ConfigureAwait(false);
        await EnsureOk(resp, "reading its address", ct).ConfigureAwait(false);
        var url = (await resp.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false))?["applicationUrl"]?.ToString().Trim();
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https") ? url : null;
    }

    /// <summary>Someone's name, for other people to read. Seerr uses the email address for people without a name, which isn't for them.</summary>
    private static string PersonName(JsonNode user, string otherwise) =>
        new[] { "jellyfinUsername", "displayName", "username" }.Select(k => user[k]?.ToString()).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n) && !n.Contains('@', StringComparison.Ordinal)) ?? otherwise;

    internal static SeerrRequest? Parse(JsonObject r)
    {
        var media = r["media"] as JsonObject;
        if (r["id"] is null || media is null)
        {
            return null;
        }

        var is4k = r["is4k"]?.GetValue<bool>() ?? false;
        var isMovie = string.Equals(r["type"]?.ToString() ?? media["mediaType"]?.ToString(), "movie", StringComparison.OrdinalIgnoreCase);
        var by = r["requestedBy"] as JsonObject;
        var seasons = new List<int>();
        if (r["seasons"] is JsonArray sa)
        {
            foreach (var s in sa)
            {
                if (s?["seasonNumber"] is JsonNode n)
                {
                    seasons.Add(n.GetValue<int>());
                }
            }
        }

        return new SeerrRequest(
            r["id"]!.GetValue<int>(),
            r["status"]?.GetValue<int>() ?? 0,
            isMovie,
            is4k,
            media["tmdbId"]?.GetValue<int>() ?? 0,
            (is4k ? media["status4k"] : media["status"])?.GetValue<int>() ?? 0,
            (is4k ? media["jellyfinMediaId4k"] : media["jellyfinMediaId"])?.ToString(),
            seasons,
            Guid.TryParse(by?["jellyfinUserId"]?.ToString(), out var jf) ? jf : null,
            by?["jellyfinUsername"]?.ToString() is { Length: > 0 } jn ? jn : by?["displayName"]?.ToString() ?? by?["username"]?.ToString() ?? string.Empty,
            by?["email"]?.ToString(),
            by?["id"]?.GetValue<int>() ?? 0,
            r["modifiedBy"]?["id"]?.GetValue<int>(),
            Time(r["updatedAt"]));
    }

    private static DateTime? Time(JsonNode? node) =>
        DateTime.TryParse(node?.ToString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    /// <summary>Title, year and poster of a movie or show, plus which seasons of a show are available and which one is airing.</summary>
    public async Task<MediaInfo> GetMediaAsync(PluginConfiguration config, SeerrRequest req, CancellationToken ct)
    {
        using var client = Create(config);
        var kind = req.IsMovie ? "movie" : "tv";
        using var resp = await client.GetAsync($"api/v1/{kind}/{req.TmdbId}", ct).ConfigureAwait(false);
        await EnsureOk(resp, "reading the title", ct).ConfigureAwait(false);
        var o = await resp.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false) ?? new JsonObject();
        var title = (req.IsMovie ? o["title"] : o["name"])?.ToString() ?? "Your request";
        var date = (req.IsMovie ? o["releaseDate"] : o["firstAirDate"])?.ToString();
        var year = date is { Length: >= 4 } ? date[..4] : null;
        var poster = o["posterPath"]?.ToString();
        var seasons = new Dictionary<int, int>();
        if (o["mediaInfo"]?["seasons"] is JsonArray sa)
        {
            foreach (var s in sa)
            {
                var n = s?["seasonNumber"];
                var st = (req.Is4k ? s?["status4k"] : s?["status"]);
                if (n is not null && st is not null)
                {
                    seasons[n.GetValue<int>()] = st.GetValue<int>();
                }
            }
        }

        return new MediaInfo(title, year, string.IsNullOrEmpty(poster) ? null : "https://image.tmdb.org/t/p/w185" + poster, seasons, o["nextEpisodeToAir"]?["seasonNumber"]?.GetValue<int>());
    }

    private HttpClient Create(PluginConfiguration config)
    {
        if (!HasCredentials(config))
        {
            throw new InvalidOperationException("Enter the Seerr address and API key first.");
        }

        if (!Uri.TryCreate(config.SeerrUrl.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("The Seerr address must start with http:// or https://.");
        }

        var client = _httpFactory.CreateClient(SameHostRedirects.ClientName);
        client.BaseAddress = baseUri;
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.Add("X-Api-Key", config.SeerrApiKey.Trim());
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    private static async Task EnsureOk(HttpResponseMessage resp, string step, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode)
        {
            return;
        }

        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        string? message = null;
        try
        {
            message = JsonNode.Parse(body)?["message"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
        }

        var reason = (int)resp.StatusCode switch
        {
            401 or 403 => "Seerr refused the API key",
            404 => "Seerr wasn't found at that address",
            _ => $"Seerr answered {(int)resp.StatusCode}"
        };
        throw new InvalidOperationException($"{reason} while {step}{(string.IsNullOrEmpty(message) ? "." : ": " + message)}");
    }
}
