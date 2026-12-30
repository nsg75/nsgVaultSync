using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace NsgVaultSync.Web.Infrastructure;

/// <summary>
/// How often a password or an API key can be tried: at most ten forms a minute are sent by one user, or by one address before the sign-in.
/// Opening a page is no attempt and is never counted, and nobody uses up the attempts of someone else.
/// </summary>
public static class SubmitLimit
{
    public const string Policy = "guard";
    public const int PerMinute = 10;

    public static RateLimitPartition<string> Partition(HttpContext http)
        => HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
            ? RateLimitPartition.GetNoLimiter("read")
            : RateLimitPartition.GetFixedWindowLimiter(Caller(http), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = PerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });

    /// <summary>Who sends: the user who is signed in, else the address (of IPv6 the network, /56: a line at home has up to 256 networks).</summary>
    public static string Caller(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated == true && http.User.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } user) return "user:" + user;
        if (http.Connection.RemoteIpAddress is not { } address) return "address:unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return "address:" + address;
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 7, 9);
        return "address:" + new IPAddress(bytes) + "/56";
    }
}
