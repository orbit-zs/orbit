using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Versioning;
using VpnZapretTray.Providers.V2rayN;
using VpnZapretTray.Providers.Windows;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class SemanticVersionAndMigrationTests
{
    [Theory]
    [InlineData("v1.7.2", "1.7.2")]
    [InlineData("1.7.2.0", "1.7.2")]
    [InlineData("1.7.2.5", "1.7.2.5")]
    [InlineData("zapret-discord-youtube-1.9.4", "1.9.4")]
    [InlineData("v2.0.0-beta.1", "2.0.0-beta.1")]
    public void SemanticVersion_NormalizesCorrectly(string raw, string expected)
    {
        Assert.Equal(expected, SemanticVersion.Normalize(raw));
    }

    [Theory]
    [InlineData("1.8.0", "1.7.2", true)]
    [InlineData("2.0.0", "2.0.0-rc.1", true)]
    [InlineData("2.0.0-beta.2", "2.0.0-beta.1", true)]
    [InlineData("1.7.2", "1.7.2.0", false)]
    [InlineData("1.7.1", "1.7.2", false)]
    [InlineData("1.10.0", "1.9.9", true)]
    public void SemanticVersion_IsNewer_HandlesSemVerAndWin32Versions(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, SemanticVersion.IsNewer(candidate, current));
    }

    [Fact]
    public void SettingsStore_MigratesLegacySettingsIniToJsonV2()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vzt-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string iniPath = Path.Combine(tempDir, "settings.ini");
            File.WriteAllText(iniPath, """
                # VPN / Запрет — настройки
                ZapretPath=C:\Tools\zapret-1.9.0
                Strategy=general (ALT).bat
                HappPath=C:\Program Files\FlyFrogLLC\Happ\Happ.exe
                AutoConnectHapp=0
                StartMinimized=1
                HideHappWindow=0
                """);

            SettingsStore store = new(tempDir);
            SettingsLoadResult load = store.Load();

            Assert.True(load.MigratedFromLegacyIni);
            Assert.False(load.RecoveredFromCorruption);
            Assert.Equal(AppSettings.CurrentSchemaVersion, load.Settings.SchemaVersion);
            Assert.Equal(@"C:\Tools\zapret-1.9.0", load.Settings.ZapretPath);
            Assert.Equal("general (ALT).bat", load.Settings.Strategy);
            Assert.Equal(@"C:\Program Files\FlyFrogLLC\Happ\Happ.exe", load.Settings.HappPath);
            Assert.False(load.Settings.AutoConnectHapp);
            Assert.True(load.Settings.StartMinimized);
            Assert.False(load.Settings.HideHappWindow);
            Assert.True(load.Settings.FirstRunCompleted);

            Assert.True(File.Exists(store.JsonFilePath));
            Assert.True(File.Exists(iniPath + ".migrated.bak"));
            Assert.False(File.Exists(iniPath));

            // Subsequent load reads JSON directly
            SettingsLoadResult second = store.Load();
            Assert.False(second.MigratedFromLegacyIni);
            Assert.Equal("general (ALT).bat", second.Settings.Strategy);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsStore_RecoversGracefullyFromCorruptJson()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vzt-corrupt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            SettingsStore store = new(tempDir);
            File.WriteAllText(store.JsonFilePath, "{ invalid json :::");

            SettingsLoadResult res = store.Load();
            Assert.True(res.RecoveredFromCorruption);
            Assert.NotNull(res.WarningMessage);
            Assert.Equal(AppSettings.CurrentSchemaVersion, res.Settings.SchemaVersion);
            Assert.NotEmpty(Directory.GetFiles(tempDir, "settings.corrupt.*.json.bak"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void WindowsAutoDetector_DetectsDoubleNestedZapretAndV2rayN()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"vzt-detect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            // Older single-level zapret
            string oldZapret = Path.Combine(tempRoot, "zapret-discord-youtube-1.10.1");
            Directory.CreateDirectory(Path.Combine(oldZapret, "bin"));
            File.WriteAllText(Path.Combine(oldZapret, "service.bat"), "@echo off");
            File.WriteAllText(Path.Combine(oldZapret, "bin", "winws.exe"), "stub");

            // Newer double-nested zapret (e.g. Downloads\zapret-discord-youtube-1.10.3\zapret-discord-youtube-1.10.3)
            string nestedZapret = Path.Combine(tempRoot, "zapret-discord-youtube-1.10.3", "zapret-discord-youtube-1.10.3");
            Directory.CreateDirectory(Path.Combine(nestedZapret, "bin"));
            Directory.CreateDirectory(Path.Combine(nestedZapret, ".service"));
            File.WriteAllText(Path.Combine(nestedZapret, "service.bat"), "@echo off");
            File.WriteAllText(Path.Combine(nestedZapret, "bin", "winws.exe"), "stub");
            File.WriteAllText(Path.Combine(nestedZapret, ".service", "version.txt"), "1.10.3");

            string detectedZapret = WindowsAutoDetector.DetectZapretDirInRoots([tempRoot]);
            Assert.Equal(nestedZapret, detectedZapret);

            // Double-nested v2rayN
            string nestedV2ray = Path.Combine(tempRoot, "v2rayN-7.25.6", "v2rayN-windows-64");
            Directory.CreateDirectory(nestedV2ray);
            string v2Exe = Path.Combine(nestedV2ray, "v2rayN.exe");
            File.WriteAllText(v2Exe, "stub");

            string detectedV2 = WindowsAutoDetector.DetectV2rayNExeInRoots([tempRoot]);
            Assert.Equal(v2Exe, detectedV2);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void SettingsStore_RoundTripsVpnClientKindAndV2rayNPath()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vzt-vpn-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            SettingsStore store = new(tempDir);
            AppSettings settings = new()
            {
                VpnClient = VpnClientKind.V2rayN,
                V2rayNPath = @"C:\Tools\v2rayN\v2rayN.exe",
                V2rayNEnableTun = false
            };
            store.Save(settings);

            SettingsLoadResult loaded = store.Load();
            Assert.Equal(VpnClientKind.V2rayN, loaded.Settings.VpnClient);
            Assert.Equal(@"C:\Tools\v2rayN\v2rayN.exe", loaded.Settings.V2rayNPath);
            Assert.False(loaded.Settings.V2rayNEnableTun);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void V2rayNVpnProvider_EnsureTunEnabledInConfig_EnablesTunWithoutLosingOtherFields()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vzt-tun-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string cfgPath = Path.Combine(tempDir, "guiNConfig.json");
            File.WriteAllText(cfgPath, """
                {
                  "CustomKeepField": "hello",
                  "TunModeItem": {
                    "EnableTun": false,
                    "Mtu": 9000
                  }
                }
                """);

            Assert.False(V2rayNVpnProvider.IsTunFlagEnabledInConfig(cfgPath));
            bool modified = V2rayNVpnProvider.EnsureTunEnabledInConfig(cfgPath);
            Assert.True(modified);
            Assert.True(V2rayNVpnProvider.IsTunFlagEnabledInConfig(cfgPath));

            string updated = File.ReadAllText(cfgPath);
            Assert.Contains("\"CustomKeepField\": \"hello\"", updated, StringComparison.Ordinal);
            Assert.Contains("\"Mtu\": 9000", updated, StringComparison.Ordinal);

            // Second call is a no-op
            Assert.False(V2rayNVpnProvider.EnsureTunEnabledInConfig(cfgPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
