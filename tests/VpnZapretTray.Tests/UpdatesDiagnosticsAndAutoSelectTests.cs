using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Diagnostics;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Strategies;
using VpnZapretTray.Core.Updates;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class UpdatesDiagnosticsAndAutoSelectTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public List<HttpRequestMessage> Requests { get; } = [];

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_responder(request));
        }
    }

    [Fact]
    public async Task GitHubUpdateService_UsesETagCache_On304NotModified()
    {
        using StubHttpMessageHandler handler = new(req =>
        {
            Assert.Contains(req.Headers.IfNoneMatch, tag => tag.Tag == "\"etag-123\"");
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        });

        using GitHubUpdateService svc = new("2.0.0", handler, handler);
        UpdateCacheEntry cache = new()
        {
            ETag = "\"etag-123\"",
            LatestVersion = "2.1.0",
            DownloadUrl = "https://github.com/org/repo/releases/download/v2.1.0/app.zip",
            ChecksumsUrl = "https://github.com/org/repo/releases/download/v2.1.0/SHA256SUMS.txt"
        };

        ReleaseCheckResult res = await svc.CheckGitHubReleaseAsync("app", "org", "repo", ".zip", cache);

        Assert.True(res.FromCache);
        Assert.False(res.UsedRateLimitFallback);
        Assert.Equal("2.1.0", res.LatestVersion);
        Assert.Equal(cache.DownloadUrl, res.AssetDownloadUrl);
    }

    [Fact]
    public async Task GitHubUpdateService_FallsBackToWebRedirect_On403RateLimit()
    {
        using StubHttpMessageHandler apiHandler = new(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        using StubHttpMessageHandler redirectHandler = new(_ =>
        {
            HttpResponseMessage resp = new(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("https://github.com/Happ-proxy/happ-desktop/releases/tag/v3.4.5");
            return resp;
        });

        using GitHubUpdateService svc = new("2.0.0", apiHandler, redirectHandler);
        ReleaseCheckResult res = await svc.CheckHappAsync();

        Assert.True(res.UsedRateLimitFallback);
        Assert.Equal("3.4.5", res.LatestVersion);
        Assert.Null(res.Error);
    }

    [Fact]
    public void RollingFileLogger_RotatesFilesAndBoundsRingBuffer()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vzt-log-{Guid.NewGuid():N}");
        try
        {
            RollingFileLogger logger = new(tempDir, "app.log", maxFileSizeBytes: 1024, maxRetainedFiles: 2, ringBufferCapacity: 15);
            for (int i = 0; i < 40; i++)
            {
                logger.Info("Test", $"Log entry #{i} with enough padding text to trigger multiple file rotations cleanly.");
            }

            IReadOnlyList<AppLogEntry> recent = logger.GetRecentEntries();
            Assert.Equal(15, recent.Count);
            Assert.Contains("#39", recent[^1].Message, StringComparison.Ordinal);

            IReadOnlyList<string> files = logger.GetAllLogFilePaths();
            Assert.True(files.Count >= 2 && files.Count <= 3, $"Expected 2..3 rotated files, got {files.Count}");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class BenchDpiProvider : IDpiBypassProvider
    {
        public string? ActiveStrategy { get; private set; }
        public string Name => "Zapret";
        public bool IsConfigured() => true;
        public IReadOnlyList<string> ListStrategies() => ["broken.bat", "slow.bat", "fast.bat"];
        public string? ResolveStrategyPath(string? strategyName) => strategyName;
        public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProviderHealth(true, ActiveStrategy is not null, ActiveStrategy is not null, ServiceRuntimeState.Running, "", ActiveStrategy));

        public Task<StrategyValidationResult> ValidateStrategyAsync(string strategyName, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StrategyValidationResult(
                strategyName,
                strategyName,
                IsValid: strategyName != "broken.bat",
                ParsedArguments: "--wf-tcp=443",
                Errors: strategyName == "broken.bat" ? ["missing file"] : Array.Empty<string>(),
                Warnings: Array.Empty<string>(),
                ReferencedFiles: Array.Empty<string>()));

        public Task EnableAsync(string strategyName, CancellationToken cancellationToken = default)
        {
            ActiveStrategy = strategyName;
            return Task.CompletedTask;
        }

        public Task DisableAsync(CancellationToken cancellationToken = default)
        {
            ActiveStrategy = null;
            return Task.CompletedTask;
        }

        public Task CleanupDriversAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class BenchProbe : IConnectivityProbe
    {
        private readonly BenchDpiProvider _dpi;
        public BenchProbe(BenchDpiProvider dpi) => _dpi = dpi;

        public Task<ConnectivityCheckResult> CheckAsync(IReadOnlyList<string> endpoints, TimeSpan perEndpointTimeout, CancellationToken cancellationToken = default)
        {
            int latency = _dpi.ActiveStrategy == "fast.bat" ? 28 : 240;
            EndpointProbeResult[] results = endpoints
                .Select(e => new EndpointProbeResult(e, true, latency, 200, null))
                .ToArray();
            return Task.FromResult(new ConnectivityCheckResult(DateTimeOffset.UtcNow, results));
        }
    }

    [Fact]
    public async Task StrategyAutoSelector_SkipsInvalidAndPicksFastestWorkingStrategy()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vzt-sel-{Guid.NewGuid():N}");
        try
        {
            RollingFileLogger logger = new(tempDir, "sel.log");
            BenchDpiProvider dpi = new();
            BenchProbe probe = new(dpi);

            StrategyAutoSelector selector = new(dpi, probe, logger);
            StrategyAutoSelectResult res = await selector.SelectBestAsync(
                ["https://www.youtube.com/generate_204", "https://1.1.1.1/cdn-cgi/trace"],
                originalStrategy: "slow.bat",
                stabilizeDelay: TimeSpan.Zero);

            Assert.True(res.FoundWorkingStrategy);
            Assert.Equal("fast.bat", res.BestStrategyName);
            Assert.Equal("fast.bat", dpi.ActiveStrategy);
            Assert.Equal(3, res.Scores.Count);
            Assert.False(res.Scores[0].ValidationPassed);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
