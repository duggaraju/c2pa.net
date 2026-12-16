// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.
namespace ContentAuthenticity;

/// <summary>
/// Resolves HTTP requests issued by the underlying c2pa library.
/// </summary>
/// <remarks>
/// <para>
/// Requests are made synchronously on the thread running the operation, such as fetching a remote manifest
/// while reading or a timestamp or OCSP response while signing.
/// </para>
/// <para>
/// A resolver replaces the native HTTP client, so the native network settings don't apply to it and the SDK can't
/// interrupt it. Implementations must enforce their own host policy, timeout and response size limit, as
/// <see cref="HttpResolver"/> does with <see cref="HttpResolverOptions"/>. Exceptions are best-effort failures:
/// the operation fails, with the exception as the <see cref="Exception.InnerException"/> of its
/// <see cref="C2paException"/>, only when the SDK can't continue without the response.
/// </para>
/// </remarks>
public interface IHttpResolver
{
    /// <summary>Sends <paramref name="request"/> and returns its response.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">The cancellation token of the operation that issued the request.</param>
    HttpResolverResponse Resolve(HttpResolverRequest request, CancellationToken cancellationToken);
}

public sealed class HttpResolverRequest
{
    public required Uri Url { get; init; }

    public required string Method { get; init; }

    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    public byte[]? Body { get; init; }
}

public sealed class HttpResolverResponse
{
    public required int Status { get; init; }

    public byte[] Body { get; init; } = [];
}

/// <summary>
/// Resolves HTTP requests issued by the underlying c2pa library using an <see cref="System.Net.Http.HttpClient"/>
/// and the network policy in <see cref="HttpResolverOptions"/>.
/// </summary>
/// <remarks>
/// Policy violations throw <see cref="HttpResolverPolicyException"/>, a request that exceeds
/// <see cref="HttpResolverOptions.RequestTimeout"/> or the client's own timeout throws <see cref="TimeoutException"/>,
/// and a canceled operation throws <see cref="OperationCanceledException"/> carrying the operation's token.
/// </remarks>
public sealed class HttpResolver : IHttpResolver, IDisposable
{
    private const int MinimumBufferSize = 16 * 1024;

    // Credentials must not follow a redirect to another origin. Host is recomputed for the target.
    private static readonly string[] RedirectDroppedHeaders = ["Host", "Authorization", "Cookie", "Proxy-Authorization"];

    private readonly HttpClient httpClient;
    private readonly bool ownsClient;
    private readonly HttpResolverPolicy policy;
    private volatile bool disposed;

    /// <summary>
    /// Creates a new <see cref="HttpResolver"/> with the default <see cref="HttpResolverOptions"/>, using a client that
    /// the resolver owns.
    /// </summary>
    public HttpResolver()
        : this(new HttpResolverOptions())
    {
    }

    /// <summary>
    /// Creates a new <see cref="HttpResolver"/> with <paramref name="options"/>, using a client that the resolver owns
    /// and disposes. The client doesn't follow redirects itself, so the resolver validates each one.
    /// </summary>
    public HttpResolver(HttpResolverOptions options)
    {
        policy = new HttpResolverPolicy(options);
        httpClient = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        ownsClient = true;
    }

    /// <summary>
    /// Creates a new <see cref="HttpResolver"/> using the supplied <see cref="System.Net.Http.HttpClient"/>, which the
    /// resolver doesn't dispose. The client's handler must support synchronous sends, as
    /// <see cref="SocketsHttpHandler"/> does for HTTP/1.1, and its own timeout applies as well as
    /// <see cref="HttpResolverOptions.RequestTimeout"/>.
    /// </summary>
    /// <param name="httpClient">The client to send requests with.</param>
    /// <param name="options">The network policy, or <see langword="null"/> for the defaults.</param>
    public HttpResolver(HttpClient httpClient, HttpResolverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        policy = new HttpResolverPolicy(options ?? new HttpResolverOptions());
        this.httpClient = httpClient;
        ownsClient = false;
    }

    public HttpResolverResponse Resolve(HttpResolverRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(policy.RequestTimeout);
        var token = timeoutSource.Token;
        try
        {
            return Send(request, token);
        }
        catch (Exception ex) when ((ex is OperationCanceledException or HttpRequestException or IOException or ObjectDisposedException)
            && token.IsCancellationRequested)
        {
            // The response is disposed to stop a read when the token is canceled, so a canceled read can fail in several ways.
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException($"The request to {HttpResolverPolicy.Describe(request.Url)} was canceled.", ex, cancellationToken);
            throw new TimeoutException($"The request to {HttpResolverPolicy.Describe(request.Url)} did not complete within {policy.RequestTimeout}.", ex);
        }
        catch (OperationCanceledException ex)
        {
            throw new TimeoutException($"The request to {HttpResolverPolicy.Describe(request.Url)} timed out.", ex);
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        if (ownsClient)
            httpClient.Dispose();
    }

    private HttpResolverResponse Send(HttpResolverRequest request, CancellationToken token)
    {
        var url = request.Url;
        var headers = request.Headers;
        policy.EnsureRequestAllowed(url);

        for (int redirects = 0; ; redirects++)
        {
            using var message = BuildRequest(request.Method, url, headers, request.Body);
            using var response = httpClient.Send(message, HttpCompletionOption.ResponseHeadersRead, token);

            if (GetRedirectTarget(url, response) is { } target)
            {
                policy.EnsureRedirectAllowed(url, target);
                if (redirects == HttpResolverOptions.MaxRedirects)
                    throw HttpResolverPolicy.Violation(HttpResolverPolicyViolation.TooManyRedirects, url, $"The request to {HttpResolverPolicy.Describe(request.Url)} was redirected more than {HttpResolverOptions.MaxRedirects} times.");

                url = target;
                headers = headers
                    .Where(header => !RedirectDroppedHeaders.Contains(header.Key, StringComparer.OrdinalIgnoreCase))
                    .ToDictionary(header => header.Key, header => header.Value);
                continue;
            }

            // A read blocked on the network doesn't observe the token, so disposing the response stops it.
            using var registration = token.Register(static state => ((HttpResponseMessage)state!).Dispose(), response);
            return new HttpResolverResponse
            {
                Status = (int)response.StatusCode,
                Body = ReadBody(response, url, token),
            };
        }
    }

    private static Uri? GetRedirectTarget(Uri url, HttpResponseMessage response)
    {
        int status = (int)response.StatusCode;
        if (status is < 300 or > 399 || response.Headers.Location is not { } location)
            return null;

        return location.IsAbsoluteUri ? location : new Uri(url, location);
    }

    private byte[] ReadBody(HttpResponseMessage response, Uri url, CancellationToken token)
    {
        int limit = policy.MaxResponseBytes;
        long? declared = response.Content.Headers.ContentLength;
        if (declared > limit)
            throw TooLarge(url, limit, $"declares {declared} bytes, more");

        using var stream = response.Content.ReadAsStream(token);

        // Content-Length only sizes the first buffer; the limit is enforced on the bytes actually read.
        var buffer = new byte[declared is long length ? (int)length : Math.Min(MinimumBufferSize, limit)];
        int count = 0;
        while (true)
        {
            if (count == buffer.Length)
            {
                // Probe for more data before growing, so a body that matches its Content-Length is never copied.
                int next = stream.ReadByte();
                if (next < 0)
                    return buffer;
                if (count == limit)
                    throw TooLarge(url, limit, "is longer");

                Array.Resize(ref buffer, (int)Math.Min(Math.Max(buffer.Length * 2L, MinimumBufferSize), limit));
                buffer[count++] = (byte)next;
                continue;
            }

            int read = stream.Read(buffer, count, buffer.Length - count);
            if (read == 0)
                return count == buffer.Length ? buffer : buffer[..count];
            count += read;
        }
    }

    private static HttpResolverPolicyException TooLarge(Uri url, int limit, string detail)
    {
        return HttpResolverPolicy.Violation(
            HttpResolverPolicyViolation.ResponseTooLarge,
            url,
            $"The response from {HttpResolverPolicy.Describe(url)} {detail} than the {limit} byte limit.");
    }

    private static HttpRequestMessage BuildRequest(string method, Uri url, IReadOnlyDictionary<string, string> headers, byte[]? body)
    {
        var message = new HttpRequestMessage(new HttpMethod(method), url);

        if (body is { Length: > 0 })
            message.Content = new ReadOnlyMemoryContent(body);

        foreach (var (name, value) in headers)
        {
            if (!message.Headers.TryAddWithoutValidation(name, value))
            {
                message.Content ??= new ByteArrayContent([]);
                message.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return message;
    }
}

internal sealed unsafe class C2paHttpResolver : IDisposable
{
    private static readonly char[] HeaderLineSeparators = ['\n'];

    private readonly IHttpResolver resolver;
    private GCHandle handle;
    private Bindings.C2paHttpResolver* nativeResolver;

    public C2paHttpResolver(IHttpResolver resolver)
    {
        this.resolver = resolver;
        handle = GCHandle.Alloc(this);
        nativeResolver = C2paBindings.http_resolver_create((void*)(nint)handle, &OnResolve);
        if (nativeResolver == null)
        {
            handle.Free();
            C2pa.CheckError();
        }
    }

    public static implicit operator Bindings.C2paHttpResolver*(C2paHttpResolver resolver)
    {
        return resolver.nativeResolver;
    }

    /// <summary>
    /// Hands the native resolver to a native owner and returns the handle that must
    /// stay allocated for as long as that owner can invoke the callback.
    /// </summary>
    public GCHandle DetachHandle()
    {
        var detachedHandle = handle;
        handle = default;
        nativeResolver = null;
        return detachedHandle;
    }

    public void Dispose()
    {
        if (nativeResolver != null)
        {
            C2paBindings.free(nativeResolver);
            nativeResolver = null;
        }

        if (handle.IsAllocated)
            handle.Free();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnResolve(void* context, C2paHttpRequest* request, C2paHttpResponse* response)
    {
        try
        {
            var handle = GCHandle.FromIntPtr((nint)context);
            if (handle.Target is not C2paHttpResolver self)
                return -1;

            var resolverRequest = BuildRequest(request);
            Operation.ThrowIfCurrentCanceled();
            var resolverResponse = self.resolver.Resolve(resolverRequest, Operation.CurrentToken);

            response->status = resolverResponse.Status;
            response->body_len = (nuint)resolverResponse.Body.Length;
            response->body = AllocateNative(resolverResponse.Body);
            return 0;
        }
        catch (Exception ex)
        {
            // Resolver failures are not fatal: the SDK treats some fetches, such as OCSP, as best effort.
            C2pa.ReportCallbackException(ex, fatal: false);
            response->status = 0;
            response->body = null;
            response->body_len = 0;
            return -1;
        }
    }

    private static HttpResolverRequest BuildRequest(C2paHttpRequest* request)
    {
        string url = Utils.FromCString(request->url, freeResource: false);
        string methodStr = Utils.FromCString(request->method, freeResource: false);
        byte[]? body = null;

        if (request->body != null && request->body_len > 0)
        {
            body = new byte[(int)request->body_len];
            Marshal.Copy((nint)request->body, body, 0, body.Length);
        }

        var headers = new Dictionary<string, string>();

        string headersRaw = request->headers != null
            ? Utils.FromCString(request->headers, freeResource: false)
            : string.Empty;
        if (!string.IsNullOrEmpty(headersRaw))
        {
            foreach (var line in headersRaw.Split(HeaderLineSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0)
                    continue;
                string name = line[..colon].Trim();
                string value = line[(colon + 1)..].Trim();
                if (name.Length == 0)
                    continue;

                headers[name] = value;
            }
        }

        return new HttpResolverRequest
        {
            Url = new Uri(url),
            Method = methodStr,
            Headers = headers,
            Body = body
        };
    }

    private static unsafe byte* AllocateNative(byte[] data)
    {
        if (data.Length == 0)
            return null;

        // Rust will free this with the C `free()`, so use the C runtime allocator.
        byte* ptr = (byte*)NativeMemory.Alloc((nuint)data.Length);
        Marshal.Copy(data, 0, (nint)ptr, data.Length);
        return ptr;
    }
}