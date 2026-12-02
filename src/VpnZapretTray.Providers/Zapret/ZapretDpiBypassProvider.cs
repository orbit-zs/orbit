using System.Globalization;
using System.Text.RegularExpressions;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Strategies;
using VpnZapretTray.Core.Versioning;
using VpnZapretTray.Ipc;

namespace VpnZapretTray.Providers.Zapret;

/// <summary>
/// Thread-safe proxy allowing the UI to dynamically switch between NamedPipeIpcClient (Windows Service)
/// and InProcessPrivilegedClient (Portable Elevated fallback) without reconstructing providers.
/// </summary>
public sealed class SwitchablePrivilegedClient : IPrivilegedClient
{
    private volatile IPrivilegedClient _inner;

    public SwitchablePrivilegedClient(IPrivilegedClient initialClient)
    {
        ArgumentNullException.ThrowIfNull(initialClient);
        _inner = initialClient;
    }

    public IPrivilegedClient Current => _inner;

    public void SwitchTo(IPrivilegedClient next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _inner = next;
    }

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => _inner.IsAvailableAsync(cancellationToken);
    public Task<PingResponsePayload> PingAsync(CancellationToken cancellationToken = default) => _inner.PingAsync(cancellationToken);
    public Task<ZapretStatusPayload> GetZapretStatusAsync(string? zapretDir, CancellationToken cancellationToken = default) => _inner.GetZapretStatusAsync(zapretDir, cancellationToken);
    public Task<StrategyValidationResult> ValidateStrategyAsync(string zapretDir, string strategyFileName, CancellationToken cancellationToken = default) => _inner.ValidateStrategyAsync(zapretDir, strategyFileName, cancellationToken);
    public Task EnableZapretAsync(string zapretDir, string strategyFileName, CancellationToken cancellationToken = default) => _inner.EnableZapretAsync(zapretDir, strategyFileName, cancellationToken);
    public Task DisableZapretAsync(CancellationToken cancellationToken = default) => _inner.DisableZapretAsync(cancellationToken);
    public Task CleanupDriversAsync(CancellationToken cancellationToken = default) => _inner.CleanupDriversAsync(cancellationToken);
    public Task EnableTcpTimestampsAsync(CancellationToken cancellationToken = default) => _inner.EnableTcpTimestampsAsync(cancellationToken);
    public Task<ConflictReport> DetectConflictsAsync(OperationMode targetMode, CancellationToken cancellationToken = default) => _inner.DetectConflictsAsync(targetMode, cancellationToken);
    public Task<ServiceDiagnosticsPayload> GetServiceDiagnosticsAsync(CancellationToken cancellationToken = default) => _inner.GetServiceDiagnosticsAsync(cancellationToken);
    public Task StopVpnProcessesAsync(CancellationToken cancellationToken = default) => _inner.StopVpnProcessesAsync(cancellationToken);
}

public sealed partial class ZapretDpiBypassProvider : IDpiBypassProvider
{
    private readonly Func<AppSettings> _settingsAccessor;
    private readonly IPrivilegedClient _privilegedClient;
    private readonly StrategyValidator _localValidator;
    private readonly IAppLogger _logger;

    [GeneratedRegex("[0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NumericTokenRegex();

    [GeneratedRegex(@"LOCAL_VERSION\s*=\s*([0-9][0-9.]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocalVersionRegex();

    public ZapretDpiBypassProvider(
        Func<AppSettings> settingsAccessor,
        IPrivilegedClient privilegedClient,
        IAppLogger logger,
        StrategyValidator? localValidator = null)
    {
        ArgumentNullException.ThrowIfNull(settingsAccessor);
        ArgumentNullException.ThrowIfNull(privilegedClient);
        ArgumentNullException.ThrowIfNull(logger);

        _settingsAccessor = settingsAccessor;
        _privilegedClient = privilegedClient;
        _logger = logger;
        _localValidator = localValidator ?? new StrategyValidator();
    }

    public string Name => "Zapret";

    public string? ResolveDirectory()
    {
        string raw = _settingsAccessor().ZapretPath;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string p = raw.Trim().Trim('"');
        if (Directory.Exists(p))
        {
            string trimmed = p.TrimEnd('\\', '/');
            if (string.Equals(Path.GetFileName(trimmed), "bin", StringComparison.OrdinalIgnoreCase) &&
                (File.Exists(Path.Combine(trimmed, ZapretEngineLocator.PrimaryV2Executable)) ||
                 File.Exists(Path.Combine(trimmed, ZapretEngineLocator.PrimaryV1Executable))))
            {
                return Path.GetDirectoryName(trimmed);
            }

            return trimmed;
        }

        if (File.Exists(p))
        {
            string name = Path.GetFileName(p);
            string? dir = Path.GetDirectoryName(p);
            if (dir is not null &&
                (name.Equals(ZapretEngineLocator.PrimaryV2Executable, StringComparison.OrdinalIgnoreCase) ||
                 name.Equals(ZapretEngineLocator.PrimaryV1Executable, StringComparison.OrdinalIgnoreCase)))
            {
                dir = Path.GetDirectoryName(dir);
            }

            return dir?.TrimEnd('\\', '/');
        }

        return p.TrimEnd('\\', '/');
    }

    public string? ServiceBatPath => ResolveDirectory() is string dir ? Path.Combine(dir, "service.bat") : null;
    public string? WinwsPath => ZapretEngineLocator.ResolveEnginePath(ResolveDirectory());

    public bool IsConfigured()
    {
        string? dir = ResolveDirectory();
        return !string.IsNullOrWhiteSpace(dir) &&
               Directory.Exists(dir) &&
               WinwsPath is string winws && File.Exists(winws) &&
               ServiceBatPath is string bat && File.Exists(bat);
    }

    public string GetInstalledVersion()
    {
        string? dir = ResolveDirectory();
        if (string.IsNullOrWhiteSpace(dir))
        {
            return string.Empty;
        }

        try
        {
            string serviceBat = Path.Combine(dir, "service.bat");
            if (File.Exists(serviceBat))
            {
                foreach (string line in File.ReadAllLines(serviceBat))
                {
                    Match m = LocalVersionRegex().Match(line);
                    if (m.Success)
                    {
                        return SemanticVersion.Normalize(m.Groups[1].Value);
                    }
                }
            }
        }
        catch
        {
            // Fallback to directory name
        }

        string dirName = Path.GetFileName(dir.TrimEnd('\\', '/'));
        return SemanticVersion.Normalize(dirName);
    }

    public IReadOnlyList<string> ListStrategies()
    {
        string? dir = ResolveDirectory();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return Array.Empty<string>();
        }

        try
        {
            return Directory.GetFiles(dir, "*.bat")
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n) && !n.StartsWith("service", StringComparison.OrdinalIgnoreCase))
                .Select(n => n!)
                .OrderBy(PadNumbers, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            _logger.Warn("Zapret", $"Failed to list strategies in {dir}: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    public string? ResolveStrategyPath(string? strategyName)
    {
        string? dir = ResolveDirectory();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || string.IsNullOrWhiteSpace(strategyName))
        {
            return null;
        }

        string candidate = strategyName.Trim().Trim('"');
        if (!StrategyValidator.IsSafeStrategyFileName(candidate))
        {
            return null;
        }

        string direct = Path.Combine(dir, candidate);
        if (File.Exists(direct))
        {
            return direct;
        }

        if (!candidate.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            string withExt = Path.Combine(dir, candidate + ".bat");
            if (File.Exists(withExt))
            {
                return withExt;
            }
        }

        string baseName = Path.GetFileNameWithoutExtension(candidate);
        foreach (string f in ListStrategies())
        {
            if (string.Equals(Path.GetFileNameWithoutExtension(f), baseName, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(dir, f);
            }
        }

        return null;
    }

    public string GetDefaultStrategy()
    {
        IReadOnlyList<string> strategies = ListStrategies();
        string? general = strategies.FirstOrDefault(s => s.Equals("general.bat", StringComparison.OrdinalIgnoreCase));
        return general ?? (strategies.Count > 0 ? strategies[0] : string.Empty);
    }

    public async Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        bool configured = IsConfigured();
        try
        {
            ZapretStatusPayload status = await _privilegedClient.GetZapretStatusAsync(ResolveDirectory(), cancellationToken);
            return new ProviderHealth(
                configured,
                status.IsRunning,
                status.IsInstalled && status.IsRunning,
                status.State,
                status.StatusText,
                status.ActiveStrategy);
        }
        catch (Exception ex)
        {
            _logger.Debug("Zapret", $"Privileged status query unavailable: {ex.Message}");
            return new ProviderHealth(
                configured,
                IsRunning: false,
                IsActive: false,
                ServiceRuntimeState.NotInstalled,
                "нет связи со службой",
                ActiveProfile: null);
        }
    }

    public Task<StrategyValidationResult> ValidateStrategyAsync(string strategyName, CancellationToken cancellationToken = default)
    {
        string? dir = ResolveDirectory();
        string? path = ResolveStrategyPath(strategyName);
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(path))
        {
            return Task.FromResult(new StrategyValidationResult(
                strategyName,
                path ?? string.Empty,
                IsValid: false,
                ParsedArguments: null,
                Errors: ["Zapret directory or strategy file not found."],
                Warnings: Array.Empty<string>(),
                ReferencedFiles: Array.Empty<string>()));
        }

        return Task.FromResult(_localValidator.Validate(path, dir));
    }

    public async Task EnableAsync(string strategyName, CancellationToken cancellationToken = default)
    {
        string? dir = ResolveDirectory();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            throw new InvalidOperationException("Папка zapret не найдена. Укажите путь в настройках.");
        }

        string? resolvedPath = ResolveStrategyPath(strategyName);
        if (resolvedPath is null)
        {
            throw new InvalidOperationException($"Стратегия '{strategyName}' не найдена в папке zapret.");
        }

        string fileName = Path.GetFileName(resolvedPath);
        await _privilegedClient.EnableZapretAsync(dir, fileName, cancellationToken);
    }

    public Task DisableAsync(CancellationToken cancellationToken = default) =>
        _privilegedClient.DisableZapretAsync(cancellationToken);

    public Task CleanupDriversAsync(CancellationToken cancellationToken = default) =>
        _privilegedClient.CleanupDriversAsync(cancellationToken);

    private static string PadNumbers(string input) =>
        NumericTokenRegex().Replace(input, m => m.Value.PadLeft(8, '0'));
}
