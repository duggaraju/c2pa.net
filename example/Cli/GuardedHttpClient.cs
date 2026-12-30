// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using ContentAuthenticity;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;

namespace Cli;

/// <summary>
/// Sample <see cref="HttpClient"/> for <see cref="HttpResolver"/> when request URLs come from untrusted assets.
/// </summary>
/// <remarks>
/// <para>
/// A resolver registered with <see cref="ContextBuilder.SetHttpResolver"/> sends every request instead of the
/// native HTTP client, so the native network settings (<c>core.allowed_network_hosts</c>,
/// <c>core.allow_redirects</c>, <c>core.http_request_timeout_in_ms</c>) and the native checks for internal
/// addresses don't apply. A plain <see cref="HttpClient"/> follows up to 50 redirects to any address, buffers
/// up to 2 GB, waits up to 100 seconds and uses the system proxy. This client applies its own checks instead:
/// </para>
/// <list type="bullet">
/// <item>It connects only to addresses that the <c>isAllowed</c> callback accepts, by default public ones. The
/// check runs on the addresses a host resolves to, for the first request and for every redirect, and the
/// client connects to the address it checked, so a host name that resolves to an internal address is refused
/// too.</item>
/// <item>It doesn't use a proxy, because the connection would then go to the proxy's address.</item>
/// <item>Like the native client, it allows 10 seconds per request, 10 MiB per response and 10 redirects.</item>
/// </list>
/// <para>
/// Change these to suit the application: for example, check <see cref="DnsEndPoint.Host"/> in
/// <see cref="ConnectAsync"/> to allow only some hosts, or accept a local timestamp server's address in
/// <c>isAllowed</c>.
/// </para>
/// </remarks>
public static class GuardedHttpClient
{
    /// <summary>Creates a client that connects only to endpoints that <paramref name="isAllowed"/> accepts.</summary>
    /// <param name="isAllowed">Decides whether an endpoint may be connected to. By default, public addresses.</param>
    public static HttpClient Create(Func<IPEndPoint, bool>? isAllowed = null)
    {
        var allowed = isAllowed ?? (endPoint => IsPublic(endPoint.Address));
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            MaxAutomaticRedirections = 10,
            // Runs for the first request and for every redirect. HTTP/3 would bypass it, but requests use HTTP/1.1.
            ConnectCallback = (context, cancellationToken) => ConnectAsync(context.DnsEndPoint, allowed, cancellationToken),
        };

        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 10 * 1024 * 1024,
        };
    }

    /// <summary>
    /// Returns whether <paramref name="address"/> is globally routable. Loopback, private, link-local (including
    /// cloud metadata), carrier-grade NAT, documentation, multicast and reserved addresses aren't, as in the
    /// native resolver's check of redirect targets.
    /// </summary>
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            address.TryWriteBytes(b, out _);
            return !(b[0] == 0                                  // 0.0.0.0/8
                || b[0] == 10                                   // 10.0.0.0/8
                || b[0] == 127                                  // 127.0.0.0/8
                || (b[0] == 100 && (b[1] & 0xc0) == 64)         // 100.64.0.0/10
                || (b[0] == 169 && b[1] == 254)                 // 169.254.0.0/16, including 169.254.169.254
                || (b[0] == 172 && (b[1] & 0xf0) == 16)         // 172.16.0.0/12
                || (b[0] == 192 && b[1] == 168)                 // 192.168.0.0/16
                || (b[0] == 192 && b[1] == 0 && b[2] == 2)      // 192.0.2.0/24
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)   // 198.51.100.0/24
                || (b[0] == 203 && b[1] == 0 && b[2] == 113)    // 203.0.113.0/24
                || b[0] >= 224);                                // multicast, reserved and broadcast
        }

        Span<byte> v6 = stackalloc byte[16];
        address.TryWriteBytes(v6, out _);
        return !(address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.IPv6Loopback)
            || v6[0] == 0xff                                    // ff00::/8 multicast
            || (v6[0] & 0xfe) == 0xfc                           // fc00::/7 unique local, including fd00:ec2::254
            || address.IsIPv6LinkLocal);                        // fe80::/10
    }

    private static async ValueTask<Stream> ConnectAsync(DnsEndPoint endPoint, Func<IPEndPoint, bool> isAllowed, CancellationToken cancellationToken)
    {
        var addresses = IPAddress.TryParse(endPoint.Host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(endPoint.Host, cancellationToken).ConfigureAwait(false);

        ExceptionDispatchInfo? lastFailure = null;
        foreach (var address in addresses)
        {
            var target = new IPEndPoint(address, endPoint.Port);
            if (!isAllowed(target))
                continue;

            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(target, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                lastFailure = ExceptionDispatchInfo.Capture(ex);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        lastFailure?.Throw();
        throw new HttpRequestException(
            $"Connecting to {endPoint.Host} isn't allowed because it doesn't resolve to an allowed address ({string.Join(", ", addresses.Select(address => address.ToString()))}).");
    }
}