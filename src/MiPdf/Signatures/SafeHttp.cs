using System.Net;
using System.Net.Sockets;

namespace MiPdf.Signatures;

/// <summary>
/// HTTP clients for URLs taken from untrusted input (certificate extensions in uploaded documents). Every connection,
/// also of redirects, goes to addresses that were checked, so redirects and DNS rebinding cannot reach internal networks.
/// </summary>
internal static class SafeHttp
{
    public static HttpClient CreateClient(bool allowPrivateNetworks, IReadOnlyCollection<string>? allowedHosts, TimeSpan timeout)
    {
#if NETSTANDARD2_0
        // no SocketsHttpHandler: a handler of its own connects through the same check
        var handler = new SafeHttpHandler((host, port, cancellationToken) => ConnectAsync(host, port, allowPrivateNetworks, allowedHosts, cancellationToken))
        {
            MaxAutomaticRedirections = 3,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            // longer than the timeout of the client, which ends the wait for the response as in .NET; reads of the body too
            IOTimeout = timeout + TimeSpan.FromSeconds(5),
        };
#else
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10),
            ConnectCallback = async (context, cancellationToken) =>
                await ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, allowPrivateNetworks, allowedHosts, cancellationToken).ConfigureAwait(false),
        };
#endif
        return new HttpClient(handler) { Timeout = timeout };
    }

    /// <summary>
    /// Connects to <paramref name="host"/> if it is allowed and resolves to allowed addresses; the addresses that were
    /// checked are the ones connected to.
    /// </summary>
    /// <exception cref="HttpRequestException">The host or all its addresses are not allowed.</exception>
    public static async Task<Stream> ConnectAsync(string host, int port, bool allowPrivateNetworks, IReadOnlyCollection<string>? allowedHosts,
        CancellationToken cancellationToken)
    {
        if (allowedHosts is { Count: > 0 } && !allowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
            throw new HttpRequestException($"Host '{host}' is not in the list of allowed hosts.");
        var addresses = IPAddress.TryParse(host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        var allowed = addresses.Where(a => allowPrivateNetworks || IsPublic(a)).ToArray();
        if (allowed.Length == 0)
            throw new HttpRequestException($"Host '{host}' resolves to a private or reserved address; access is blocked (AllowPrivateNetworks).");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// True for globally routable unicast addresses. An IPv6 address that carries an IPv4 address (IPv4-mapped and
    /// -compatible, NAT64, 6to4, SIIT) is public only if the IPv4 address is; Teredo and local-use NAT64 addresses,
    /// whose IPv4 address cannot be checked reliably, are not.
    /// </summary>
    public static bool IsPublic(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var v6 = address.GetAddressBytes();
            if (EmbeddedIPv4(v6) is { } embedded) return IsPublic(embedded);
            if (v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0 && v6[3] == 0) return false;     // Teredo 2001::/32
            if (v6[0] == 0 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B && v6[4] == 0 && v6[5] == 1)
                return false;                                                                // local-use NAT64 64:ff9b:1::/48
        }
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.Broadcast) || address.Equals(IPAddress.IPv6None))
            return false;
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224 ||   // this network, private, loopback, multicast/reserved
                     (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ||              // carrier-grade NAT
                     (b[0] == 169 && b[1] == 254) ||                            // link-local (cloud metadata services)
                     (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                     (b[0] == 192 && b[1] == 168) ||
                     (b[0] == 192 && b[1] == 0 && b[2] == 0) ||
                     (b[0] == 198 && (b[1] == 18 || b[1] == 19)));
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast ||
                     (b[0] & 0xFE) == 0xFC ||                                   // unique local fc00::/7
                     (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8));
        }
        return false;
    }

    /// <summary>
    /// The IPv4 address an IPv6 address carries: IPv4-mapped ::ffff:0:0/96, IPv4-compatible ::/96 (except :: and ::1),
    /// SIIT ::ffff:0:0:0/96, NAT64 64:ff9b::/96 (RFC 6052) and 6to4 2002::/16 (RFC 3056); null for other addresses.
    /// </summary>
    private static IPAddress? EmbeddedIPv4(byte[] b)
    {
        bool Zero(int from, int to)
        {
            for (int i = from; i < to; i++) if (b[i] != 0) return false;
            return true;
        }

        if (b[0] == 0x20 && b[1] == 0x02) return new IPAddress(b.AsSpan(2, 4).ToArray());                        // 6to4
        if (b[0] == 0 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && Zero(4, 12))
            return new IPAddress(b.AsSpan(12, 4).ToArray());                                                    // NAT64
        if (Zero(0, 10) && b[10] == 0xFF && b[11] == 0xFF) return new IPAddress(b.AsSpan(12, 4).ToArray());       // IPv4-mapped
        if (Zero(0, 8) && b[8] == 0xFF && b[9] == 0xFF && b[10] == 0 && b[11] == 0)
            return new IPAddress(b.AsSpan(12, 4).ToArray());                                                    // SIIT
        if (Zero(0, 12) && (!Zero(12, 15) || b[15] > 1)) return new IPAddress(b.AsSpan(12, 4).ToArray());         // IPv4-compatible
        return null;
    }
}
