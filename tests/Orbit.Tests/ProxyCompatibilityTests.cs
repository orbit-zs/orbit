using System.Text.Json.Nodes;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Hybrid;
using Orbit.Providers.V2rayN;
using Xunit;

namespace Orbit.Tests;

public sealed class ProxyCompatibilityTests
{
    [Theory]
    [InlineData("TunModeItem", "EnableTun", true)]
    [InlineData("TunModeItem", "EnableTun", false)]
    [InlineData("tunModeItem", "enableTun", true)]
    [InlineData("tunModeItem", "enableTun", false)]
    public void TunChangesRespectTheOriginalConfigurationSpelling(string section, string flag, bool original)
    {
        string file = Path.GetTempFileName();
        try
        {
            JsonObject config = new() { [section] = new JsonObject { [flag] = original, ["mtu"] = 9000 }, ["custom"] = "keep" };
            File.WriteAllText(file, config.ToJsonString());
            Assert.Equal(original, V2rayNVpnProvider.IsTunFlagEnabledInConfig(file));
            Assert.True(V2rayNVpnProvider.SetTunEnabledInConfig(file, !original));
            Assert.Equal(!original, V2rayNVpnProvider.IsTunFlagEnabledInConfig(file));
            JsonObject saved = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            Assert.Equal(2, saved.Count);
            Assert.Equal(!original, saved[section]![flag]!.GetValue<bool>());
            Assert.Equal(9000, saved[section]!["mtu"]!.GetValue<int>());
            Assert.Equal("keep", saved["custom"]!.GetValue<string>());
            string bytes = File.ReadAllText(file);
            Assert.False(V2rayNVpnProvider.SetTunEnabledInConfig(file, !original));
            Assert.Equal(bytes, File.ReadAllText(file));
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("tunModeItem", "enableTun", "TunModeItem", "EnableTun")]
    [InlineData("TunModeItem", "EnableTun", "tunModeItem", "enableTun")]
    public void DuplicateLegacyTunSectionsUseTheLastValueAndCanBeDisabled(string firstSection, string firstFlag, string lastSection, string lastFlag)
    {
        string file = Path.GetTempFileName();
        try
        {
            JsonObject config = new()
            {
                [firstSection] = new JsonObject { [firstFlag] = false },
                [lastSection] = new JsonObject { [lastFlag] = true, ["mtu"] = 9000 }
            };
            File.WriteAllText(file, config.ToJsonString());
            Assert.True(V2rayNVpnProvider.IsTunFlagEnabledInConfig(file));
            Assert.True(V2rayNVpnProvider.SetTunEnabledInConfig(file, false));
            Assert.False(V2rayNVpnProvider.IsTunFlagEnabledInConfig(file));
            JsonObject saved = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            Assert.False(saved[lastSection]![lastFlag]!.GetValue<bool>());
            Assert.Equal(9000, saved[lastSection]!["mtu"]!.GetValue<int>());
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("::1")]
    [InlineData("[::1]")]
    public void Ipv6ProxyEndpointsAreBracketedInPacAndProxiFyre(string host)
    {
        ProxyEndpointInfo endpoint = new(host, 10808, 10809, "custom");
        HybridSettings settings = new() { ProxyAppExecutables = ["app.exe"] };
        string pac = HybridDomainCatalog.GeneratePacScript(settings, endpoint);
        Assert.Contains("SOCKS5 [::1]:10808; PROXY [::1]:10809", pac, StringComparison.Ordinal);
        Assert.Contains("[::1]:10808", HybridDomainCatalog.BuildProxiFyreConfigJson(settings, endpoint), StringComparison.Ordinal);
    }
}
