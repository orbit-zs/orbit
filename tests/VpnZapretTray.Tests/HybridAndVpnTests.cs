using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Diagnostics;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Hybrid;
using VpnZapretTray.Providers.Vpn;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class HybridAndVpnTests
{
    [Fact]
    public void HybridDomainCatalog_GeneratesPacWithSelectedPresetsAndCustomDomains()
    {
        HybridSettings settings = new()
        {
            RouteAiThroughProxy = true,
            RouteSocialThroughProxy = false,
            RouteMediaAndDevThroughProxy = false,
            CustomProxyDomains = ["https://example.org/path", "*.myservice.io"],
            DirectDomains = ["localhost", "*.ru"]
        };
        ProxyEndpointInfo endpoint = new("127.0.0.1", 10808, 10809, "v2rayN");

        IReadOnlyList<string> effective = HybridDomainCatalog.BuildEffectiveProxyDomains(settings);
        Assert.Contains("chatgpt.com", effective);
        Assert.Contains("example.org", effective);
        Assert.Contains("myservice.io", effective);
        Assert.DoesNotContain("instagram.com", effective);

        string pac = HybridDomainCatalog.GeneratePacScript(settings, endpoint);
        Assert.Contains("function FindProxyForURL(url, host)", pac, StringComparison.Ordinal);
        Assert.Contains("SOCKS5 127.0.0.1:10808; PROXY 127.0.0.1:10809; DIRECT", pac, StringComparison.Ordinal);
        Assert.Contains("\"chatgpt.com\"", pac, StringComparison.Ordinal);
        Assert.Contains("\"*.ru\"", pac, StringComparison.Ordinal);
    }

    [Fact]
    public void HybridDomainCatalog_BuildsProxiFyreConfigJson()
    {
        HybridSettings settings = new()
        {
            ProxyAppExecutables = ["discord.exe", "Discord.exe", "chrome.exe"]
        };
        ProxyEndpointInfo endpoint = new("127.0.0.1", 2080, null, "Nekoray");

        string json = HybridDomainCatalog.BuildProxiFyreConfigJson(settings, endpoint);
        Assert.Contains("127.0.0.1:2080", json, StringComparison.Ordinal);
        Assert.Contains("discord.exe", json, StringComparison.Ordinal);
        Assert.Contains("chrome.exe", json, StringComparison.Ordinal);
        Assert.Contains("UDP", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ServiceCatalogProbe_ComputesDetourVerdicts()
    {
        Assert.Equal(ServiceProbeVerdict.DirectOk, ServiceCatalogProbe.ComputeVerdict(true, null));
        Assert.Equal(ServiceProbeVerdict.NeedsProxy, ServiceCatalogProbe.ComputeVerdict(false, true));
        Assert.Equal(ServiceProbeVerdict.Unavailable, ServiceCatalogProbe.ComputeVerdict(false, false));
        Assert.Equal(ServiceProbeVerdict.Unavailable, ServiceCatalogProbe.ComputeVerdict(false, null));
    }

    [Fact]
    public void HysteriaProvider_ParsesYamlPortsAndServer()
    {
        string tempCfg = Path.Combine(Path.GetTempPath(), $"hy-{Guid.NewGuid():N}.yaml");
        try
        {
            File.WriteAllText(tempCfg, """
                server: edge.example.com:8443
                auth: secret-token
                socks5:
                  listen: 127.0.0.1:1088
                http:
                  listen: 127.0.0.1:1089
                """);

            (int socks, int? http) = HysteriaVpnProvider.ReadLocalPorts(tempCfg);
            (string? host, int port) = HysteriaVpnProvider.ReadRemoteServer(tempCfg);

            Assert.Equal(1088, socks);
            Assert.Equal(1089, http);
            Assert.Equal("edge.example.com", host);
            Assert.Equal(8443, port);
        }
        finally
        {
            File.Delete(tempCfg);
        }
    }

    [Fact]
    public void SettingsStore_PersistsExpandedVpnClientsAndHybridConfig()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"vzt-cfg-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new(dir);
            AppSettings original = new()
            {
                AnimateOrbitalSphere = false,
                VpnClient = VpnClientKind.Warp,
                AmneziaVpnPath = @"C:\Program Files\AmneziaVPN\AmneziaVPN.exe",
                WarpPath = @"C:\Program Files\Cloudflare\Cloudflare WARP\Cloudflare WARP.exe",
                NekorayPath = @"C:\Tools\nekobox\nekobox.exe",
                HysteriaPath = @"C:\Tools\hysteria\hysteria.exe",
                Hybrid = new HybridSettings
                {
                    RouteAiThroughProxy = true,
                    RouteMediaAndDevThroughProxy = true,
                    UseCustomProxyEndpoint = true,
                    CustomProxySocksPort = 40000,
                    CustomProxyDomains = ["openai.com"],
                    ProxyAppExecutables = ["chrome.exe"]
                }
            };

            Assert.True(new AppSettings().AnimateOrbitalSphere);
            store.Save(original);
            AppSettings reloaded = store.Load().Settings;

            Assert.False(reloaded.AnimateOrbitalSphere);

            Assert.Equal(VpnClientKind.Warp, reloaded.VpnClient);
            Assert.Equal(original.AmneziaVpnPath, reloaded.AmneziaVpnPath);
            Assert.Equal(original.WarpPath, reloaded.WarpPath);
            Assert.Equal(original.NekorayPath, reloaded.NekorayPath);
            Assert.Equal(original.HysteriaPath, reloaded.HysteriaPath);
            Assert.Equal(40000, reloaded.Hybrid.CustomProxySocksPort);
            Assert.Contains("openai.com", reloaded.Hybrid.CustomProxyDomains);
            Assert.Contains("chrome.exe", reloaded.Hybrid.ProxyAppExecutables);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
