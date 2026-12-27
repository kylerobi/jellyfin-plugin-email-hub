using System.Net;

namespace Jellyfin.Plugin.EmailHub.Services;

/// <summary>
/// Follows a redirect only while it stays on the same address, or goes from http to https on the same host. HttpClient would otherwise send the
/// Seerr API key along to whatever address a redirect names.
/// </summary>
public class SameHostRedirects : DelegatingHandler
{
    /// <summary>The HTTP client for Seerr.</summary>
    public const string ClientName = "Jellyfin.Plugin.EmailHub.Seerr";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        for (var hop = 0; hop < 5 && IsRedirect(response.StatusCode) && response.Headers.Location is { } location; hop++)
        {
            var from = request.RequestUri!;
            var to = new Uri(from, location);
            var sameHost = string.Equals(to.Host, from.Host, StringComparison.OrdinalIgnoreCase)
                && (to.Scheme == from.Scheme ? to.Port == from.Port : to.Scheme == Uri.UriSchemeHttps);
            if (!sameHost)
            {
                response.Dispose();
                throw new InvalidOperationException($"Seerr's address redirects to {to.GetLeftPart(UriPartial.Authority)}, so the API key wasn't sent on. Enter the address Seerr itself answers on.");
            }

            if (request.Method != HttpMethod.Get)
            {
                break;
            }

            response.Dispose();
            request.RequestUri = to;
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    private static bool IsRedirect(HttpStatusCode code) => (int)code is 301 or 302 or 303 or 307 or 308;
}
