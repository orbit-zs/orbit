using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Orbit.Core.Configuration;
using Orbit.Core.Updates;
using Xunit;

namespace Orbit.Tests;

public sealed class AppUpdateTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
    private const string Name = "ORBIT-Setup-2.1.0-win-x64.exe";
    private const string Prefix = "https://github.com/orbit-zs/orbit/releases/download/v2.1.0/";
    private static ReleaseCheckResult Release(string? digest = null) => new("app-stable", "2.1.0", false, false,
        "https://github.com/orbit-zs/orbit/releases/tag/v2.1.0", Prefix + Name, Name, Prefix + "SHA256SUMS.txt", null, null, digest);

    [Fact]
    public async Task VerifiedInstallerIsStagedWithoutChangingApplicationOrSettings()
    {
        string work = NewWork();
        try
        {
            byte[] binary = "installer payload"u8.ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant();
            using Handler handler = new(request => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                ? new StringContent(hash + "  " + Name) : new ByteArrayContent(binary)
            });
            using SelfUpdater updater = new(handler);
            string settings = Path.Combine(work, "settings.json");
            await File.WriteAllTextAsync(settings, "custom settings");
            SelfUpdateStageResult stage = await updater.DownloadAndStageAsync(Release("sha256:" + hash), work);
            Assert.True(stage.Succeeded, stage.Error);
            Assert.Equal(binary, await File.ReadAllBytesAsync(stage.InstallerPath!));
            Assert.Equal("custom settings", await File.ReadAllTextAsync(settings));
            Assert.Empty(Directory.GetFiles(work, "*.ps1", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(work, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MismatchedPayloadOrApiDigestNeverStagesAnInstaller(bool tamperPayload)
    {
        string work = NewWork();
        try
        {
            byte[] binary = "installer payload"u8.ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant();
            using Handler handler = new(request => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                ? new StringContent((tamperPayload ? new string('0', 64) : hash) + "  " + Name) : new ByteArrayContent(binary)
            });
            using SelfUpdater updater = new(handler);
            SelfUpdateStageResult stage = await updater.DownloadAndStageAsync(Release(tamperPayload ? null : "sha256:" + new string('0', 64)), work);
            Assert.False(stage.Succeeded);
            Assert.Empty(Directory.GetFiles(work, "*.exe", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(work, true); }
    }

    [Theory]
    [InlineData("https://example.com/installer.exe")]
    [InlineData("https://github.com/other/orbit/releases/download/v2.1.0/installer.exe")]
    [InlineData(Prefix + Name + "?redirect=1")]
    [InlineData(Prefix + "../" + Name)]
    public void OnlyExactOfficialInstallerLocationsAreAccepted(string url) =>
        Assert.False(SelfUpdater.IsOfficialInstaller(Release() with { AssetDownloadUrl = url }));

    [Fact]
    public void DuplicateChecksumsAreRejected() => Assert.Throws<InvalidDataException>(() =>
        SelfUpdater.ParseSha256Sums(new string('0', 64) + "  " + Name + "\n" + new string('1', 64) + "  " + Name));

    [Fact]
    public async Task OversizedInstallerIsRejectedWithoutReplacingAnyFiles()
    {
        string work = NewWork();
        try
        {
            using Handler handler = new(request =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                { return new(HttpStatusCode.OK) { Content = new StringContent(new string('0', 64) + "  " + Name) }; }
                ByteArrayContent content = new([]);
                content.Headers.ContentLength = 129L * 1024 * 1024;
                return new(HttpStatusCode.OK) { Content = content };
            });
            using SelfUpdater updater = new(handler);
            SelfUpdateStageResult stage = await updater.DownloadAndStageAsync(Release(), work);
            Assert.False(stage.Succeeded);
            Assert.Empty(Directory.GetFiles(work, "*.exe", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(work, true); }
    }

    [Fact]
    public async Task CancellingDownloadRemovesPartialInstaller()
    {
        string work = NewWork();
        try
        {
            using CancellationTokenSource cancellation = new();
            using Handler handler = new(request =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                { return new(HttpStatusCode.OK) { Content = new StringContent(new string('0', 64) + "  " + Name) }; }
                cancellation.Cancel();
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent("partial"u8.ToArray()) };
            });
            using SelfUpdater updater = new(handler);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.DownloadAndStageAsync(Release(), work, cancellation.Token));
            Assert.Empty(Directory.GetFiles(work, "*.exe", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(work, true); }
    }

    [Fact]
    public async Task ModifiedStagedInstallerIsNeverExecuted()
    {
        string work = NewWork();
        try
        {
            AppUpdatePlan plan = await CreatePlanAsync(work, false);
            await File.WriteAllTextAsync(plan.InstallerPath, "tampered after staging");
            bool executed = false;
            Platform platform = new() { OnInstall = _ => { executed = true; return Task.CompletedTask; } };
            AppUpdateResult result = await AppUpdateCoordinator.RunAsync(plan, platform);
            Assert.False(result.Succeeded);
            Assert.False(executed);
            Assert.False(platform.Relaunched);
            Assert.Equal("old exe", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "ORBIT.exe")));
        }
        finally { Directory.Delete(work, true); }
    }

    [Theory]
    [InlineData(false, "2.1.0")]
    [InlineData(true, "2.2.0-rc.10")]
    public async Task UpdateChannelSelectsCorrectVersionAndX64Installer(bool preview, string expected)
    {
        string[] versions = ["2.2.0-rc.2", "2.1.0", "2.2.0-rc.10"];
        string json = JsonSerializer.Serialize(versions.Select(version => new
        {
            tag_name = "v" + version,
            draft = false,
            prerelease = version.Contains('-', StringComparison.Ordinal),
            assets = new[]
            {
                new { name = $"ORBIT-Setup-{version}-win-arm64.exe", browser_download_url = "https://wrong-architecture.invalid/file" },
                new { name = $"ORBIT-Setup-{version}-win-x64.exe", browser_download_url = $"https://github.com/orbit-zs/orbit/releases/download/v{version}/ORBIT-Setup-{version}-win-x64.exe" },
                new { name = "SHA256SUMS.txt", browser_download_url = $"https://github.com/orbit-zs/orbit/releases/download/v{version}/SHA256SUMS.txt" }
            }
        }));
        using Handler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        using GitHubUpdateService service = new("2.0.0", handler, handler);
        ReleaseCheckResult release = await service.CheckAppSelfUpdateAsync("orbit-zs", "orbit", includePrereleases: preview);
        Assert.Equal(expected, release.LatestVersion);
        Assert.EndsWith("win-x64.exe", release.AssetFileName, StringComparison.Ordinal);
        Assert.True(SelfUpdater.IsOfficialInstaller(release));
    }

    [Fact]
    public void SettingsRoundTripPreservesCustomAndUnknownFields()
    {
        string work = NewWork();
        try
        {
            File.WriteAllText(Path.Combine(work, "settings.json"), """
                {"schemaVersion":2,"zapretPath":"custom-old-core","strategy":"UFANET.bat","futureSetting":{"x":42},
                 "hotkeys":{"enabled":false,"switchZapret":"Ctrl+Shift+Z","futureHotkey":"Alt+G"}}
                """);
            SettingsStore store = new(work);
            var settings = store.Load().Settings;
            settings.CheckAppUpdatesAutomatically = false;
            store.Save(settings);
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(store.JsonFilePath));
            Assert.Equal(42, document.RootElement.GetProperty("futureSetting").GetProperty("x").GetInt32());
            Assert.Equal("Alt+G", document.RootElement.GetProperty("hotkeys").GetProperty("futureHotkey").GetString());
            Assert.Equal("UFANET.bat", store.Load().Settings.Strategy);
            Assert.False(store.Load().Settings.Hotkeys.Enabled);
        }
        finally { Directory.Delete(work, true); }
    }

    private sealed class Platform : IAppUpdatePlatform
    {
        public bool Cancel { get; set; }
        public int Code { get; set; }
        public bool ParentAlive { get; set; } = true;
        public bool Relaunched { get; private set; }
        public Func<AppUpdatePlan, Task>? OnInstall { get; set; }
        public async Task<int> InstallAsync(AppUpdatePlan plan, string logPath, CancellationToken ct)
        {
            if (Cancel) { throw new OperationCanceledException(ct); }
            if (OnInstall is not null) { await OnInstall(plan); }
            return Code;
        }
        public bool IsProcessRunning(int pid) => ParentAlive;
        public void Relaunch(AppUpdatePlan plan) => Relaunched = true;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdatingEitherInstallationPreservesExactSettingsAndCustomFiles(bool portable)
    {
        string work = NewWork();
        try
        {
            AppUpdatePlan plan = await CreatePlanAsync(work, portable);
            byte[] original = await File.ReadAllBytesAsync(Path.Combine(plan.DataDirectory, "settings.json"));
            Platform platform = new() { ParentAlive = false, OnInstall = p => File.WriteAllTextAsync(Path.Combine(p.InstallDirectory, "ORBIT.exe"), "new exe") };
            AppUpdateResult result = await AppUpdateCoordinator.RunAsync(plan, platform);
            Assert.True(result.Succeeded, result.Message);
            Assert.True(platform.Relaunched);
            Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(plan.DataDirectory, "settings.json")));
            Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(result.BackupDirectory!, "settings.json")));
            Assert.Equal("custom strategy", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "custom.bat")));
            Assert.Equal("old exe", await File.ReadAllTextAsync(Path.Combine(result.BackupDirectory!, "ORBIT.exe")));
            var args = AppUpdateCoordinator.InstallerArguments(plan, Path.Combine(work, "log.txt"));
            Assert.Contains(portable ? "/PORTABLEUPDATE=1" : "/PORTABLEUPDATE=0", args);
            Assert.Contains("/TASKS=", args);
            Assert.DoesNotContain(args, argument => argument.Contains("preparezapret", StringComparison.Ordinal));
        }
        finally { Directory.Delete(work, true); }
    }

    [Fact]
    public async Task CancellingUacKeepsOriginalApplicationRunning()
    {
        string work = NewWork();
        try
        {
            AppUpdatePlan plan = await CreatePlanAsync(work, true);
            Platform platform = new() { Cancel = true };
            AppUpdateResult result = await AppUpdateCoordinator.RunAsync(plan, platform);
            Assert.True(result.Cancelled);
            Assert.False(platform.Relaunched);
            Assert.Equal("old exe", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "ORBIT.exe")));
        }
        finally { Directory.Delete(work, true); }
    }

    [Fact]
    public async Task FailedInstallerRelaunchesPreviousApplicationWithoutResettingSettings()
    {
        string work = NewWork();
        try
        {
            AppUpdatePlan plan = await CreatePlanAsync(work, false);
            Platform platform = new() { Code = 1, ParentAlive = false };
            AppUpdateResult result = await AppUpdateCoordinator.RunAsync(plan, platform);
            Assert.False(result.Succeeded);
            Assert.Contains("сохранены или восстановлены", result.Message, StringComparison.Ordinal);
            Assert.True(platform.Relaunched);
            AppUpdateResult? persisted = JsonSerializer.Deserialize<AppUpdateResult>(await File.ReadAllTextAsync(Path.Combine(plan.DataDirectory, "updates", "last-result.json")));
            Assert.Equal(result, persisted);
            Assert.Equal("old exe", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "ORBIT.exe")));
        }
        finally { Directory.Delete(work, true); }
    }

    [Fact]
    public async Task PartialPortableUpdateRestoresBothExecutablesAndLeavesUserFilesIntact()
    {
        string work = NewWork();
        try
        {
            AppUpdatePlan plan = await CreatePlanAsync(work, true);
            string settings = await File.ReadAllTextAsync(Path.Combine(plan.DataDirectory, "settings.json"));
            Platform platform = new()
            {
                Code = 1,
                ParentAlive = false,
                OnInstall = async p =>
                {
                    await File.WriteAllTextAsync(Path.Combine(p.InstallDirectory, "ORBIT.exe"), "broken update");
                    File.Delete(Path.Combine(p.InstallDirectory, "ORBIT.Service.exe"));
                }
            };
            AppUpdateResult result = await AppUpdateCoordinator.RunAsync(plan, platform);
            Assert.False(result.Succeeded);
            Assert.Contains("сохранены или восстановлены", result.Message, StringComparison.Ordinal);
            Assert.True(platform.Relaunched);
            Assert.Equal("old exe", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "ORBIT.exe")));
            Assert.Equal("old service", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "ORBIT.Service.exe")));
            Assert.Equal(settings, await File.ReadAllTextAsync(Path.Combine(plan.DataDirectory, "settings.json")));
            Assert.Equal("custom strategy", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "custom.bat")));
        }
        finally { Directory.Delete(work, true); }
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, false, "2.1.0")]
    [InlineData(HttpStatusCode.TooManyRequests, true, "2.2.0-rc.7")]
    public async Task SelfUpdateFallsBackToReleasesAtomWhenApiRateLimited(HttpStatusCode apiStatus, bool preview, string expected)
    {
        const string atomFeed = """
            <?xml version="1.0" encoding="UTF-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry>
                <id>tag:github.com,2008:Repository/1/v2.2.0-rc.7</id>
                <link rel="alternate" type="text/html" href="https://github.com/orbit-zs/orbit/releases/tag/v2.2.0-rc.7"/>
                <title>ORBIT 2.2 RC 7</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/v2.1.0</id>
                <link rel="alternate" type="text/html" href="https://github.com/orbit-zs/orbit/releases/tag/v2.1.0"/>
                <title>ORBIT 2.1.0</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/v2.2.0-rc.6</id>
                <link rel="alternate" type="text/html" href="https://github.com/orbit-zs/orbit/releases/tag/v2.2.0-rc.6"/>
                <title>ORBIT 2.2 RC 6</title>
              </entry>
            </feed>
            """;

        using Handler handler = new(request =>
        {
            if (request.RequestUri!.AbsoluteUri.EndsWith("/releases.atom", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(atomFeed) };
            }

            return new HttpResponseMessage(apiStatus);
        });

        using GitHubUpdateService service = new("2.0.0", handler, handler);
        ReleaseCheckResult release = await service.CheckAppSelfUpdateAsync("orbit-zs", "orbit", includePrereleases: preview);

        Assert.Null(release.Error);
        Assert.True(release.UsedRateLimitFallback);
        Assert.Equal(expected, release.LatestVersion);
        Assert.True(SelfUpdater.IsOfficialInstaller(release));
        Assert.Equal($"https://github.com/orbit-zs/orbit/releases/download/v{expected}/SHA256SUMS.txt", release.ChecksumsUrl);
    }

    [Fact]
    public async Task SelfUpdateFallsBackToReleasesAtomWhenApiReturnsEmptyArray()
    {
        const string atomFeed = """
            <?xml version="1.0" encoding="UTF-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry>
                <id>tag:github.com,2008:Repository/1/v2.0.0-rc.11</id>
                <link rel="alternate" type="text/html" href="https://github.com/orbit-zs/orbit/releases/tag/v2.0.0-rc.11"/>
                <title>ORBIT 2.0 RC 11</title>
              </entry>
            </feed>
            """;

        using Handler handler = new(request =>
        {
            if (request.RequestUri!.AbsoluteUri.EndsWith("/releases.atom", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(atomFeed) };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        });

        using GitHubUpdateService service = new("2.0.0-rc.10", handler, handler);
        ReleaseCheckResult release = await service.CheckAppSelfUpdateAsync("orbit-zs", "orbit", includePrereleases: true);

        Assert.Null(release.Error);
        Assert.True(release.UsedRateLimitFallback);
        Assert.Equal("2.0.0-rc.11", release.LatestVersion);
        Assert.True(SelfUpdater.IsOfficialInstaller(release));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstallerExceptionOrCancellationAfterPartialWriteRestoresThePreviousFiles(bool cancel)
    {
        string work = NewWork();
        try
        {
            AppUpdatePlan plan = await CreatePlanAsync(work, true);
            Platform platform = new()
            {
                ParentAlive = false,
                OnInstall = async p =>
                {
                    await File.WriteAllTextAsync(Path.Combine(p.InstallDirectory, "ORBIT.exe"), "broken update");
                    File.Delete(Path.Combine(p.InstallDirectory, "ORBIT.Service.exe"));
                    if (cancel) { throw new OperationCanceledException(); }
                    throw new IOException("Installer failed after replacing a file");
                }
            };
            AppUpdateResult result = await AppUpdateCoordinator.RunAsync(plan, platform);
            Assert.False(result.Succeeded);
            Assert.Equal(cancel, result.Cancelled);
            Assert.True(platform.Relaunched);
            Assert.Equal("old exe", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "ORBIT.exe")));
            Assert.Equal("old service", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "ORBIT.Service.exe")));
            Assert.Equal("custom strategy", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, "custom.bat")));
        }
        finally { Directory.Delete(work, true); }
    }

    [Fact]
    public async Task FailedLegacyUpgradeRemovesNewBrokenCanonicalFilesBeforeRelaunch()
    {
        string work = NewWork();
        try
        {
            AppUpdatePlan plan = await CreatePlanAsync(work, true);
            string legacy = Orbit.Core.Branding.LegacyCompatibility.ExecutableName;
            string legacyService = Orbit.Core.Branding.LegacyCompatibility.HelperExecutableName;
            File.Move(Path.Combine(plan.InstallDirectory, "ORBIT.exe"), Path.Combine(plan.InstallDirectory, legacy));
            File.Move(Path.Combine(plan.InstallDirectory, "ORBIT.Service.exe"), Path.Combine(plan.InstallDirectory, legacyService));
            Platform platform = new()
            {
                Code = 1,
                ParentAlive = false,
                OnInstall = p => File.WriteAllTextAsync(Path.Combine(p.InstallDirectory, "ORBIT.exe"), "broken new canonical exe")
            };
            AppUpdateResult result = await AppUpdateCoordinator.RunAsync(plan, platform);
            Assert.False(result.Succeeded);
            Assert.False(File.Exists(Path.Combine(plan.InstallDirectory, "ORBIT.exe")));
            Assert.Equal("old exe", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, legacy)));
            Assert.Equal("old service", await File.ReadAllTextAsync(Path.Combine(plan.InstallDirectory, legacyService)));
            Assert.True(platform.Relaunched);
        }
        finally { Directory.Delete(work, true); }
    }

    [Fact]
    public async Task FailedResultWriteDoesNotPreventTheOtherReportOrRelaunch()
    {
        string work = NewWork();
        try
        {
            AppUpdatePlan plan = await CreatePlanAsync(work, true);
            Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(plan.InstallerPath)!, "update-result.json"));
            Platform platform = new() { ParentAlive = false };
            AppUpdateResult result = await AppUpdateCoordinator.RunAsync(plan, platform);
            Assert.True(result.Succeeded);
            Assert.True(platform.Relaunched);
            Assert.Contains("Не удалось сохранить отчёт", result.Message, StringComparison.Ordinal);
            AppUpdateResult? saved = JsonSerializer.Deserialize<AppUpdateResult>(await File.ReadAllTextAsync(Path.Combine(plan.DataDirectory, "updates", "last-result.json")));
            Assert.Equal(result, saved);
        }
        finally { Directory.Delete(work, true); }
    }

    private static string NewWork()
    {
        string work = Path.Combine(Path.GetTempPath(), "orbit-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        return work;
    }

    private static async Task<AppUpdatePlan> CreatePlanAsync(string work, bool portable)
    {
        string target = Path.Combine(work, "app");
        string data = Path.Combine(work, "data");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(target, "ORBIT.exe"), "old exe");
        await File.WriteAllTextAsync(Path.Combine(target, "ORBIT.Service.exe"), "old service");
        await File.WriteAllTextAsync(Path.Combine(target, "custom.bat"), "custom strategy");
        await File.WriteAllTextAsync(Path.Combine(data, "settings.json"), "{\"zapretPath\":\"old-core\",\"strategy\":\"custom.bat\",\"hotkeys\":{\"Enabled\":false},\"unknownFutureField\":42}");
        string installer = Path.Combine(work, Name);
        await File.WriteAllTextAsync(installer, "installer");
        return new(installer, await SelfUpdater.ComputeFileSha256HexAsync(installer), target, data, 123, portable);
    }
}
