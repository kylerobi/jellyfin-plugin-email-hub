using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>
/// Lets the send address have a path of the administrator's choosing (setting SendAddress). Runs in front of Jellyfin's own
/// pipeline and passes matching requests on to POST /EmailHub/Send, where the caller and key are checked as usual.
/// </summary>
public sealed class SendAddressHook : IStartupFilter
{
    public const string DefaultPath = "/EmailHub/Send";

    private static readonly object CameThrough = new();

    private readonly IConfigurationManager _config;

    public SendAddressHook(IConfigurationManager config)
    {
        _config = config;
    }

    /// <summary>The path in the saved address, or null when it has none of its own (nothing saved, only a host, or not an http address).</summary>
    public static string? CustomPath(string? address)
    {
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/');
        return path.Length == 0 || path.EndsWith(DefaultPath, StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    /// <summary>Whether the request used the address that is in force: the chosen one if there is one, otherwise the default.</summary>
    public static bool RightAddress(string? address, HttpContext context) => CustomPath(address) is null || context.Items.ContainsKey(CameThrough);

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, following) =>
        {
            Redirect(context);
            return following(context);
        });
        next(app);
    };

    private void Redirect(HttpContext context)
    {
        // Only requests that carry a key, so a path that Jellyfin uses itself keeps working for everyone else.
        var request = context.Request;
        if (!HttpMethods.IsPost(request.Method) || !request.Headers.ContainsKey("X-EmailHub-Key"))
        {
            return;
        }

        var path = CustomPath(Plugin.Instance?.Configuration.SendAddress);
        if (path is null || !string.Equals(path, (request.Path.Value ?? string.Empty).TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var baseUrl = (((NetworkConfiguration)_config.GetConfiguration("network")).BaseUrl ?? string.Empty).Trim().Trim('/');
        context.Items[CameThrough] = true;
        request.Path = (baseUrl.Length == 0 ? string.Empty : "/" + baseUrl) + DefaultPath;
    }
}
