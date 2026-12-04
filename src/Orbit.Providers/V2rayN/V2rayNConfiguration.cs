using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Core.Versioning;
using Orbit.Ipc;
using Orbit.Providers.Windows;

namespace Orbit.Providers.V2rayN;

internal static class V2rayNConfiguration
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    public static int ReadLocalSocksPortFromConfig(string guiConfigPath)
    {
        if (!string.IsNullOrWhiteSpace(guiConfigPath) && File.Exists(guiConfigPath))
        {
            try
            {
                JsonNode? root = JsonNode.Parse(File.ReadAllText(guiConfigPath, Encoding.UTF8));
                JsonArray? inbounds = root?.AsObject().FirstOrDefault(p => p.Key.Equals("Inbound", StringComparison.OrdinalIgnoreCase)).Value as JsonArray;
                if (inbounds is not null && inbounds.Count > 0)
                {
                    int? port = inbounds[0]?.AsObject().FirstOrDefault(p => p.Key.Equals("LocalPort", StringComparison.OrdinalIgnoreCase)).Value?.GetValue<int>();
                    if (port is > 0 and <= 65535)
                    {
                        return port.Value;
                    }
                }
            }
            catch
            {
                // Default v2rayN mixed inbound port
            }
        }

        return 10808;
    }

    public static bool IsTunFlagEnabledInConfig(string guiConfigPath)
    {
        if (string.IsNullOrWhiteSpace(guiConfigPath) || !File.Exists(guiConfigPath))
        {
            return false;
        }

        try
        {
            JsonNode? root = JsonNode.Parse(File.ReadAllText(guiConfigPath, Encoding.UTF8));
            if (root is not JsonObject obj || obj[FindProperty(obj, "TunModeItem")] is not JsonObject tun) { return false; }
            return tun[FindProperty(tun, "EnableTun")]?.GetValue<bool>() == true;
        }
        catch
        {
            return false;
        }
    }

    public static bool EnsureTunEnabledInConfig(string guiConfigPath, IAppLogger? logger = null) =>
        SetTunEnabledInConfig(guiConfigPath, enabled: true, logger);

    public static bool SetTunEnabledInConfig(string guiConfigPath, bool enabled, IAppLogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(guiConfigPath) || !File.Exists(guiConfigPath))
        {
            return false;
        }

        try
        {
            string raw = File.ReadAllText(guiConfigPath, Encoding.UTF8);
            JsonNode? root = JsonNode.Parse(raw);
            if (root is not JsonObject rootObj)
            {
                return false;
            }

            string section = FindProperty(rootObj, "TunModeItem");
            if (rootObj[section] is not JsonObject tunObj)
            {
                tunObj = new JsonObject();
                rootObj[section] = tunObj;
            }

            string flag = FindProperty(tunObj, "EnableTun");
            bool current = tunObj[flag]?.GetValue<bool>() == true;
            if (current == enabled)
            {
                return false;
            }

            tunObj[flag] = enabled;
            string updated = rootObj.ToJsonString(IndentedJsonOptions);
            string temporary = guiConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, updated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(temporary, guiConfigPath, overwrite: true);
            }
            finally { if (File.Exists(temporary)) { File.Delete(temporary); } }
            logger?.Info("v2rayN", $"Updated guiNConfig.json TunModeItem.EnableTun = {enabled.ToString().ToLowerInvariant()}.");
            return true;
        }
        catch (Exception ex)
        {
            logger?.Warn("v2rayN", $"Could not update guiNConfig.json EnableTun: {ex.Message}");
            return false;
        }
    }

    private static string FindProperty(JsonObject obj, string name) =>
        obj.Select(p => p.Key).LastOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;

}
