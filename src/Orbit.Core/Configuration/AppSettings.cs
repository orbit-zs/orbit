using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orbit.Core.Abstractions;
using Orbit.Core.Domain;

namespace Orbit.Core.Configuration;

public sealed class AppSettings
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }
    public const int CurrentSchemaVersion = 2;
    public const string DefaultSchemaUri = "https://orbit.local/schemas/settings.schema.json";

    [JsonPropertyName("$schema")]
    public string Schema { get; set; } = DefaultSchemaUri;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string ZapretPath { get; set; } = string.Empty;
    public string Strategy { get; set; } = string.Empty;
    public VpnClientKind VpnClient { get; set; } = VpnClientKind.Auto;
    public string HappPath { get; set; } = string.Empty;
    public string V2rayNPath { get; set; } = string.Empty;
    public string AmneziaVpnPath { get; set; } = string.Empty;
    public string WarpPath { get; set; } = string.Empty;
    public string NekorayPath { get; set; } = string.Empty;
    public string HysteriaPath { get; set; } = string.Empty;
    public bool V2rayNEnableTun { get; set; } = true;

    public bool AutoConnectHapp { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool AnimateOrbitalSphere { get; set; } = true;
    public bool HideHappWindow { get; set; } = true;
    public bool? IncludePrereleaseUpdates { get; set; }
    public bool CheckAppUpdatesAutomatically { get; set; } = true;
    public bool FirstRunCompleted { get; set; }
    public int SetupRevision { get; set; }
    public bool EnableZapretMode { get; set; } = true;
    public bool EnableVpnMode { get; set; } = true;
    public bool EnableHybridMode { get; set; } = true;
    public bool AutoResolveConflicts { get; set; } = true;
    public bool VerifyConnectivityAfterSwitch { get; set; } = true;
    public HybridSettings Hybrid { get; set; } = new();

    public List<string> ConnectivityEndpoints { get; set; } =
    [
        "https://www.youtube.com/generate_204",
        "https://discord.com/api/v10/gateway",
        "https://1.1.1.1/cdn-cgi/trace"
    ];

    public HotkeySettings Hotkeys { get; set; } = new();

    public Dictionary<string, UpdateCacheEntry> UpdateCache { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public AppSettings Clone()
    {
        string json = JsonSerializer.Serialize(this, SettingsStore.JsonOptions);
        return JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.JsonOptions) ?? new AppSettings();
    }
}

public sealed class HotkeySettings
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }
    public bool Enabled { get; set; } = true;
    public string SwitchZapret { get; set; } = "Ctrl+Alt+Z";
    public string SwitchHybrid { get; set; } = "Ctrl+Alt+H";
    public string SwitchVpn { get; set; } = "Ctrl+Alt+V";
    public string SwitchOff { get; set; } = "Ctrl+Alt+X";
    public string ToggleWindow { get; set; } = "Ctrl+Alt+T";
}

public sealed class HybridSettings
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }

    public bool EnableSystemPac { get; set; } = true;
    public bool RouteAiThroughProxy { get; set; } = true;
    public bool RouteSocialThroughProxy { get; set; } = true;
    public bool RouteMediaAndDevThroughProxy { get; set; }
    public bool UseCustomProxyEndpoint { get; set; }
    public string CustomProxyHost { get; set; } = "127.0.0.1";
    public int CustomProxySocksPort { get; set; } = 10808;
    public int? CustomProxyHttpPort { get; set; }
    public List<string> CustomProxyDomains { get; set; } = [];
    public List<string> DirectDomains { get; set; } = ["localhost", "*.ru", "*.su", "*.rf", "*.xn--p1ai"];
    public List<string> ProxyAppExecutables { get; set; } = [];
    public string ProxiFyreExePath { get; set; } = string.Empty;
    public bool EnableTelegramWsProxy { get; set; }
    public string TelegramWsProxyPath { get; set; } = string.Empty;
}

public sealed class UpdateCacheEntry
{
    public string? AssetDigest { get; set; }
    public string? ETag { get; set; }
    public string LatestVersion { get; set; } = string.Empty;
    public string? DownloadUrl { get; set; }
    public string? ChecksumsUrl { get; set; }
    public DateTimeOffset CheckedAtUtc { get; set; }
}

public sealed record SettingsLoadResult(
    AppSettings Settings,
    bool MigratedFromLegacyIni,
    bool RecoveredFromCorruption,
    string? WarningMessage);

public static class LegacyIniMigrator
{
    public static AppSettings ParseIniContent(string iniContent)
    {
        AppSettings settings = new();
        if (string.IsNullOrWhiteSpace(iniContent))
        {
            return settings;
        }

        string[] lines = iniContent.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            int eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            string key = line[..eq].Trim();
            string val = line[(eq + 1)..].Trim();

            if (key.Equals("ZapretPath", StringComparison.OrdinalIgnoreCase))
            {
                settings.ZapretPath = val;
            }
            else if (key.Equals("Strategy", StringComparison.OrdinalIgnoreCase))
            {
                settings.Strategy = val;
            }
            else if (key.Equals("HappPath", StringComparison.OrdinalIgnoreCase))
            {
                settings.HappPath = val;
            }
            else if (key.Equals("V2rayNPath", StringComparison.OrdinalIgnoreCase))
            {
                settings.V2rayNPath = val;
            }
            else if (key.Equals("AutoConnectHapp", StringComparison.OrdinalIgnoreCase))
            {
                settings.AutoConnectHapp = ParseIniBool(val, defaultValue: true);
            }
            else if (key.Equals("StartMinimized", StringComparison.OrdinalIgnoreCase))
            {
                settings.StartMinimized = ParseIniBool(val, defaultValue: false);
            }
            else if (key.Equals("HideHappWindow", StringComparison.OrdinalIgnoreCase))
            {
                settings.HideHappWindow = ParseIniBool(val, defaultValue: true);
            }
        }

        // Existing v1 users already configured paths
        if (!string.IsNullOrWhiteSpace(settings.ZapretPath) || !string.IsNullOrWhiteSpace(settings.HappPath))
        {
            settings.FirstRunCompleted = true;
        }

        return settings;
    }

    private static bool ParseIniBool(string value, bool defaultValue)
    {
        if (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase) || value.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return defaultValue;
    }
}

public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly string _dataDir;
    private readonly IAppLogger? _logger;

    public SettingsStore(string dataDir, IAppLogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);
        _dataDir = dataDir;
        _logger = logger;
    }

    public string DataDir => _dataDir;
    public string JsonFilePath => Path.Combine(_dataDir, "settings.json");
    public string LegacyIniFilePath => Path.Combine(_dataDir, "settings.ini");

    public SettingsLoadResult Load()
    {
        Directory.CreateDirectory(_dataDir);

        try
        {
            string json = File.ReadAllText(JsonFilePath, Encoding.UTF8);
            AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
                ?? throw new JsonException("settings.json must contain a settings object, not null.");
            NormalizeAndUpgrade(loaded);
            return new SettingsLoadResult(loaded, MigratedFromLegacyIni: false, RecoveredFromCorruption: false, WarningMessage: null);
        }
        catch (FileNotFoundException)
        {
            // No JSON profile yet; attempt the legacy migration below.
        }
        catch (JsonException ex)
        {
            string backupPath = Path.Combine(_dataDir,
                $"settings.corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}.{Guid.NewGuid():N}.json.bak");
            // Never overwrite the original unless its exact bytes have been preserved.
            File.Copy(JsonFilePath, backupPath, overwrite: false);
            _logger?.Warn("Settings", $"Corrupted settings.json backed up to {backupPath}: {ex.Message}", ex);
            AppSettings fallback = new();
            Save(fallback);
            return new SettingsLoadResult(fallback, MigratedFromLegacyIni: false, RecoveredFromCorruption: true,
                WarningMessage: $"settings.json was corrupted and reset (backup saved to {Path.GetFileName(backupPath)}).");
        }

        // Automatic migration from legacy v1.x settings.ini
        if (File.Exists(LegacyIniFilePath))
        {
            try
            {
                string iniText = File.ReadAllText(LegacyIniFilePath, Encoding.UTF8);
                AppSettings migrated = LegacyIniMigrator.ParseIniContent(iniText);
                NormalizeAndUpgrade(migrated);
                Save(migrated);

                string migratedBackup = LegacyIniFilePath + ".migrated.bak";
                try
                {
                    File.Move(LegacyIniFilePath, migratedBackup, overwrite: true);
                }
                catch
                {
                    // Keep original if locked
                }

                _logger?.Info("Settings", "Migrated legacy settings.ini to settings.json (schema v2).");
                return new SettingsLoadResult(migrated, MigratedFromLegacyIni: true, RecoveredFromCorruption: false, WarningMessage: null);
            }
            catch (FormatException ex)
            {
                _logger?.Warn("Settings", $"Failed to migrate settings.ini: {ex.Message}", ex);
            }
        }

        AppSettings defaults = new();
        NormalizeAndUpgrade(defaults);
        return new SettingsLoadResult(defaults, MigratedFromLegacyIni: false, RecoveredFromCorruption: false, WarningMessage: null);
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        NormalizeAndUpgrade(settings);
        Directory.CreateDirectory(_dataDir);

        string json = JsonSerializer.Serialize(settings, JsonOptions);
        string tempPath = Path.Combine(_dataDir, $".settings.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, JsonFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Ignore temp cleanup errors
                }
            }
        }
    }

    private static void NormalizeAndUpgrade(AppSettings settings)
    {
        settings.Schema = AppSettings.DefaultSchemaUri;
        settings.SchemaVersion = Math.Max(settings.SchemaVersion, AppSettings.CurrentSchemaVersion);
        settings.ZapretPath ??= string.Empty;
        settings.Strategy ??= string.Empty;
        settings.HappPath ??= string.Empty;
        settings.V2rayNPath ??= string.Empty;
        settings.AmneziaVpnPath ??= string.Empty;
        settings.WarpPath ??= string.Empty;
        settings.NekorayPath ??= string.Empty;
        settings.HysteriaPath ??= string.Empty;
        settings.Hotkeys ??= new HotkeySettings();
        settings.Hotkeys.SwitchZapret ??= string.Empty;
        settings.Hotkeys.SwitchHybrid ??= string.Empty;
        settings.Hotkeys.SwitchVpn ??= string.Empty;
        settings.Hotkeys.SwitchOff ??= string.Empty;
        settings.Hotkeys.ToggleWindow ??= string.Empty;
        settings.Hybrid ??= new HybridSettings();
        settings.Hybrid.CustomProxyHost = string.IsNullOrWhiteSpace(settings.Hybrid.CustomProxyHost) ? "127.0.0.1" : settings.Hybrid.CustomProxyHost.Trim();
        if (settings.Hybrid.CustomProxySocksPort <= 0 || settings.Hybrid.CustomProxySocksPort > 65535)
        {
            settings.Hybrid.CustomProxySocksPort = 10808;
        }
        settings.Hybrid.CustomProxyDomains ??= [];
        settings.Hybrid.DirectDomains ??= ["localhost", "*.ru", "*.su", "*.rf", "*.xn--p1ai"];
        settings.Hybrid.ProxyAppExecutables ??= [];
        settings.Hybrid.CustomProxyDomains.RemoveAll(string.IsNullOrWhiteSpace);
        settings.Hybrid.DirectDomains.RemoveAll(string.IsNullOrWhiteSpace);
        settings.Hybrid.ProxyAppExecutables.RemoveAll(string.IsNullOrWhiteSpace);
        if (settings.Hybrid.CustomProxyHttpPort is <= 0 or > 65535) { settings.Hybrid.CustomProxyHttpPort = null; }
        settings.Hybrid.ProxiFyreExePath ??= string.Empty;
        settings.Hybrid.TelegramWsProxyPath ??= string.Empty;
        settings.UpdateCache ??= new Dictionary<string, UpdateCacheEntry>(StringComparer.OrdinalIgnoreCase);

        if (settings.ConnectivityEndpoints is null || settings.ConnectivityEndpoints.Count == 0)
        {
            settings.ConnectivityEndpoints =
            [
                "https://www.youtube.com/generate_204",
                "https://discord.com/api/v10/gateway",
                "https://1.1.1.1/cdn-cgi/trace"
            ];
        }
    }
}
