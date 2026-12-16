// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.
using System.Net;
using System.Net.Sockets;

namespace ContentAuthenticity;

/// <summary>
/// Validated form of <see cref="HttpResolverOptions"/>. The address rules mirror the native default resolver.
/// </summary>
internal sealed class HttpResolverPolicy
{
    private readonly HostPattern[]? allowedHosts;

    public HttpResolverPolicy(HttpResolverOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxResponseBytes, nameof(options.MaxResponseBytes));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxResponseBytes, Array.MaxLength, nameof(options.MaxResponseBytes));
        if (options.RequestTimeout != Timeout.InfiniteTimeSpan
            && (options.RequestTimeout <= TimeSpan.Zero || options.RequestTimeout.TotalMilliseconds > int.MaxValue))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.RequestTimeout),
                options.RequestTimeout,
                "The request timeout must be positive and at most Int32.MaxValue milliseconds, or Timeout.InfiniteTimeSpan.");
        }

        MaxResponseBytes = options.MaxResponseBytes;
        RequestTimeout = options.RequestTimeout;
        AllowRedirects = options.AllowRedirects;
        allowedHosts = options.AllowedHosts?.Select(HostPattern.Parse).ToArray();
    }

    public int MaxResponseBytes { get; }

    public TimeSpan RequestTimeout { get; }

    public bool AllowRedirects { get; }

    public void EnsureRequestAllowed(Uri url)
    {
        EnsureSupportedScheme(url);

        // As in the native resolver, an explicit allow-list replaces the link-local and metadata guard.
        if (allowedHosts != null)
            EnsureHostAllowed(url);
        else if (IsMetadataOrLinkLocal(url))
            throw Violation(HttpResolverPolicyViolation.HostNotAllowed, url, $"Requests to the link-local or cloud-metadata address {Describe(url)} are not allowed.");
    }

    public void EnsureRedirectAllowed(Uri from, Uri target)
    {
        if (!AllowRedirects)
            throw Violation(HttpResolverPolicyViolation.RedirectNotAllowed, from, $"The request to {Describe(from)} was redirected, and redirects are not allowed.");

        EnsureSupportedScheme(target);
        if (IsNonGlobal(target))
            throw Violation(HttpResolverPolicyViolation.RedirectTargetNotAllowed, target, $"The request to {Describe(from)} was redirected to the internal address {Describe(target)}.");

        if (allowedHosts != null)
            EnsureHostAllowed(target);
    }

    public static HttpResolverPolicyException Violation(HttpResolverPolicyViolation violation, Uri url, string message)
    {
        return new HttpResolverPolicyException(violation, url, message);
    }

    /// <summary>Describes <paramref name="url"/> without its user information or query, which may hold credentials.</summary>
    public static string Describe(Uri url)
    {
        return url.IsAbsoluteUri
            ? url.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)
            : "a relative URL";
    }

    private static void EnsureSupportedScheme(Uri url)
    {
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            throw Violation(HttpResolverPolicyViolation.UnsupportedScheme, url, $"Only absolute http and https URLs can be requested, not {(url.IsAbsoluteUri ? url.Scheme + " URLs" : "relative URLs")}.");
    }

    private void EnsureHostAllowed(Uri url)
    {
        if (!allowedHosts!.Any(pattern => pattern.Matches(url)))
            throw Violation(HttpResolverPolicyViolation.HostNotAllowed, url, $"The host of {Describe(url)} is not in the allowed hosts.");
    }

    private static string GetHost(Uri url)
    {
        // Host keeps the brackets of an IPv6 literal and drops its zone. IdnHost converts names to their ASCII form.
        return (url.HostNameType == UriHostNameType.IPv6 ? url.Host : url.IdnHost).TrimEnd('.').ToLowerInvariant();
    }

    private static bool TryGetAddress(Uri url, out IPAddress address)
    {
        address = IPAddress.None;
        return url.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            && IPAddress.TryParse(url.Host.AsSpan().Trim("[]"), out address!);
    }

    // Uri normalizes numeric IPv4 forms such as 2130706433 or 0x7f.0.0.1, but fail closed on any that remain.
    private static bool LooksLikeObfuscatedAddress(string host)
    {
        return host.Length > 0
            && (host.All(c => char.IsAsciiDigit(c) || c == '.')
                || host.Split('.').Any(label => label.StartsWith("0x", StringComparison.OrdinalIgnoreCase)));
    }

    internal static bool IsMetadataOrLinkLocal(Uri url)
    {
        if (TryGetAddress(url, out var address))
            return IsMetadataOrLinkLocal(address);

        return LooksLikeObfuscatedAddress(GetHost(url));
    }

    internal static bool IsNonGlobal(Uri url)
    {
        if (TryGetAddress(url, out var address))
            return IsNonGlobal(address);

        var host = GetHost(url);
        return LooksLikeObfuscatedAddress(host) || host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal);
    }

    private static bool IsMetadataOrLinkLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> bytes = stackalloc byte[4];
            address.TryWriteBytes(bytes, out _);
            return bytes[0] == 169 && bytes[1] == 254;
        }

        return address.IsIPv6LinkLocal || address.Equals(AwsIPv6MetadataAddress);
    }

    private static readonly IPAddress AwsIPv6MetadataAddress = IPAddress.Parse("fd00:ec2::254");

    private static bool IsNonGlobal(IPAddress address)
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
            || (v6[0] & 0xfe) == 0xfc                           // fc00::/7 unique local
            || address.IsIPv6LinkLocal;                         // fe80::/10
    }

    private sealed class HostPattern
    {
        private readonly string? scheme;
        private readonly string? host;
        private readonly int? port;

        private HostPattern(string? scheme, string? host, int? port)
        {
            this.scheme = scheme;
            this.host = host;
            this.port = port;
        }

        public static HostPattern Parse(string pattern)
        {
            ArgumentNullException.ThrowIfNull(pattern, nameof(HttpResolverOptions.AllowedHosts));
            var rest = pattern.Trim().ToLowerInvariant();
            string? scheme = null;
            foreach (var candidate in new[] { Uri.UriSchemeHttps, Uri.UriSchemeHttp })
            {
                if (rest.StartsWith(candidate + "://", StringComparison.Ordinal))
                {
                    scheme = candidate;
                    rest = rest[(candidate.Length + 3)..];
                    break;
                }
            }

            int? port = null;
            int portSeparator = rest.StartsWith('[') ? rest.IndexOf("]:", StringComparison.Ordinal) : rest.LastIndexOf(':');
            if (portSeparator >= 0)
            {
                if (rest[portSeparator] == ']')
                    portSeparator++;
                if (!int.TryParse(rest.AsSpan(portSeparator + 1), out var value) || value is < 0 or > 65535)
                    throw new ArgumentException($"The allowed host pattern '{pattern}' has an invalid port.", nameof(HttpResolverOptions.AllowedHosts));
                port = value;
                rest = rest[..portSeparator];
            }

            if (rest.Contains('/') || (scheme == null && rest.Length == 0))
                throw new ArgumentException($"The allowed host pattern '{pattern}' is not a host, a host and port, or a scheme.", nameof(HttpResolverOptions.AllowedHosts));

            // Match the canonical form Uri uses for IPv6 literals.
            if (rest.StartsWith('[') && rest.EndsWith(']') && IPAddress.TryParse(rest.AsSpan(1, rest.Length - 2), out var address))
                rest = $"[{address}]";

            return new HostPattern(scheme, rest.Length == 0 ? null : rest.TrimEnd('.'), port);
        }

        public bool Matches(Uri url)
        {
            if (scheme != null && url.Scheme != scheme)
                return false;

            if (host == null)
                return port == null || url.Port == port;

            var urlHost = GetHost(url);
            bool hostMatches = host.StartsWith("*.", StringComparison.Ordinal)
                ? urlHost.Length > host.Length - 1 && urlHost.EndsWith(host[1..], StringComparison.Ordinal)
                : urlHost == host;

            return hostMatches && (port == null ? url.IsDefaultPort : url.Port == port);
        }
    }
}