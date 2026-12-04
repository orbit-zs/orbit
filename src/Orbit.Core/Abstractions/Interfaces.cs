using Orbit.Core.Domain;

namespace Orbit.Core.Abstractions;

public interface IDpiBypassProvider
{
    string Name { get; }
    bool IsConfigured();
    IReadOnlyList<string> ListStrategies();
    string? ResolveStrategyPath(string? strategyName);
    Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default);
    Task<StrategyValidationResult> ValidateStrategyAsync(string strategyName, CancellationToken cancellationToken = default);
    Task EnableAsync(string strategyName, CancellationToken cancellationToken = default);
    Task DisableAsync(CancellationToken cancellationToken = default);
    Task CleanupDriversAsync(CancellationToken cancellationToken = default);
}

public sealed record ProxyEndpointInfo(
    string Host,
    int SocksPort,
    int? HttpPort,
    string SourceName)
{
    public string FormatAddress(int port) => new UriBuilder("socks5", Host, port).Uri.Authority;
}

public interface IProxyCapableVpnProvider
{
    bool SupportsLocalProxy { get; }
    ProxyEndpointInfo? TryGetLocalProxyEndpoint();
    Task<ProxyEndpointInfo?> StartProxyOnlyAsync(CancellationToken cancellationToken = default);
    Task StopProxyOnlyAsync(CancellationToken cancellationToken = default);
}

public interface IHybridRoutingProvider
{
    bool IsActive { get; }
    string StatusText { get; }
    ProxyEndpointInfo? ActiveEndpoint { get; }
    Task EnableAsync(CancellationToken cancellationToken = default);
    Task DisableAsync(CancellationToken cancellationToken = default);
    Task RefreshRulesAsync(CancellationToken cancellationToken = default);
}

public interface IVpnProvider
{
    string Name { get; }
    bool IsConfigured();
    Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default);
    Task ConnectAsync(bool autoConnect, bool hideWindow, CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
    Task OpenUiAsync(CancellationToken cancellationToken = default);
    Task<int> MeasureServerLatencyAsync(CancellationToken cancellationToken = default);
}

public interface IConflictDetector
{
    Task<ConflictReport> DetectAsync(OperationMode targetMode, CancellationToken cancellationToken = default);
}

public interface IConnectivityProbe
{
    Task<ConnectivityCheckResult> CheckAsync(
        IReadOnlyList<string> endpoints,
        TimeSpan perEndpointTimeout,
        CancellationToken cancellationToken = default);
}

public interface IAutostartManager
{
    bool IsEnabled();
    void SetEnabled(bool enabled, string executablePath, bool useElevatedTask);
}

public interface IAppLogger
{
    void Log(AppLogLevel level, string category, string message, Exception? exception = null);
    IReadOnlyList<AppLogEntry> GetRecentEntries();
    event Action<AppLogEntry>? EntryLogged;
}

public static class AppLoggerExtensions
{
    public static void Debug(this IAppLogger logger, string category, string message) =>
        logger.Log(AppLogLevel.Debug, category, message);

    public static void Info(this IAppLogger logger, string category, string message) =>
        logger.Log(AppLogLevel.Info, category, message);

    public static void Warn(this IAppLogger logger, string category, string message, Exception? ex = null) =>
        logger.Log(AppLogLevel.Warn, category, message, ex);

    public static void Error(this IAppLogger logger, string category, string message, Exception? ex = null) =>
        logger.Log(AppLogLevel.Error, category, message, ex);
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public static SystemClock Instance { get; } = new();
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public interface IFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string ReadAllText(string path);
    string[] ReadAllLines(string path);
    IEnumerable<string> GetFiles(string directory, string searchPattern);
    string GetFullPath(string path);
}

public sealed class PhysicalFileSystem : IFileSystem
{
    public static PhysicalFileSystem Instance { get; } = new();

    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public string ReadAllText(string path) => File.ReadAllText(path);
    public string[] ReadAllLines(string path) => File.ReadAllLines(path);
    public IEnumerable<string> GetFiles(string directory, string searchPattern) =>
        Directory.GetFiles(directory, searchPattern);
    public string GetFullPath(string path) => Path.GetFullPath(path);
}
