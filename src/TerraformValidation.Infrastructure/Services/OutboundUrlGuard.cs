using System.Net;
using System.Net.Sockets;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Server-side request forgery guard for user-supplied URLs (webhooks, VCS remotes): only http(s)
/// to public addresses. IPv4 and IPv6 private, loopback, link-local (cloud metadata), unique-local,
/// carrier-grade NAT and IPv4-mapped forms are all refused, for literal hosts and for every address
/// the host name resolves to.
/// </summary>
public static class OutboundUrlGuard
{
    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127 ||
                     (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ||   // 100.64.0.0/10 carrier-grade NAT
                     (b[0] == 169 && b[1] == 254) ||                 // link-local, instance metadata
                     (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                     (b[0] == 192 && b[1] == 168) ||
                     (b[0] == 192 && b[1] == 0 && b[2] == 0) ||      // 192.0.0.0/24 IETF
                     (b[0] == 198 && (b[1] == 18 || b[1] == 19)) ||  // benchmarking
                     b[0] >= 224);                                    // multicast and reserved
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
                return false;
            var b = address.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return false;               // fc00::/7 unique local
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) return false; // documentation
            return true;
        }

        return false;
    }

    public static async Task<bool> IsSafeAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
        if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return false;

        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var literal))
            return IsPublicAddress(literal);

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(uri.Host, ct);
            return addresses.Length > 0 && addresses.All(IsPublicAddress);
        }
        catch
        {
            return false; // unresolvable = unsafe
        }
    }
}
