// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;

namespace ContentAuthenticity;

/// <summary>
/// Opens connections for <see cref="HttpResolver"/>'s default client. Checking the address actually connected to,
/// rather than the host in the URL, also stops host names that resolve to internal addresses.
/// </summary>
internal static class NetworkGuard
{
    public static bool IsPublic(IPEndPoint endPoint) => !IsNonGlobal(endPoint.Address);

    public static async ValueTask<Stream> ConnectAsync(DnsEndPoint endPoint, Func<IPEndPoint, bool> isAllowed, CancellationToken cancellationToken)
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
            $"Connecting to {endPoint.Host} isn't allowed because it doesn't resolve to a public address ({string.Join(", ", addresses.Select(address => address.ToString()))}).");
    }

    /// <summary>
    /// Returns whether <paramref name="address"/> is loopback, private, link-local (including cloud metadata),
    /// carrier-grade NAT, documentation, multicast or otherwise not globally routable, like the native resolver.
    /// </summary>
    public static bool IsNonGlobal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            address.TryWriteBytes(b, out _);
            return b[0] == 0                                    // 0.0.0.0/8
                || b[0] == 10                                   // 10.0.0.0/8
                || b[0] == 127                                  // 127.0.0.0/8
                || (b[0] == 100 && (b[1] & 0xc0) == 64)         // 100.64.0.0/10
                || (b[0] == 169 && b[1] == 254)                 // 169.254.0.0/16
                || (b[0] == 172 && (b[1] & 0xf0) == 16)         // 172.16.0.0/12
                || (b[0] == 192 && b[1] == 168)                 // 192.168.0.0/16
                || (b[0] == 192 && b[1] == 0 && b[2] == 2)      // 192.0.2.0/24
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)   // 198.51.100.0/24
                || (b[0] == 203 && b[1] == 0 && b[2] == 113)    // 203.0.113.0/24
                || b[0] >= 224;                                 // multicast, reserved and broadcast
        }

        Span<byte> v6 = stackalloc byte[16];
        address.TryWriteBytes(v6, out _);
        return address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.IPv6Loopback)
            || v6[0] == 0xff                                    // ff00::/8 multicast
            || (v6[0] & 0xfe) == 0xfc                           // fc00::/7 unique local, including fd00:ec2::254
            || address.IsIPv6LinkLocal;                         // fe80::/10
    }
}