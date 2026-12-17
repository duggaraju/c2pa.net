// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.
using System.Net;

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
/// interrupt it. Implementations must enforce their own host policy, timeout and response size limit, as the client
/// behind <see cref="HttpResolver()"/> does. Exceptions are best-effort failures: the operation fails, with the
/// exception as the <see cref="Exception.InnerException"/> of its <see cref="C2paException"/>, only when the SDK
/// can't continue without the response.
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
/// Resolves HTTP requests issued by the underlying c2pa library using an <see cref="System.Net.Http.HttpClient"/>.
/// </summary>
/// <remarks>
/// The client is the network policy: its handler decides which hosts and redirects are followed, its
/// <see cref="HttpClient.Timeout"/> bounds each request including its body, and its
/// <see cref="HttpClient.MaxResponseContentBufferSize"/> bounds each response. Failures are the client's own
/// exceptions, such as <see cref="HttpRequestException"/>, or <see cref="TaskCanceledException"/> with a
/// <see cref="TimeoutException"/> inner exception for a timeout.
/// </remarks>
public sealed class HttpResolver : IHttpResolver, IDisposable
{
    private const int DefaultMaxResponseBytes = 10 * 1024 * 1024;
    private const int DefaultMaxRedirects = 10;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient httpClient;
    private readonly bool ownsClient;
    private volatile bool disposed;

    /// <summary>
    /// Creates a new <see cref="HttpResolver"/> with a client that it owns and that matches the native client's
    /// defaults: a 10 second timeout, a 10 MiB response limit and at most 10 redirects. It connects only to public
    /// addresses, checking the addresses a host resolves to on every request and redirect, so loopback, private,
    /// link-local and cloud-metadata endpoints can't be reached. It doesn't use a proxy.
    /// </summary>
    public HttpResolver()
        : this(CreateDefaultClient(NetworkGuard.IsPublic), ownsClient: true)
    {
    }

    /// <summary>
    /// Creates a new <see cref="HttpResolver"/> that sends requests with <paramref name="httpClient"/> exactly as it is
    /// configured. The resolver doesn't dispose the client. Its handler must support synchronous sends, as
    /// <see cref="SocketsHttpHandler"/> does for HTTP/1.1.
    /// </summary>
    /// <param name="httpClient">The client to send requests with.</param>
    public HttpResolver(HttpClient httpClient)
        : this(httpClient, ownsClient: false)
    {
    }

    private HttpResolver(HttpClient httpClient, bool ownsClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        this.httpClient = httpClient;
        this.ownsClient = ownsClient;
    }

    public HttpResolverResponse Resolve(HttpResolverRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(disposed, this);

        // ResponseContentRead buffers the body inside Send, so the client's timeout and buffer limit cover it.
        using var message = BuildRequest(request);
        using var response = httpClient.Send(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
        using var body = new MemoryStream();
        response.Content.CopyTo(body, context: null, cancellationToken);

        return new HttpResolverResponse
        {
            Status = (int)response.StatusCode,
            Body = body.ToArray(),
        };
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        if (ownsClient)
            httpClient.Dispose();
    }

    /// <summary>Creates the default client, connecting only to endpoints that <paramref name="isAllowed"/> accepts.</summary>
    internal static HttpClient CreateDefaultClient(Func<IPEndPoint, bool> isAllowed)
    {
        var handler = new SocketsHttpHandler
        {
            // A proxy would make the connection go to the proxy's address, so the target couldn't be checked.
            UseProxy = false,
            MaxAutomaticRedirections = DefaultMaxRedirects,
            ConnectCallback = (context, cancellationToken) => NetworkGuard.ConnectAsync(context.DnsEndPoint, isAllowed, cancellationToken),
        };

        return new HttpClient(handler)
        {
            Timeout = DefaultTimeout,
            MaxResponseContentBufferSize = DefaultMaxResponseBytes,
        };
    }

    private static HttpRequestMessage BuildRequest(HttpResolverRequest request)
    {
        var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);

        if (request.Body is { Length: > 0 })
            message.Content = new ReadOnlyMemoryContent(request.Body);

        foreach (var (name, value) in request.Headers)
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