using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Diagnostics;
using VpnZapretTray.Core.Updates;
using VpnZapretTray.Ipc;
using VpnZapretTray.Providers.Windows;

namespace VpnZapretTray.Service;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if ((args.Length == 2 && args[0] == "--backup-app") || (args.Length == 1 && args[0] == "--restore-app"))
        {
            if (!OperatingSystem.IsWindows()) { return 1; }
            try
            {
                if (args[0] == "--backup-app") { return ManagedInstallation.BackupInstalledApplication(args[1]) ? 0 : 2; }
                await ManagedInstallation.RestoreInstalledApplicationAsync();
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        if (args.Length == 1 && args[0] == "--backup-helper")
        {
            if (!OperatingSystem.IsWindows()) { return 1; }
            try { ManagedInstallation.BackupInstalledHelper(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        if (args.Length == 2 && args[0] == "--coordinate-update")
        {
            AppUpdatePlan plan = JsonSerializer.Deserialize<AppUpdatePlan>(await File.ReadAllTextAsync(args[1]))
                ?? throw new InvalidDataException("Некорректный план обновления.");
            AppUpdateResult result = await AppUpdateCoordinator.RunAsync(plan, new WindowsAppUpdatePlatform());
            return result.Succeeded ? 0 : result.Cancelled ? 2 : 1;
        }

        if (args.Length > 0 && args[0].Equals("--import-zapret", StringComparison.OrdinalIgnoreCase))
        {
            if (!OperatingSystem.IsWindows() || args.Length != 3 || !ZapretImportPipe.IsValidName(args[1]) ||
                args[2].Length != 64 || !args[2].All(Uri.IsHexDigit)) { return 1; }
            try
            {
                using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
                await using NamedPipeClientStream pipe = new(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous);
                using MemoryStream snapshot = await ZapretImportPipe.ReceiveAsync(pipe, deadline.Token);
                await ManagedInstallation.ImportZapretAsync(snapshot, args[2], deadline.Token);
                await ServiceInstaller.InstallAndStartAsync();
                ManagedInstallation.RecordSetupError(null);
                await pipe.WriteAsync(new byte[] { 1 }, deadline.Token);
                await pipe.FlushAsync(deadline.Token);
                return 0;
            }
            catch (Exception ex)
            {
                ManagedInstallation.RecordSetupError(ex.Message);
                return 1;
            }
        }

        if (args.Any(a => a.Equals("--prepare-zapret", StringComparison.OrdinalIgnoreCase)))
        {
            if (!OperatingSystem.IsWindows())
            {
                return 1;
            }
            try
            {
                await ManagedInstallation.PrepareZapretAsync();
                await ServiceInstaller.InstallAndStartAsync();
                ManagedInstallation.RecordSetupError(null);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Setup failed: {ex.Message}");
                ManagedInstallation.RecordSetupError(ex.Message);
                return 1;
            }
        }

        if (args.Any(a => a.Equals("--install", StringComparison.OrdinalIgnoreCase)))
        {
            if (!OperatingSystem.IsWindows())
            {
                Console.Error.WriteLine("--install is only supported on Windows.");
                return 1;
            }

            try
            {
                await ServiceInstaller.InstallAndStartAsync();
                ManagedInstallation.RecordSetupError(null);
                Console.WriteLine($"Service '{ServiceInstaller.ServiceName}' installed and started.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to install service: {ex.Message}");
                ManagedInstallation.RecordSetupError(ex.Message);
                return 1;
            }
        }

        if (args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            if (!OperatingSystem.IsWindows())
            {
                Console.Error.WriteLine("--uninstall is only supported on Windows.");
                return 1;
            }

            try
            {
                await ServiceInstaller.UninstallAsync();
                Console.WriteLine($"Service '{ServiceInstaller.ServiceName}' removed.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to uninstall service: {ex.Message}");
                return 1;
            }
        }

        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string logDir = string.IsNullOrWhiteSpace(programData)
            ? Path.Combine(AppContext.BaseDirectory, "logs")
            : Path.Combine(programData, "VpnZapretTray", "logs");

        RollingFileLogger logger = new(logDir, "service.log", maxFileSizeBytes: 2 * 1024 * 1024, maxRetainedFiles: 5);

        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

        if (OperatingSystem.IsWindows() && !args.Any(a => a.Equals("--console", StringComparison.OrdinalIgnoreCase)))
        {
            builder.Services.AddWindowsService(options =>
            {
                options.ServiceName = ServiceInstaller.ServiceName;
            });
        }

        builder.Services.AddSingleton<IAppLogger>(logger);
        builder.Services.AddSingleton<IConflictDetector, WindowsConflictDetector>();
        builder.Services.AddSingleton<IPrivilegedCommandHandler>(sp =>
            new PrivilegedZapretExecutor(
                sp.GetRequiredService<IAppLogger>(),
                sp.GetRequiredService<IConflictDetector>(),
                logger.CurrentLogPath));
        builder.Services.AddSingleton(sp =>
            new NamedPipeIpcServer(
                sp.GetRequiredService<IPrivilegedCommandHandler>(),
                sp.GetRequiredService<IAppLogger>(),
                IpcConstants.DefaultPipeName,
                maxConcurrentClients: 8,
                useHardenedAcl: true));
        builder.Services.AddHostedService<IpcServiceWorker>();

        using IHost host = builder.Build();
        await host.RunAsync();
        return 0;
    }
}
