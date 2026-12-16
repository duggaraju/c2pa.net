// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ContentAuthenticity.Tests;

public class HttpResolverTests
{
    private const int Limit = 64;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly Uri Url = new("https://manifests.example/manifest.c2pa");

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, name);

    [Theory]
    [InlineData((long)Limit, Limit)]
    [InlineData(null, Limit)]
    [InlineData(10L, Limit)]
    [InlineData(0L, Limit)]
    [InlineData((long)Limit, 40)]
    [InlineData(null, 0)]
    public void Resolve_ReturnsBodiesWithinTheLimit(long? declaredLength, int length)
    {
        var body = CreateBody(length);
        using var handler = new FakeHandler(_ => Respond(HttpStatusCode.OK, new ChunkedStream(body), declaredLength));
        using var resolver = CreateResolver(handler, new HttpResolverOptions { MaxResponseBytes = Limit });

        var response = resolver.Resolve(Get(Url), CancellationToken.None);

        Assert.Equal(200, response.Status);
        Assert.Equal(body, response.Body);
    }

    [Theory]
    [InlineData(Limit + 1L, Limit + 1L, 0)]
    [InlineData(Limit + 1L, 10L, 0)]
    [InlineData(null, Limit + 1L, Limit + 1)]
    [InlineData(10L, Limit + 1L, Limit + 1)]
    [InlineData(null, long.MaxValue, Limit + 1)]
    public void Resolve_RejectsBodiesOverTheLimitWithoutReadingThemFully(long? declaredLength, long length, int expectedBytesRead)
    {
        var stream = new ChunkedStream(length);
        using var handler = new FakeHandler(_ => Respond(HttpStatusCode.OK, stream, declaredLength));
        using var resolver = CreateResolver(handler, new HttpResolverOptions { MaxResponseBytes = Limit });

        var exception = Assert.Throws<HttpResolverPolicyException>(() => resolver.Resolve(Get(Url), CancellationToken.None));

        Assert.Equal(HttpResolverPolicyViolation.ResponseTooLarge, exception.Violation);
        Assert.Equal(expectedBytesRead, stream.BytesRead);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void OfflineOptions_SendNoRequests()
    {
        using var handler = new FakeHandler(_ => Respond(HttpStatusCode.OK, []));
        using var resolver = CreateResolver(handler, HttpResolverOptions.Offline);

        var exception = Assert.Throws<HttpResolverPolicyException>(() => resolver.Resolve(Get(Url), CancellationToken.None));

        Assert.Equal(HttpResolverPolicyViolation.HostNotAllowed, exception.Violation);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("example.com", "https://example.com/m", true)]
    [InlineData("example.com", "http://example.com/m", true)]
    [InlineData("EXAMPLE.com.", "https://Example.COM/m", true)]
    [InlineData("example.com", "https://example.com:8443/m", false)]
    [InlineData("example.com:8443", "https://example.com:8443/m", true)]
    [InlineData("example.com:8443", "https://example.com/m", false)]
    [InlineData("*.example.com", "https://cdn.example.com/m", true)]
    [InlineData("*.example.com", "https://example.com/m", false)]
    [InlineData("*.example.com", "https://badexample.com/m", false)]
    [InlineData("https://example.com", "http://example.com/m", false)]
    [InlineData("https://", "https://any.example/m", true)]
    [InlineData("https://", "http://any.example/m", false)]
    [InlineData("[0:0::1]:8080", "http://[::1]:8080/m", true)]
    [InlineData("169.254.169.254", "http://169.254.169.254/latest", true)]
    public void AllowedHosts_UseTheNativePatternSyntax(string pattern, string url, bool allowed)
    {
        using var handler = new FakeHandler(_ => Respond(HttpStatusCode.OK, []));
        using var resolver = CreateResolver(handler, new HttpResolverOptions { AllowedHosts = [pattern] });

        var exception = Record.Exception(() => resolver.Resolve(Get(new Uri(url)), CancellationToken.None));

        if (allowed)
        {
            Assert.Null(exception);
            Assert.Single(handler.Requests);
        }
        else
        {
            Assert.Equal(HttpResolverPolicyViolation.HostNotAllowed, Assert.IsType<HttpResolverPolicyException>(exception).Violation);
            Assert.Empty(handler.Requests);
        }
    }

    [Theory]
    [InlineData("example.com:port")]
    [InlineData("example.com/path")]
    [InlineData("")]
    public void AllowedHosts_RejectInvalidPatterns(string pattern)
    {
        Assert.Throws<ArgumentException>(() => new HttpResolver(new HttpResolverOptions { AllowedHosts = [pattern] }));
    }

    [Theory]
    [InlineData("http://169.254.169.254/latest/meta-data", false)]
    [InlineData("http://2852039166/latest/meta-data", false)]
    [InlineData("http://[::ffff:169.254.169.254]/", false)]
    [InlineData("http://[fe80::1%25eth0]/", false)]
    [InlineData("http://[fd00:ec2::254]/", false)]
    [InlineData("http://127.0.0.1/", true)]
    [InlineData("http://10.0.0.1/", true)]
    public void DefaultOptions_BlockLinkLocalAndMetadataHosts(string url, bool allowed)
    {
        using var handler = new FakeHandler(_ => Respond(HttpStatusCode.OK, []));
        using var resolver = CreateResolver(handler);

        var exception = Record.Exception(() => resolver.Resolve(Get(new Uri(url)), CancellationToken.None));

        Assert.Equal(allowed, exception == null);
        Assert.Equal(allowed ? 1 : 0, handler.Requests.Count);
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/manifest")]
    public void Resolve_RejectsNonHttpUrls(string url)
    {
        using var handler = new FakeHandler(_ => Respond(HttpStatusCode.OK, []));
        using var resolver = CreateResolver(handler);

        var exception = Assert.Throws<HttpResolverPolicyException>(() => resolver.Resolve(Get(new Uri(url)), CancellationToken.None));

        Assert.Equal(HttpResolverPolicyViolation.UnsupportedScheme, exception.Violation);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Redirects_PreserveTheRequestAndDropCredentials()
    {
        using var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath == "/start"
            ? Redirect(HttpStatusCode.TemporaryRedirect, "/next")
            : Respond(HttpStatusCode.OK, "ok"u8.ToArray()));
        using var resolver = CreateResolver(handler);

        var response = resolver.Resolve(new HttpResolverRequest
        {
            Url = new Uri("https://manifests.example/start"),
            Method = "POST",
            Headers = new Dictionary<string, string>
            {
                ["Authorization"] = "Bearer secret",
                ["Cookie"] = "session=secret",
                ["X-Request"] = "kept",
                ["Content-Type"] = "application/ocsp-request",
            },
            Body = "payload"u8.ToArray(),
        }, CancellationToken.None);

        Assert.Equal("ok"u8.ToArray(), response.Body);
        Assert.Collection(
            handler.Requests,
            first => Assert.True(first.Headers.ContainsKey("Authorization")),
            second =>
            {
                Assert.Equal(new Uri("https://manifests.example/next"), second.Url);
                Assert.Equal("POST", second.Method);
                Assert.Equal("payload"u8.ToArray(), second.Body);
                Assert.Equal("kept", second.Headers["X-Request"]);
                Assert.Equal("application/ocsp-request", second.Headers["Content-Type"]);
                Assert.DoesNotContain("Authorization", second.Headers.Keys);
                Assert.DoesNotContain("Cookie", second.Headers.Keys);
            });
    }

    [Theory]
    [InlineData("http://127.0.0.1/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://localhost/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://cdn.localhost./manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://10.1.2.3/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://172.16.0.1/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://192.168.0.1/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://100.64.0.1/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://169.254.169.254/latest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://[::1]/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://[fc00::1]/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://0x7f.0.0.1/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("http://[::ffff:127.0.0.1]/manifest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("//169.254.169.254/latest", HttpResolverPolicyViolation.RedirectTargetNotAllowed)]
    [InlineData("file:///etc/passwd", HttpResolverPolicyViolation.UnsupportedScheme)]
    [InlineData("https://other.example/manifest", HttpResolverPolicyViolation.HostNotAllowed)]
    public void Redirects_RejectInternalAndDisallowedTargets(string location, HttpResolverPolicyViolation violation)
    {
        using var handler = new FakeHandler(_ => Redirect(HttpStatusCode.Found, location));
        using var resolver = CreateResolver(handler, new HttpResolverOptions
        {
            AllowedHosts = violation == HttpResolverPolicyViolation.HostNotAllowed ? ["manifests.example"] : null,
        });

        var exception = Assert.Throws<HttpResolverPolicyException>(() => resolver.Resolve(Get(Url), CancellationToken.None));

        Assert.Equal(violation, exception.Violation);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Redirects_RejectInternalTargetsEvenWhenAllowed()
    {
        using var handler = new FakeHandler(_ => Redirect(HttpStatusCode.Found, "http://127.0.0.1/manifest"));
        using var resolver = CreateResolver(handler, new HttpResolverOptions { AllowedHosts = ["manifests.example", "127.0.0.1"] });

        var exception = Assert.Throws<HttpResolverPolicyException>(() => resolver.Resolve(Get(Url), CancellationToken.None));

        Assert.Equal(HttpResolverPolicyViolation.RedirectTargetNotAllowed, exception.Violation);
    }

    [Fact]
    public void Redirects_CanBeDisabled()
    {
        using var handler = new FakeHandler(_ => Redirect(HttpStatusCode.MovedPermanently, "https://manifests.example/moved"));
        using var resolver = CreateResolver(handler, new HttpResolverOptions { AllowRedirects = false });

        var exception = Assert.Throws<HttpResolverPolicyException>(() => resolver.Resolve(Get(Url), CancellationToken.None));

        Assert.Equal(HttpResolverPolicyViolation.RedirectNotAllowed, exception.Violation);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Redirects_StopAfterTheMaximum()
    {
        int hops = 0;
        using var handler = new FakeHandler(_ => Redirect(HttpStatusCode.Found, $"/hop{++hops}"));
        using var resolver = CreateResolver(handler);

        var exception = Assert.Throws<HttpResolverPolicyException>(() => resolver.Resolve(Get(Url), CancellationToken.None));

        Assert.Equal(HttpResolverPolicyViolation.TooManyRedirects, exception.Violation);
        Assert.Equal(HttpResolverOptions.MaxRedirects + 1, handler.Requests.Count);
    }

    [Fact]
    public void Timeouts_AreDistinctFromCancellation()
    {
        using var handler = new FakeHandler((_, token) =>
        {
            token.WaitHandle.WaitOne(Timeout);
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The request token wasn't canceled.");
        });

        using (var resolver = CreateResolver(handler, new HttpResolverOptions { RequestTimeout = TimeSpan.FromMilliseconds(100) }))
        {
            var exception = Assert.Throws<TimeoutException>(() => resolver.Resolve(Get(Url), CancellationToken.None));
            Assert.IsAssignableFrom<OperationCanceledException>(exception.InnerException);
        }

        using (var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromMilliseconds(100) })
        using (var resolver = new HttpResolver(client, new HttpResolverOptions { RequestTimeout = System.Threading.Timeout.InfiniteTimeSpan }))
        {
            Assert.Throws<TimeoutException>(() => resolver.Resolve(Get(Url), CancellationToken.None));
        }

        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        using (var resolver = CreateResolver(handler))
        {
            var exception = Assert.Throws<OperationCanceledException>(() => resolver.Resolve(Get(Url), cts.Token));
            Assert.Equal(cts.Token, exception.CancellationToken);
        }
    }

    [Fact]
    public async Task StalledBodies_TimeOutOrCancel()
    {
        using var server = new LoopbackServer("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\n0123456789");

        using (var resolver = new HttpResolver(new HttpResolverOptions { RequestTimeout = TimeSpan.FromMilliseconds(200) }))
        {
            var resolve = Task.Run(() => resolver.Resolve(Get(server.Url), CancellationToken.None));
            Assert.Same(resolve, await Task.WhenAny(resolve, Task.Delay(Timeout)));
            var exception = await Assert.ThrowsAsync<TimeoutException>(() => resolve);
            Assert.NotNull(exception.InnerException);
        }

        using (var resolver = new HttpResolver(new HttpResolverOptions { RequestTimeout = System.Threading.Timeout.InfiniteTimeSpan }))
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
        {
            var resolve = Task.Run(() => resolver.Resolve(Get(server.Url), cts.Token));
            Assert.Same(resolve, await Task.WhenAny(resolve, Task.Delay(Timeout)));
            var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => resolve);
            Assert.Equal(cts.Token, exception.CancellationToken);
        }

        Assert.Equal(2, server.Requests);
    }

    [Fact]
    public void OwnedClient_LetsTheResolverValidateRedirects()
    {
        using var server = new LoopbackServer("HTTP/1.1 302 Found\r\nLocation: /next\r\nContent-Length: 0\r\n\r\n");
        using var resolver = new HttpResolver();

        var exception = Assert.Throws<HttpResolverPolicyException>(() => resolver.Resolve(Get(server.Url), CancellationToken.None));

        Assert.Equal(HttpResolverPolicyViolation.RedirectTargetNotAllowed, exception.Violation);
        Assert.Equal(new Uri(server.Url, "/next"), exception.Url);
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public void Dispose_LeavesCallerClientsUsable()
    {
        using var handler = new FakeHandler(_ => Respond(HttpStatusCode.OK, "ok"u8.ToArray()));
        using var client = new HttpClient(handler);
        var resolver = new HttpResolver(client);
        resolver.Resolve(Get(Url), CancellationToken.None);

        resolver.Dispose();

        Assert.Throws<ObjectDisposedException>(() => resolver.Resolve(Get(Url), CancellationToken.None));
        using var response = client.Send(new HttpRequestMessage(HttpMethod.Get, Url));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(handler.Disposed);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public void Reader_FetchesRemoteManifestsWithinThePolicy()
    {
        var manifest = File.ReadAllBytes(Fixture("cloud_manifest.c2pa"));
        using var handler = new FakeHandler(_ => Respond(HttpStatusCode.OK, manifest));

        using (var context = CreateContext(handler, new HttpResolverOptions { AllowedHosts = ["cai-manifests.adobe.com"] }))
        using (var reader = new Reader(context).WithFile(Fixture("cloud.jpg")))
        {
            Assert.False(reader.IsEmbedded);
            Assert.NotEmpty(reader.Store.Manifests!);
            Assert.Equal("cai-manifests.adobe.com", Assert.Single(handler.Requests).Url.Host);
        }

        foreach (var (options, violation) in new[]
        {
            (new HttpResolverOptions { MaxResponseBytes = manifest.Length - 1 }, HttpResolverPolicyViolation.ResponseTooLarge),
            (HttpResolverOptions.Offline, HttpResolverPolicyViolation.HostNotAllowed),
        })
        {
            using var context = CreateContext(handler, options);
            using var reader = new Reader(context);

            var exception = Assert.Throws<C2paException>(() => reader.WithFile(Fixture("cloud.jpg")));

            Assert.Equal(violation, Assert.IsType<HttpResolverPolicyException>(exception.InnerException).Violation);
        }

        Assert.Equal(2, handler.Requests.Count);
    }

    private static Context CreateContext(FakeHandler handler, HttpResolverOptions options)
    {
        using var builder = new ContextBuilder();
        builder.SetHttpResolver(new HttpResolver(new HttpClient(handler, disposeHandler: false), options));
        return builder.Build();
    }

    private static HttpResolver CreateResolver(FakeHandler handler, HttpResolverOptions? options = null)
    {
        return new HttpResolver(new HttpClient(handler, disposeHandler: false), options);
    }

    private static HttpResolverRequest Get(Uri url) => new() { Url = url, Method = "GET" };

    private static byte[] CreateBody(int length) => Enumerable.Range(0, length).Select(i => (byte)i).ToArray();

    private static HttpResponseMessage Respond(HttpStatusCode status, byte[] body)
    {
        return new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
    }

    private static HttpResponseMessage Respond(HttpStatusCode status, Stream body, long? declaredLength)
    {
        var content = new StreamContent(body);
        content.Headers.ContentLength = declaredLength;
        return new HttpResponseMessage(status) { Content = content };
    }

    private static HttpResponseMessage Redirect(HttpStatusCode status, string location)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private sealed record RecordedRequest(Uri Url, string Method, IReadOnlyDictionary<string, string> Headers, byte[] Body);

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private readonly List<RecordedRequest> requests = [];

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            : this((request, _) => respond(request))
        {
        }

        public IReadOnlyList<RecordedRequest> Requests
        {
            get
            {
                lock (requests)
                    return [.. requests];
            }
        }

        public bool Disposed { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .ToDictionary(header => header.Key, header => string.Join(",", header.Value));
            var body = request.Content?.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult() ?? [];
            lock (requests)
                requests.Add(new RecordedRequest(request.RequestUri!, request.Method.Method, headers, body));
            return respond(request, cancellationToken);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(Send(request, cancellationToken));
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    // A non-seekable body that returns a few bytes per read, so Content-Length is only known when declared.
    private sealed class ChunkedStream(long length) : Stream
    {
        private readonly byte[]? content;
        private long position;

        public ChunkedStream(byte[] content)
            : this(content.Length)
        {
            this.content = content;
        }

        public long BytesRead => position;

        public bool Disposed { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = (int)Math.Min(Math.Min(count, 7), length - position);
            for (int i = 0; i < read; i++)
                buffer[offset + i] = content?[position + i] ?? (byte)(position + i);
            position += read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    // Answers every request with the same response, then holds the connection open until the client closes it.
    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly Task accepting;
        private int requests;

        public LoopbackServer(string response)
        {
            var bytes = Encoding.ASCII.GetBytes(response);
            listener.Start();
            Url = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/manifest");
            accepting = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            var stream = client.GetStream();
                            var request = new byte[4096];
                            await stream.ReadAtLeastAsync(request, 1, throwOnEndOfStream: false, stop.Token);
                            Interlocked.Increment(ref requests);
                            await stream.WriteAsync(bytes, stop.Token);
                            await stream.ReadAtLeastAsync(request, 1, throwOnEndOfStream: false, stop.Token);
                        }
                    });
                }
            });
        }

        public Uri Url { get; }

        public int Requests => Volatile.Read(ref requests);

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            try
            {
                accepting.Wait(Timeout);
            }
            catch (AggregateException)
            {
            }
            stop.Dispose();
        }
    }
}