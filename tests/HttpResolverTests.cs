// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ContentAuthenticity.Tests;

public class HttpResolverTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly Uri Url = new("https://manifests.example/manifest.c2pa");

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, name);

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.0.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("203.0.113.7", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::1", true)]
    [InlineData("::", true)]
    [InlineData("fc00::1", true)]
    [InlineData("fd00:ec2::254", true)]
    [InlineData("fe80::1", true)]
    [InlineData("ff02::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("2606:4700:4700::1111", false)]
    public void IsNonGlobal_ClassifiesAddressesLikeTheNativeResolver(string address, bool nonGlobal)
    {
        Assert.Equal(nonGlobal, NetworkGuard.IsNonGlobal(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("[::1]")]
    public void DefaultResolver_RefusesInternalHosts(string host)
    {
        using var server = new LoopbackServer("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok");
        using var resolver = new HttpResolver();

        var exception = Assert.Throws<HttpRequestException>(
            () => resolver.Resolve(Get(new Uri($"http://{host}:{server.Url.Port}/manifest")), CancellationToken.None));

        Assert.Contains("doesn't resolve to a public address", exception.Message);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public void DefaultClient_ChecksTheAddressOfEveryRedirect()
    {
        using var target = new LoopbackServer("HTTP/1.1 200 OK\r\nContent-Length: 6\r\n\r\nsecret");
        using var redirector = new LoopbackServer($"HTTP/1.1 302 Found\r\nLocation: http://localhost:{target.Url.Port}/\r\nContent-Length: 0\r\n\r\n");
        // The redirector stands in for a public server; the redirect target is only reachable through a name.
        using var client = HttpResolver.CreateDefaultClient(endPoint => endPoint.Port == redirector.Url.Port || NetworkGuard.IsPublic(endPoint));
        using var resolver = new HttpResolver(client);

        var exception = Assert.Throws<HttpRequestException>(() => resolver.Resolve(Get(redirector.Url), CancellationToken.None));

        Assert.Contains("localhost", exception.Message);
        Assert.Equal(1, redirector.Requests);
        Assert.Equal(0, target.Requests);
    }

    [Fact]
    public async Task Resolve_CancelsAStalledBodyWithTheOperationToken()
    {
        using var server = new LoopbackServer("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\n0123456789");
        using var client = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        using var resolver = new HttpResolver(client);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var resolve = Task.Run(() => resolver.Resolve(Get(server.Url), cts.Token));

        Assert.Same(resolve, await Task.WhenAny(resolve, Task.Delay(Timeout)));
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resolve);
        Assert.Equal(cts.Token, exception.CancellationToken);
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
    public void Reader_FetchesRemoteManifestsWithinTheClientLimit()
    {
        var manifest = File.ReadAllBytes(Fixture("cloud_manifest.c2pa"));
        using var handler = new FakeHandler(_ => Respond(HttpStatusCode.OK, manifest));

        using (var context = CreateContext(handler, maxResponseBytes: manifest.Length))
        using (var reader = new Reader(context).WithFile(Fixture("cloud.jpg")))
        {
            Assert.False(reader.IsEmbedded);
            Assert.NotEmpty(reader.Store.Manifests!);
            Assert.Equal("cai-manifests.adobe.com", Assert.Single(handler.Requests).Url.Host);
        }

        using (var context = CreateContext(handler, maxResponseBytes: manifest.Length - 1))
        using (var reader = new Reader(context))
        {
            var exception = Assert.Throws<C2paException>(() => reader.WithFile(Fixture("cloud.jpg")));
            Assert.IsType<HttpRequestException>(exception.InnerException);
        }

        Assert.Equal(2, handler.Requests.Count);
    }

    private static Context CreateContext(FakeHandler handler, int maxResponseBytes)
    {
        using var builder = new ContextBuilder();
        builder.SetHttpResolver(new HttpResolver(new HttpClient(handler, disposeHandler: false) { MaxResponseContentBufferSize = maxResponseBytes }));
        return builder.Build();
    }

    private static HttpResolverRequest Get(Uri url) => new() { Url = url, Method = "GET" };

    private static HttpResponseMessage Respond(HttpStatusCode status, byte[] body)
    {
        return new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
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