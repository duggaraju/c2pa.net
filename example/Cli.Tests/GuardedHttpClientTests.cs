// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using ContentAuthenticity;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Cli.Tests;

public class GuardedHttpClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("203.0.113.7", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fd00:ec2::254", false)]
    [InlineData("fe80::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void IsPublic_ClassifiesAddressesLikeTheNativeResolver(string address, bool isPublic)
    {
        Assert.Equal(isPublic, GuardedHttpClient.IsPublic(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("[::1]")]
    public void Create_RefusesInternalHosts(string host)
    {
        using var server = new LoopbackServer("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok");
        using var client = GuardedHttpClient.Create();
        using var resolver = new HttpResolver(client);

        var exception = Assert.Throws<HttpRequestException>(
            () => resolver.Resolve(Get(new Uri($"http://{host}:{server.Url.Port}/manifest")), CancellationToken.None));

        Assert.Contains("doesn't resolve to an allowed address", exception.Message);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public void Create_ChecksTheAddressOfEveryRedirect()
    {
        using var target = new LoopbackServer("HTTP/1.1 200 OK\r\nContent-Length: 6\r\n\r\nsecret");
        using var redirector = new LoopbackServer($"HTTP/1.1 302 Found\r\nLocation: http://localhost:{target.Url.Port}/\r\nContent-Length: 0\r\n\r\n");
        // The redirector stands in for a public server; the redirect target is only reachable through a name.
        using var client = GuardedHttpClient.Create(endPoint => endPoint.Port == redirector.Url.Port || GuardedHttpClient.IsPublic(endPoint.Address));
        using var resolver = new HttpResolver(client);

        var exception = Assert.Throws<HttpRequestException>(() => resolver.Resolve(Get(redirector.Url), CancellationToken.None));

        Assert.Contains("localhost", exception.Message);
        Assert.Equal(1, redirector.Requests);
        Assert.Equal(0, target.Requests);
    }

    private static HttpResolverRequest Get(Uri url) => new() { Url = url, Method = "GET" };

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