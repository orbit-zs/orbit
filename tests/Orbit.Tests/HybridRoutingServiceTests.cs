using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Providers.Hybrid;
using Xunit;

namespace Orbit.Tests;

public sealed class HybridRoutingServiceTests
{
    private sealed class PacSettings : ISystemPacSettings
    {
        public string? Value { get; set; } = "https://example.test/original.pac";
        public bool RejectWrites { get; set; }
        public string? Read() => Value;
        public void Write(string? value)
        {
            if (RejectWrites) { throw new UnauthorizedAccessException("PAC write rejected"); }
            Value = value;
        }
    }

    private sealed class Proxy : IProxyCapableVpnProvider
    {
        public bool Started { get; private set; }
        public bool FailStart { get; set; }
        public bool FailStop { get; set; }
        public int StopCalls { get; private set; }
        public bool SupportsLocalProxy => true;
        public ProxyEndpointInfo? TryGetLocalProxyEndpoint() => new("127.0.0.1", 10808, 10809, "Test");
        public Task<ProxyEndpointInfo?> StartProxyOnlyAsync(CancellationToken cancellationToken = default)
        {
            Started = true;
            if (FailStart) { throw new IOException("Proxy started partially, then failed"); }
            return Task.FromResult(TryGetLocalProxyEndpoint());
        }
        public Task StopProxyOnlyAsync(CancellationToken cancellationToken = default)
        {
            StopCalls++;
            if (FailStop) { throw new IOException("Proxy could not stop"); }
            Started = false; return Task.CompletedTask;
        }
    }

    private sealed class Logger : IAppLogger
    {
        public event Action<AppLogEntry>? EntryLogged;
        public void Log(AppLogLevel level, string category, string message, Exception? exception = null) =>
            EntryLogged?.Invoke(new AppLogEntry(DateTimeOffset.UtcNow, level, category, message, exception?.ToString()));
        public IReadOnlyList<AppLogEntry> GetRecentEntries() => [];
    }

    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "orbit-hybrid-" + Guid.NewGuid().ToString("N"));
        public AppSettings Settings { get; } = new() { Hybrid = new HybridSettings { EnableSystemPac = true } };
        public PacSettings Pac { get; } = new();
        public Proxy Proxy { get; } = new();
        public HybridRoutingService Service { get; }
        public Fixture() => Service = new(() => Settings, Proxy, Directory, new Logger(), Pac);
        public void Dispose()
        {
            Pac.RejectWrites = false;
            Service.Dispose();
            if (System.IO.Directory.Exists(Directory)) { System.IO.Directory.Delete(Directory, recursive: true); }
        }
    }

    [Fact]
    public async Task HybridServesRealPacAndRestoresExistingProxySettings()
    {
        using Fixture fixture = new();
        await fixture.Service.EnableAsync();
        Assert.True(fixture.Service.IsActive);
        Assert.True(fixture.Proxy.Started);
        Assert.Equal(fixture.Service.ActivePacUrl, fixture.Pac.Value);
        using HttpClient client = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
        string pac = await client.GetStringAsync(fixture.Service.ActivePacUrl);
        Assert.Contains("FindProxyForURL", pac, StringComparison.Ordinal);
        Assert.Contains("chatgpt.com", pac, StringComparison.Ordinal);
        await fixture.Service.DisableAsync();
        Assert.Equal("https://example.test/original.pac", fixture.Pac.Value);
        Assert.False(fixture.Proxy.Started);
        Assert.False(fixture.Service.IsActive);
        Assert.False(File.Exists(Path.Combine(fixture.Directory, "hybrid-pac-backup.json")));
    }

    [Fact]
    public async Task ManualProxyChangeSurvivesHybridShutdown()
    {
        using Fixture fixture = new();
        await fixture.Service.EnableAsync();
        fixture.Pac.Value = "https://example.test/manually-changed.pac";
        await fixture.Service.DisableAsync();
        Assert.Equal("https://example.test/manually-changed.pac", fixture.Pac.Value);
    }

    [Fact]
    public void OpeningAnotherProfileDoesNotClearAnActiveOrbitPac()
    {
        string directory = Path.Combine(Path.GetTempPath(), "orbit-profile-" + Guid.NewGuid().ToString("N"));
        PacSettings pac = new() { Value = "http://127.0.0.1:45678/orbit.pac" };
        using HybridRoutingService service = new(() => new(), new Proxy(), directory, new Logger(), pac);
        Assert.Equal("http://127.0.0.1:45678/orbit.pac", pac.Value);
    }

    [Fact]
    public async Task FailedPacRestoreKeepsBackupAndCanBeRetried()
    {
        using Fixture fixture = new();
        await fixture.Service.EnableAsync();
        fixture.Pac.RejectWrites = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.DisableAsync());
        Assert.True(File.Exists(Path.Combine(fixture.Directory, "hybrid-pac-backup.json")));
        Assert.True(fixture.Proxy.Started);
        fixture.Pac.RejectWrites = false;
        await fixture.Service.DisableAsync();
        Assert.Equal("https://example.test/original.pac", fixture.Pac.Value);
        Assert.False(fixture.Proxy.Started);
    }

    [Fact]
    public async Task PartialProxyStartupIsCleanedUpWhenItThrows()
    {
        using Fixture fixture = new();
        fixture.Proxy.FailStart = true;
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.EnableAsync());
        Assert.False(fixture.Proxy.Started);
        Assert.False(fixture.Service.IsActive);
        Assert.Equal("https://example.test/original.pac", fixture.Pac.Value);
    }

    [Fact]
    public async Task FailedProxyShutdownIsReportedAndRetried()
    {
        using Fixture fixture = new();
        await fixture.Service.EnableAsync();
        fixture.Proxy.FailStop = true;
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.DisableAsync());
        Assert.True(fixture.Proxy.Started);
        fixture.Proxy.FailStop = false;
        await fixture.Service.DisableAsync();
        Assert.Equal(2, fixture.Proxy.StopCalls);
        Assert.False(fixture.Proxy.Started);
    }

    [Fact]
    public async Task FailedStartupAndCleanupRetainBothErrorsAndAllowLaterCleanup()
    {
        using Fixture fixture = new();
        fixture.Proxy.FailStart = true;
        fixture.Proxy.FailStop = true;
        AggregateException failure = await Assert.ThrowsAsync<AggregateException>(() => fixture.Service.EnableAsync());
        Assert.Equal(2, failure.InnerExceptions.Count);
        fixture.Proxy.FailStop = false;
        await fixture.Service.DisableAsync();
        Assert.False(fixture.Proxy.Started);
        Assert.Equal(2, fixture.Proxy.StopCalls);
    }
}
