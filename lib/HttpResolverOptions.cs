// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.
namespace ContentAuthenticity;

/// <summary>
/// Network policy enforced by <see cref="HttpResolver"/>.
/// </summary>
/// <remarks>
/// A resolver set with <see cref="ContextBuilder.SetHttpResolver"/> replaces the native HTTP client, so the native
/// <c>core.allowed_network_hosts</c>, <c>core.allow_redirects</c> and <c>core.http_request_timeout_in_ms</c> settings
/// don't apply to it. These options provide the same policy, with the same defaults, for <see cref="HttpResolver"/>.
/// </remarks>
public sealed class HttpResolverOptions
{
    /// <summary>The default <see cref="MaxResponseBytes"/>: 10 MiB, the native remote manifest limit.</summary>
    public const int DefaultMaxResponseBytes = 10 * 1024 * 1024;

    /// <summary>The number of redirects followed before a request fails.</summary>
    public const int MaxRedirects = 10;

    /// <summary>The default <see cref="RequestTimeout"/>: 10 seconds, the native default.</summary>
    public static TimeSpan DefaultRequestTimeout { get; } = TimeSpan.FromSeconds(10);

    /// <summary>Options that allow no hosts, so the resolver never sends a request.</summary>
    public static HttpResolverOptions Offline { get; } = new() { AllowedHosts = [] };

    /// <summary>
    /// The maximum number of response body bytes to accept. A response that declares or sends more fails with
    /// <see cref="HttpResolverPolicyViolation.ResponseTooLarge"/> before more than this many bytes are buffered.
    /// </summary>
    public int MaxResponseBytes { get; init; } = DefaultMaxResponseBytes;

    /// <summary>
    /// The time allowed for a request, including redirects and reading the body, after which it fails with
    /// <see cref="TimeoutException"/>. Use <see cref="Timeout.InfiniteTimeSpan"/> for no limit.
    /// </summary>
    public TimeSpan RequestTimeout { get; init; } = DefaultRequestTimeout;

    /// <summary>
    /// The hosts that requests and redirects may reach, or <see langword="null"/> to allow any host other than
    /// link-local and cloud-metadata addresses. An empty list blocks every request.
    /// </summary>
    /// <remarks>
    /// Patterns use the syntax of the native <c>core.allowed_network_hosts</c> setting: a host such as
    /// <c>example.com</c>, a wildcard such as <c>*.example.com</c> that matches its subdomains, an optional
    /// <c>http://</c> or <c>https://</c> scheme, and an optional port. A pattern without a port matches only the
    /// scheme's default port, and a scheme alone, such as <c>https://</c>, matches any host using that scheme.
    /// </remarks>
    public IReadOnlyList<string>? AllowedHosts { get; init; }

    /// <summary>
    /// Whether redirects are followed. A redirect to a loopback, private, link-local or other internal address is
    /// always rejected, and each target must match <see cref="AllowedHosts"/>.
    /// </summary>
    /// <remarks>
    /// The resolver validates every redirect response it receives. A caller-supplied <see cref="HttpClient"/> whose
    /// handler follows redirects itself, as <see cref="HttpClientHandler"/> and <see cref="SocketsHttpHandler"/> do by
    /// default, never returns them, so set <c>AllowAutoRedirect</c> to <see langword="false"/> on its handler to apply
    /// this policy.
    /// </remarks>
    public bool AllowRedirects { get; init; } = true;
}

/// <summary>
/// The rule that a request rejected with <see cref="HttpResolverPolicyException"/> broke.
/// </summary>
public enum HttpResolverPolicyViolation
{
    /// <summary>The URL isn't an absolute <c>http</c> or <c>https</c> URL.</summary>
    UnsupportedScheme,

    /// <summary>The host doesn't match <see cref="HttpResolverOptions.AllowedHosts"/>, or is a link-local or cloud-metadata address.</summary>
    HostNotAllowed,

    /// <summary>The server redirected the request and <see cref="HttpResolverOptions.AllowRedirects"/> is <see langword="false"/>.</summary>
    RedirectNotAllowed,

    /// <summary>The server redirected the request to a loopback, private, link-local or other internal address.</summary>
    RedirectTargetNotAllowed,

    /// <summary>The server redirected the request more than <see cref="HttpResolverOptions.MaxRedirects"/> times.</summary>
    TooManyRedirects,

    /// <summary>The response body is larger than <see cref="HttpResolverOptions.MaxResponseBytes"/>.</summary>
    ResponseTooLarge,
}

/// <summary>
/// Thrown by <see cref="HttpResolver"/> when a request or response breaks its <see cref="HttpResolverOptions"/>.
/// </summary>
public sealed class HttpResolverPolicyException : Exception
{
    public HttpResolverPolicyException(HttpResolverPolicyViolation violation, Uri url, string message)
        : base(message)
    {
        Violation = violation;
        Url = url;
    }

    /// <summary>The rule that the request or response broke.</summary>
    public HttpResolverPolicyViolation Violation { get; }

    /// <summary>The URL being requested when the rule was broken.</summary>
    public Uri Url { get; }
}