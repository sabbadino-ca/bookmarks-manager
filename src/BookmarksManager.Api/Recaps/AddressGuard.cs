using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace BookmarksManager.Api.Recaps;

/// <summary>The host of a URL resolves to an internal address. The page is not downloaded.</summary>
public sealed class BlockedAddressException(string host, IEnumerable<IPAddress> addresses)
    : IOException($"The host '{host}' resolves to an internal address ({string.Join(", ", addresses)}). Internal addresses are blocked.");

/// <summary>
/// Blocks downloads from internal addresses (loopback, private, link-local, Azure platform addresses, …),
/// so that a bookmark URL cannot reach internal services of the server. Used as the connect callback of the
/// page download client: the check runs on the address that is really used, also after each redirect.
/// </summary>
public static class AddressGuard
{
    /// <summary>Azure platform address (wire server, DNS, health probes): public range, but internal.</summary>
    private static readonly IPAddress AzureWireServer = IPAddress.Parse("168.63.129.16");

    public static bool IsBlocked(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(AzureWireServer)) return true;

        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
                || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None)
                || (b[0] & 0xFE) == 0xFC;                        // fc00::/7 unique local
        }
        return b[0] == 0                                         // 0.0.0.0/8
            || b[0] == 10                                        // 10.0.0.0/8
            || b[0] == 127                                       // loopback
            || (b[0] == 169 && b[1] == 254)                      // link-local, cloud metadata (169.254.169.254)
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)         // 172.16.0.0/12
            || (b[0] == 192 && b[1] == 168)                      // 192.168.0.0/16
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)        // 100.64.0.0/10 carrier-grade NAT
            || (b[0] == 198 && (b[1] == 18 || b[1] == 19))       // 198.18.0.0/15 benchmarks
            || b[0] >= 224;                                      // multicast, reserved, broadcast
    }

    /// <summary>Connect callback for <see cref="SocketsHttpHandler"/>: resolves the host and refuses internal addresses.</summary>
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0) throw new IOException($"The host '{host}' has no address.");
        if (addresses.Any(IsBlocked)) throw new BlockedAddressException(host, addresses);

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
