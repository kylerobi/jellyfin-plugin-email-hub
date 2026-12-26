using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.EmailHub.Api;

/// <summary>Decides who can reach POST /EmailHub/Send at all, before the key is looked at.</summary>
public static class SendAccess
{
    // A proxy or tunnel often connects from this machine or the home network, so its requests look local. These headers give
    // it away. X-Original-* is what is left once Jellyfin has read them from a known proxy.
    private static readonly string[] ProxyHeaders =
    {
        "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "X-Original-For", "X-Original-Host", "X-Original-Proto",
        "Forwarded", "X-Real-IP", "CF-Connecting-IP", "CF-Ray", "True-Client-IP", "Via"
    };

    public static bool Allowed(string? sendFrom, HttpContext context)
    {
        if (sendFrom == "any")
        {
            return true;
        }

        // "plugins" and anything unknown: nobody. Other plugins use HubApi and don't come through here.
        if (sendFrom is not ("server" or "lan"))
        {
            return false;
        }

        var ip = context.Connection.RemoteIpAddress;
        if (ip is null || ProxyHeaders.Any(context.Request.Headers.ContainsKey))
        {
            return false;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        return IPAddress.IsLoopback(ip) || (sendFrom == "lan" && IsPrivate(ip));
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal;
        }

        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }
}
