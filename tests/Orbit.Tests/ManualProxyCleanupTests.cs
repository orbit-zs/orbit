using Orbit.Core.Abstractions;
using Orbit.Providers.V2rayN;
using Orbit.Providers.Windows;
using Xunit;

namespace Orbit.Tests;

public sealed class ManualProxyCleanupTests
{
    private static readonly ProxyEndpointInfo[] Endpoints = [new("127.0.0.1", 10808, 10809, "v2rayN")];

    private sealed class Settings : IManualProxySettings
    {
        public ManualProxyState State { get; set; } = new(true, "127.0.0.1:10808");
        public string Pac { get; } = "https://example.test/original.pac";
        public string Bypass { get; } = "<local>;*.example.test";
        public int Writes { get; private set; }
        public ManualProxyState Read() => State;
        public bool DisableIfUnchanged(ManualProxyState expected)
        {
            if (State != expected) { return false; }
            State = State with { Enabled = false };
            Writes++;
            return true;
        }
    }

    [Theory]
    [InlineData("127.0.0.1:10808")]
    [InlineData("localhost:10808")]
    [InlineData("LOCALHOST.:10809")]
    [InlineData("[::1]:10808")]
    [InlineData("http://127.0.0.1:10809")]
    [InlineData("socks5://127.0.0.1:10808")]
    [InlineData("http=127.0.0.1:10809;https=localhost:10809;socks=127.0.0.1:10808")]
    [InlineData(" http=127.0.0.1:10808 ; https=127.0.0.1:10808; ")]
    public async Task StopsClientThenDisablesOnlyItsManualProxy(string server)
    {
        Settings settings = new() { State = new(true, server) };
        ManualProxyCleanup cleanup = new(settings);
        bool stopped = false;
        await cleanup.RunAsync(Endpoints, _ =>
        {
            Assert.True(settings.State.Enabled);
            Assert.Equal(0, settings.Writes);
            stopped = true;
            return Task.CompletedTask;
        }, CancellationToken.None);
        Assert.True(stopped);
        Assert.False(settings.State.Enabled);
        Assert.Equal(server, settings.State.Server);
        Assert.Equal(1, settings.Writes);
        Assert.Equal("https://example.test/original.pac", settings.Pac);
        Assert.Equal("<local>;*.example.test", settings.Bypass);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(";;;")]
    [InlineData("proxy.example.test:8080")]
    [InlineData("127.0.0.1:7890")]
    [InlineData("127.0.0.2:10808")]
    [InlineData("http=127.0.0.1:10808;https=proxy.example.test:8080")]
    [InlineData("http=127.0.0.1:10808;https=127.0.0.1:7890")]
    [InlineData("unknown=127.0.0.1:10808")]
    [InlineData("http=;https=127.0.0.1:10808")]
    [InlineData("http://user:password@127.0.0.1:10808")]
    [InlineData("http://127.0.0.1:10808/pac")]
    [InlineData("http://127.0.0.1:10808/?proxy")]
    public async Task PreservesUnrelatedOrAmbiguousProxy(string? server)
    {
        Settings settings = new() { State = new(true, server) };
        await new ManualProxyCleanup(settings).RunAsync(Endpoints, _ => Task.CompletedTask, CancellationToken.None);
        Assert.True(settings.State.Enabled);
        Assert.Equal(server, settings.State.Server);
        Assert.Equal(0, settings.Writes);
    }

    [Fact]
    public async Task PreservesProxyChangedWhileClientStops()
    {
        Settings settings = new();
        await new ManualProxyCleanup(settings).RunAsync(Endpoints, _ =>
        {
            settings.State = new(true, "proxy.example.test:3128");
            return Task.CompletedTask;
        }, CancellationToken.None);
        Assert.Equal(new(true, "proxy.example.test:3128"), settings.State);
        Assert.Equal(0, settings.Writes);
    }

    [Fact]
    public async Task DoesNotDisableANewProxyWhenInitiallyDisabled()
    {
        Settings settings = new() { State = new(false, "127.0.0.1:10808") };
        await new ManualProxyCleanup(settings).RunAsync(Endpoints, _ =>
        {
            settings.State = new(true, "127.0.0.1:10808");
            return Task.CompletedTask;
        }, CancellationToken.None);
        Assert.True(settings.State.Enabled);
        Assert.Equal(0, settings.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOrCancelledStopLeavesProxyForRollback(bool cancel)
    {
        Settings settings = new();
        Task Stop(CancellationToken _) => cancel ? Task.FromCanceled(new CancellationToken(true))
            : Task.FromException(new IOException("Client could not stop"));
        await Assert.ThrowsAnyAsync<Exception>(() => new ManualProxyCleanup(settings).RunAsync(Endpoints, Stop, CancellationToken.None));
        Assert.True(settings.State.Enabled);
        Assert.Equal(0, settings.Writes);
    }

    [Theory]
    [InlineData("{\"Inbound\":[{\"LocalPort\":20808}]}")]
    [InlineData("{\"inbound\":[{\"localPort\":20808}]}")]
    public void ReadsCustomPortBeforeClientStops(string config)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, config);
            int port = V2rayNVpnProvider.ReadLocalSocksPortFromConfig(path);
            Assert.Equal(20808, port);
            Assert.True(ManualProxyCleanup.IsOwned("127.0.0.1:20808", [new("127.0.0.1", port, port, "v2rayN")]));
            Assert.False(ManualProxyCleanup.IsOwned("127.0.0.1:10808", [new("127.0.0.1", port, port, "v2rayN")]));
        }
        finally { File.Delete(path); }
    }
}
