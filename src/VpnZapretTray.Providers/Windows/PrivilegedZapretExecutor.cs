using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Diagnostics;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Strategies;
using VpnZapretTray.Ipc;

namespace VpnZapretTray.Providers.Windows;

/// <summary>
/// Zero-trust executor for privileged DPI/WinDivert/netsh commands.
/// Hosted inside VpnZapretTraySvc (LocalSystem) via NamedPipeIpcServer,
/// or in-process during Portable Elevated fallback mode.
///
/// SECURITY BOUNDARY: Never accepts raw arbitrary command lines over IPC.
/// Always validates path confinement, re-parses the .bat strategy itself,
/// runs dry-run safety checks, and invokes CreateService directly on bin\winws.exe.
/// </summary>
public sealed class PrivilegedZapretExecutor : IPrivilegedCommandHandler
{
    public const string ZapretServiceName = "zapret";
    private const string ZapretRegKeyPath = @"SYSTEM\CurrentControlSet\Services\zapret";

    private readonly StrategyValidator _validator;
    private readonly IConflictDetector _conflictDetector;
    private readonly IAppLogger _logger;
    private readonly string _serviceLogPath;
    private readonly string _version;
    private readonly bool _requireTrustedDirectory;

    public PrivilegedZapretExecutor(
        IAppLogger logger,
        IConflictDetector? conflictDetector = null,
        string? serviceLogPath = null,
        bool requireTrustedDirectory = true)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _requireTrustedDirectory = requireTrustedDirectory;
        _validator = new StrategyValidator();
        _conflictDetector = conflictDetector ?? new WindowsConflictDetector();
        _serviceLogPath = serviceLogPath ?? (logger as RollingFileLogger)?.CurrentLogPath ?? string.Empty;
        _version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "2.0.0";
    }

    public async Task<IpcResponse> HandleAsync(IpcRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        switch (request.Command)
        {
            case IpcCommand.Ping:
                {
                    PingResponsePayload payload = new(
                        _version,
                        Environment.ProcessId,
                        WindowsPrivilegeHelper.IsCurrentProcessElevated(),
                        DateTimeOffset.UtcNow);
                    return Ok(request, payload);
                }

            case IpcCommand.GetZapretStatus:
                {
                    ZapretStatusPayload status = ReadZapretStatus();
                    return Ok(request, status);
                }

            case IpcCommand.ValidateStrategy:
                {
                    ValidateStrategyRequestPayload? args = IpcFrameCodec.DeserializePayload<ValidateStrategyRequestPayload>(request.Payload);
                    if (args is null || string.IsNullOrWhiteSpace(args.ZapretDir) || !StrategyValidator.IsSafeStrategyFileName(args.StrategyFileName))
                    {
                        return Fail(request, "INVALID_ARGUMENT", "Invalid zapret directory or strategy file name.");
                    }

                    string strategyPath = Path.Combine(args.ZapretDir, args.StrategyFileName);
                    StrategyValidationResult validation = _validator.Validate(strategyPath, args.ZapretDir);
                    return Ok(request, validation);
                }

            case IpcCommand.EnableZapret:
                {
                    EnableZapretRequestPayload? args = IpcFrameCodec.DeserializePayload<EnableZapretRequestPayload>(request.Payload);
                    if (args is null || string.IsNullOrWhiteSpace(args.ZapretDir) || !StrategyValidator.IsSafeStrategyFileName(args.StrategyFileName))
                    {
                        return Fail(request, "INVALID_ARGUMENT", "Invalid zapret directory or strategy file name.");
                    }

                    await EnableZapretInternalAsync(args.ZapretDir, args.StrategyFileName, cancellationToken);
                    return Ok<object?>(request, null);
                }

            case IpcCommand.DisableZapret:
                {
                    await DisableZapretInternalAsync(cancellationToken);
                    return Ok<object?>(request, null);
                }

            case IpcCommand.CleanupDrivers:
                {
                    await CleanupWinDivertDriversAsync(cancellationToken);
                    return Ok<object?>(request, null);
                }

            case IpcCommand.EnableTcpTimestamps:
                {
                    await EnableTcpTimestampsAsync(cancellationToken);
                    return Ok<object?>(request, null);
                }

            case IpcCommand.DetectConflicts:
                {
                    DetectConflictsRequestPayload? args = IpcFrameCodec.DeserializePayload<DetectConflictsRequestPayload>(request.Payload);
                    OperationMode target = args?.TargetMode ?? OperationMode.Off;
                    ConflictReport report = await _conflictDetector.DetectAsync(target, cancellationToken);
                    return Ok(request, report);
                }

            case IpcCommand.GetServiceDiagnostics:
                {
                    ServiceDiagnosticsPayload diag = CollectDiagnostics();
                    return Ok(request, diag);
                }

            case IpcCommand.StopVpnProcesses:
                {
                    await StopKnownVpnProcessesAsync(cancellationToken);
                    return Ok<object?>(request, null);
                }

            default:
                return Fail(request, "UNKNOWN_COMMAND", $"Unsupported IPC command: {request.Command}");
        }
    }

    public static ZapretStatusPayload ReadZapretStatus()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new ZapretStatusPayload(false, false, ServiceRuntimeState.NotInstalled, null, "Not Windows");
        }

        ServiceRuntimeState state = WindowsServiceApi.GetRuntimeState(ZapretServiceName);
        bool installed = state != ServiceRuntimeState.NotInstalled;
        bool running = state == ServiceRuntimeState.Running;
        string? activeStrategy = ReadInstalledStrategyFromRegistry();

        string text = state switch
        {
            ServiceRuntimeState.Running => "работает",
            ServiceRuntimeState.StartPending => "запускается…",
            ServiceRuntimeState.StopPending => "останавливается…",
            ServiceRuntimeState.Stopped => "служба установлена, но остановлена",
            ServiceRuntimeState.Faulted => "ошибка службы",
            _ => "выключен"
        };

        return new ZapretStatusPayload(installed, running, state, activeStrategy, text);
    }

    private async Task EnableZapretInternalAsync(string zapretDir, string strategyFileName, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Enabling zapret service is supported on Windows only.");
        }

        string normalizedDir = Path.GetFullPath(zapretDir.Trim().Trim('"'));
        if (_requireTrustedDirectory)
        {
            TrustedZapretDirectory.EnsureTrusted(normalizedDir);
        }
        string strategyPath = Path.Combine(normalizedDir, strategyFileName);
        StrategyValidationResult validation = _validator.Validate(strategyPath, normalizedDir);

        if (!validation.IsValid || string.IsNullOrWhiteSpace(validation.ParsedArguments))
        {
            throw new InvalidOperationException(
                $"Strategy '{strategyFileName}' failed dry-run validation: {string.Join("; ", validation.Errors)}");
        }

        string? winwsPath = ZapretEngineLocator.ResolveEnginePath(normalizedDir, preferredExecutable: validation.EngineExecutable);
        if (winwsPath is null || !StrategyValidator.IsPathInsideDirectory(winwsPath, normalizedDir) || !File.Exists(winwsPath))
        {
            string expectedPath = Path.Combine(normalizedDir, "bin", validation.EngineExecutable);
            throw new FileNotFoundException($"{validation.EngineExecutable} not found at {expectedPath}", expectedPath);
        }

        _logger.Info("Executor", $"Enabling zapret service with strategy '{strategyFileName}'.");
        _logger.Debug("Executor", $"Validated winws args: {validation.ParsedArguments}");

        try
        {
            await DisableZapretInternalAsync(ct);
            await EnableTcpTimestampsAsync(ct);

            string binPath = $"\"{winwsPath}\" {validation.ParsedArguments}";
            WindowsServiceApi.Create(ZapretServiceName, "zapret", binPath, "Zapret DPI bypass software (managed by VpnZapretTray)");

            TryWriteInstalledStrategyToRegistry(Path.GetFileNameWithoutExtension(strategyFileName));

            await WindowsServiceApi.StartAsync(ZapretServiceName, 15000, ct);
            await Task.Delay(1200, ct);

            if (!WindowsServiceApi.IsRunning(ZapretServiceName))
            {
                _logger.Error("Executor", $"Service zapret exited immediately after start for strategy '{strategyFileName}'.");
                try
                {
                    await WindowsServiceApi.StopAndDeleteAsync(ZapretServiceName, 5000, CancellationToken.None);
                }
                catch
                {
                    // Best-effort cleanup
                }

                throw new InvalidOperationException(
                    $"Служба zapret создана, но остановилась сразу после запуска (стратегия '{strategyFileName}'). Проверьте стратегию и диагностику.");
            }

            _logger.Info("Executor", $"Zapret service running successfully with '{strategyFileName}'.");
        }
        catch
        {
            try
            {
                await DisableZapretInternalAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.Warn("Executor", $"Cleanup after failed zapret start: {ex.Message}", ex);
            }
            throw;
        }
    }

    private async Task DisableZapretInternalAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        _logger.Info("Executor", "Disabling zapret service and cleaning WinDivert.");

        try
        {
            await WindowsServiceApi.StopAndDeleteAsync(ZapretServiceName, 8000, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("Executor", $"Stop/delete zapret service warning: {ex.Message}");
        }

        KillProcessesByName("winws");
        KillProcessesByName("winws2");
        await Task.Delay(400, ct);
        await CleanupWinDivertDriversAsync(ct);
        KillProcessesByName("winws");
        KillProcessesByName("winws2");
    }

    private async Task CleanupWinDivertDriversAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string[] drivers = ["WinDivert", "WinDivert14"];
        foreach (string driver in drivers)
        {
            try
            {
                if (WindowsServiceApi.Exists(driver))
                {
                    await WindowsServiceApi.StopAndDeleteAsync(driver, 5000, ct);
                    _logger.Info("Executor", $"Stopped and removed driver service '{driver}'.");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warn("Executor", $"Cleanup driver '{driver}' warning: {ex.Message}");
            }
        }
    }

    private async Task EnableTcpTimestampsAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            string systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string netshPath = Path.Combine(systemDir, "netsh.exe");
            ProcessStartInfo psi = new()
            {
                FileName = File.Exists(netshPath) ? netshPath : "netsh.exe",
                Arguments = "interface tcp set global timestamps=enabled",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using Process? p = Process.Start(psi);
            if (p is not null)
            {
                using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                await p.WaitForExitAsync(timeoutCts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("Executor", $"netsh TCP timestamps warning: {ex.Message}");
        }
    }

    private ServiceDiagnosticsPayload CollectDiagnostics()
    {
        bool winDivert = OperatingSystem.IsWindows() && WindowsServiceApi.Exists("WinDivert");
        bool winDivert14 = OperatingSystem.IsWindows() && WindowsServiceApi.Exists("WinDivert14");
        bool zapretInstalled = OperatingSystem.IsWindows() && WindowsServiceApi.Exists(ZapretServiceName);
        bool zapretRunning = OperatingSystem.IsWindows() && WindowsServiceApi.IsRunning(ZapretServiceName);

        IReadOnlyList<string> recentLines = _logger.GetRecentEntries()
            .TakeLast(100)
            .Select(e => e.FormattedLine)
            .ToArray();

        return new ServiceDiagnosticsPayload(
            _version,
            _serviceLogPath,
            recentLines,
            winDivert,
            winDivert14,
            zapretInstalled,
            zapretRunning);
    }

    private static string? ReadInstalledStrategyFromRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(ZapretRegKeyPath);
            return key?.GetValue("zapret-discord-youtube") as string;
        }
        catch
        {
            return null;
        }
    }

    private void TryWriteInstalledStrategyToRegistry(string strategyBaseName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(ZapretRegKeyPath, writable: true);
            key?.SetValue("zapret-discord-youtube", strategyBaseName, RegistryValueKind.String);
        }
        catch (Exception ex)
        {
            _logger.Warn("Executor", $"Could not persist strategy metadata to registry: {ex.Message}");
        }
    }

    private async Task StopKnownVpnProcessesAsync(CancellationToken ct)
    {
        _logger.Info("Executor", "Stopping active VPN processes (v2rayN / sing-box / xray / mihomo)...");
        try
        {
            foreach (Process p in Process.GetProcessesByName("v2rayN"))
            {
                try
                {
                    if (!p.HasExited && p.CloseMainWindow())
                    {
                        await Task.Delay(600, ct);
                    }
                }
                catch
                {
                    // Fall through to Kill
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore enumeration errors
        }

        KillProcessesByName("v2rayN");
        KillProcessesByName("sing-box");
        KillProcessesByName("xray");
        KillProcessesByName("mihomo");
        KillProcessesByName("nekobox");
        KillProcessesByName("nekoray");
        KillProcessesByName("nekobox_core");
        KillProcessesByName("hysteria");
        KillProcessesByName("hysteria-windows-amd64");
        KillProcessesByName("AmneziaVPN");
        KillProcessesByName("amneziawg");
    }

    private static void KillProcessesByName(string processName)
    {
        try
        {
            foreach (Process p in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(3000);
                    }
                }
                catch
                {
                    // Process may already be exiting
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore enumeration failure
        }
    }

    private static IpcResponse Ok<T>(IpcRequest request, T payload) =>
        new(
            IpcConstants.ProtocolVersion,
            request.CorrelationId,
            Success: true,
            Payload: payload is null ? null : IpcFrameCodec.SerializeToElement(payload));

    private static IpcResponse Fail(IpcRequest request, string code, string message) =>
        new(
            IpcConstants.ProtocolVersion,
            request.CorrelationId,
            Success: false,
            ErrorCode: code,
            ErrorMessage: message);
}
