using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Hybrid;
using Xunit;

namespace Orbit.Tests;

public sealed class SettingsResilienceTests
{
    [Fact]
    public void ReadFailureDoesNotResetAnExistingProfile()
    {
        string work = NewWork();
        try
        {
            SettingsStore store = new(work);
            const string original = "{\"strategy\":\"custom.bat\",\"firstRunCompleted\":true}";
            File.WriteAllText(store.JsonFilePath, original);
            using (FileStream held = new(store.JsonFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Write | FileShare.Delete))
            { Assert.ThrowsAny<IOException>(() => store.Load()); }
            Assert.Equal(original, File.ReadAllText(store.JsonFilePath));
            Assert.Empty(Directory.GetFiles(work, "settings.corrupt.*"));
        }
        finally { Directory.Delete(work, true); }
    }

    [Fact]
    public void NullJsonRootIsBackedUpAndReportedInsteadOfSilentlyReset()
    {
        string work = NewWork();
        try
        {
            SettingsStore store = new(work);
            File.WriteAllText(store.JsonFilePath, "null");
            SettingsLoadResult result = store.Load();
            Assert.True(result.RecoveredFromCorruption);
            Assert.NotNull(result.WarningMessage);
            Assert.Equal("null", File.ReadAllText(Assert.Single(Directory.GetFiles(work, "settings.corrupt.*"))));
        }
        finally { Directory.Delete(work, true); }
    }

    [Fact]
    public void NullShortcutValuesRemainUnassignedAndSafeForTheEditor()
    {
        string work = NewWork();
        try
        {
            SettingsStore store = new(work);
            File.WriteAllText(store.JsonFilePath, """
                {"hotkeys":{"switchZapret":null,"switchHybrid":null,"switchVpn":null,"switchOff":null,"toggleWindow":null}}
                """);
            HotkeySettings keys = store.Load().Settings.Hotkeys;
            Assert.All(new[] { keys.SwitchZapret, keys.SwitchHybrid, keys.SwitchVpn, keys.SwitchOff, keys.ToggleWindow }, key => Assert.Equal("", key));
        }
        finally { Directory.Delete(work, true); }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65536)]
    public void IncompleteHybridListsAndInvalidHttpPortDoNotBreakPacGeneration(int invalidPort)
    {
        string work = NewWork();
        try
        {
            SettingsStore store = new(work);
            File.WriteAllText(store.JsonFilePath, """
                {"hybrid":{"directDomains":[null," ","*.example.test"],"customProxyDomains":[null,"custom.test"],
                "proxyAppExecutables":[null,"app.exe"],"customProxyHttpPort":PORT}}
                """.Replace("PORT", invalidPort.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
            AppSettings settings = store.Load().Settings;
            Assert.Null(settings.Hybrid.CustomProxyHttpPort);
            Assert.Equal(["*.example.test"], settings.Hybrid.DirectDomains);
            Assert.Equal(["custom.test"], settings.Hybrid.CustomProxyDomains);
            string pac = HybridDomainCatalog.GeneratePacScript(settings.Hybrid, new ProxyEndpointInfo("127.0.0.1", 10808, null, "Test"));
            Assert.Contains("custom.test", pac, StringComparison.Ordinal);
            Assert.Contains("app.exe", HybridDomainCatalog.BuildProxiFyreConfigJson(settings.Hybrid, new("127.0.0.1", 10808, null, "Test")), StringComparison.Ordinal);
        }
        finally { Directory.Delete(work, true); }
    }

    private static string NewWork()
    {
        string path = Path.Combine(Path.GetTempPath(), "orbit-settings-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
