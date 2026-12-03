using System.Net;
using System.Net.Sockets;
using System.Text;
using Orbit.Core.Networking;
using Xunit;

namespace Orbit.Tests;

public sealed class LiveSystemProxyTests
{
    [Theory]
    [InlineData("127.0.0.1:10808", "https://github.com/", "http://127.0.0.1:10808/")]
    [InlineData("http=localhost:8080;https=127.0.0.1:10808", "https://github.com/", "http://127.0.0.1:10808/")]
    [InlineData("http=localhost:8080;https=127.0.0.1:10808", "http://github.com/", "http://localhost:8080/")]
    [InlineData("https=[::1]:10808", "https://github.com/", "http://[::1]:10808/")]
    [InlineData("socks5://127.0.0.1:10808", "https://github.com/", "socks5://127.0.0.1:10808/")]
    [InlineData("http=localhost:8080", "https://github.com/", null)]
    [InlineData(null, "https://github.com/", null)]
    [InlineData("", "https://github.com/", null)]
    public void ResolvesCurrentManualOrPacResult(string? server, string url, string? expected)
    {
        LiveSystemProxy proxy = new(_ => new(server, null));
        Uri destination = new(url);
        Assert.False(proxy.IsBypassed(destination));
        Assert.Equal(expected, proxy.GetProxy(destination)?.AbsoluteUri);
    }

    [Theory]
    [InlineData("*.example.test", "https://api.example.test/", true)]
    [InlineData("*.example.test", "https://api.example.test.evil.test/", false)]
    [InlineData("api.example.test", "https://api.example.test/", true)]
    [InlineData("api.example.test", "https://api.example.test.evil.test/", false)]
    [InlineData("api.example.test:8443", "https://api.example.test:8443/", true)]
    [InlineData("api.example.test:8443", "https://api.example.test:9443/", false)]
    [InlineData("<local>", "http://intranet/", true)]
    [InlineData("<local>", "https://github.com/", false)]
    public void PreservesBypassRules(string bypass, string url, bool bypassed)
    {
        LiveSystemProxy proxy = new(_ => new("127.0.0.1:10808", bypass));
        Assert.Equal(bypassed, proxy.GetProxy(new Uri(url)) is null);
    }

    [Fact]
    public void SameProxyObjectTracksOffOnAndPortChanges()
    {
        SystemProxyRoute route = new("127.0.0.1:10808", null);
        LiveSystemProxy proxy = new(_ => route);
        Uri destination = new("https://github.com/");
        Assert.Equal(10808, proxy.GetProxy(destination)!.Port);
        route = new(null, null);
        Assert.Null(proxy.GetProxy(destination));
        route = new("127.0.0.1:20808", null);
        Assert.Equal(20808, proxy.GetProxy(destination)!.Port);
    }

    [Fact]
    public async Task ReusedHttpClientRoutesProxyThenDirectThenNewProxyWithoutRestart()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        int port = ((IPEndPoint)server.LocalEndpoint).Port;
        List<string> requests = [];
        Task serve = Task.Run(async () =>
        {
            for (int i = 0; i < 3; i++)
            {
                using TcpClient peer = await server.AcceptTcpClientAsync(timeout.Token);
                await using NetworkStream stream = peer.GetStream();
                using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
                requests.Add((await reader.ReadLineAsync(timeout.Token))!);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token))) { }
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray(), timeout.Token);
            }
        }, timeout.Token);
        SystemProxyRoute route = new($"127.0.0.1:{port}", null);
        List<string> connections = [];
        using SocketsHttpHandler handler = new()
        {
            Proxy = new LiveSystemProxy(_ => route),
            ConnectCallback = async (context, ct) =>
            {
                connections.Add(context.DnsEndPoint.Host);
                Socket socket = new(SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(IPAddress.Loopback, port, ct); return new NetworkStream(socket, ownsSocket: true); }
                catch { socket.Dispose(); throw; }
            }
        };
        using HttpClient client = new(handler);
        const string url = "http://orbit-origin.invalid/release";
        Assert.Equal("OK", await client.GetStringAsync(url, timeout.Token));
        route = new(null, null);
        Assert.Equal("OK", await client.GetStringAsync(url, timeout.Token));
        route = new($"localhost:{port}", null);
        Assert.Equal("OK", await client.GetStringAsync(url, timeout.Token));
        await serve;
        Assert.Equal(["127.0.0.1", "orbit-origin.invalid", "localhost"], connections);
        Assert.Equal(["GET " + url + " HTTP/1.1", "GET /release HTTP/1.1", "GET " + url + " HTTP/1.1"], requests);
    }
}
