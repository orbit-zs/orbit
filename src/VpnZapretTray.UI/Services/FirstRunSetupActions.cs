using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Setup;
using VpnZapretTray.Core.StateMachine;
using VpnZapretTray.Ipc;
using VpnZapretTray.Providers.Windows;

namespace VpnZapretTray.UI.Services;

public sealed class FirstRunSetupActions(AppController controller) : ISetupActions
{
    public bool UseExistingZapret { get; set; } = true;

    public async Task<SetupDiscovery> DiscoverAsync(CancellationToken ct)
    {
        await controller.DetectPrivilegeModeAsync(ct);
        await Task.Run(() =>
        {
            if (!UseExistingZapret && string.IsNullOrWhiteSpace(controller.Settings.ZapretPath))
            {
                controller.Settings.ZapretPath = WindowsAutoDetector.DetectZapretDir();
            }
            if (!File.Exists(controller.Settings.HappPath))
            {
                controller.Settings.HappPath = WindowsAutoDetector.DetectHappExe();
            }
            if (!File.Exists(controller.Settings.V2rayNPath))
            {
                controller.Settings.V2rayNPath = WindowsAutoDetector.DetectV2rayNExe();
            }
        }, ct);
        bool zapretReady = controller.ZapretProvider.IsConfigured() &&
            (controller.ExecutionMode == ExecutionMode.PortableElevated || ManagedInstallation.IsTrusted(controller.ZapretProvider.ResolveDirectory())) &&
            (UseExistingZapret || ManagedInstallation.IsOfficialInstallation(controller.ZapretProvider.ResolveDirectory()));
        return new SetupDiscovery(controller.Settings.ZapretPath, controller.Settings.HappPath, controller.Settings.V2rayNPath,
            zapretReady, controller.ExecutionMode == ExecutionMode.PortableElevated ||
                (controller.ExecutionMode == ExecutionMode.ServiceIpc && ManagedInstallation.IsHelperInstalledSecurely()),
            controller.VpnProvider.IsConfigured());
    }

    public async Task PrepareAsync(SetupSelection selection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string serviceExe = Path.Combine(AppContext.BaseDirectory, "VpnZapretTray.Service.exe");
        if (!File.Exists(serviceExe))
        {
            throw new FileNotFoundException("Рядом с ORBIT отсутствует VpnZapretTray.Service.exe. Распакуйте оба EXE из официального архива.");
        }
        bool prepareZapret = selection.UseZapret &&
            (!ManagedInstallation.IsTrusted(controller.ZapretProvider.ResolveDirectory()) ||
             (!selection.UseExistingZapret && !ManagedInstallation.IsOfficialInstallation(controller.ZapretProvider.ResolveDirectory())));
        using MemoryStream? snapshot = prepareZapret && selection.UseExistingZapret
            ? await LocalZapretPackage.CreateSnapshotAsync(controller.ZapretProvider.ResolveDirectory()
                ?? throw new InvalidOperationException("Выберите папку вашей сборки Zapret."), ct) : null;
        string? pipeName = snapshot is null ? null : ZapretImportPipe.CreateName();
        using NamedPipeServerStream? pipe = pipeName is null ? null : ZapretImportPipe.CreateServer(pipeName);
        ProcessStartInfo start = new(serviceExe)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (snapshot is not null)
        {
            start.ArgumentList.Add("--import-zapret");
            start.ArgumentList.Add(pipeName!);
            start.ArgumentList.Add(LocalZapretPackage.GetDigest(snapshot));
        }
        else { start.ArgumentList.Add(prepareZapret ? "--prepare-zapret" : "--install"); }
        try
        {
            using Process process = Process.Start(start) ?? throw new IOException("Не удалось запустить установку.");
            Task exit = process.WaitForExitAsync(CancellationToken.None);
            using CancellationTokenSource transferDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            transferDeadline.CancelAfter(TimeSpan.FromMinutes(3));
            try
            {
                if (pipe is not null && snapshot is not null)
                {
                    Task transfer = ZapretImportPipe.SendAsync(pipe, snapshot, transferDeadline.Token);
                    if (await Task.WhenAny(transfer, exit) == exit && !transfer.IsCompleted) { transferDeadline.Cancel(); }
                    await transfer;
                }
            }
            catch
            {
                await exit;
                ThrowIfInstallationFailed(process);
                throw;
            }
            await exit;
            ThrowIfInstallationFailed(process);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Подтверждение UAC отменено. Настройка не завершена.", ex, ct);
        }
        if (prepareZapret)
        {
            controller.Settings.ZapretPath = ManagedInstallation.FindZapretDirectory()
                ?? throw new IOException("После установки не найдена подготовленная папка Zapret.");
            if (controller.ZapretProvider.ResolveStrategyPath(controller.Settings.Strategy) is null)
            {
                controller.Settings.Strategy = controller.ZapretProvider.GetDefaultStrategy();
            }
            controller.SaveSettings();
        }
        for (int attempt = 0; attempt < 10; attempt++)
        {
            ExecutionMode mode = await controller.DetectPrivilegeModeAsync(CancellationToken.None);
            if (mode is ExecutionMode.ServiceIpc or ExecutionMode.PortableElevated) { return; }
            await Task.Delay(200, CancellationToken.None);
        }
        throw new IOException("Служба установлена, но пока не отвечает. Повторите проверку или перезапустите ORBIT.");
    }

    private static void ThrowIfInstallationFailed(Process process)
    {
        if (process.ExitCode == 0) { return; }
        string errorPath = Path.Combine(ManagedInstallation.Root, "setup-last-error.txt");
        string error = File.Exists(errorPath) ? File.ReadAllText(errorPath) : "Установка не завершена. Повторите попытку.";
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "Установка не завершена." : error);
    }

    public Task<SetupReadiness> InspectAsync(SetupSelection selection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool zapretReady = !selection.UseZapret || controller.ZapretProvider.IsConfigured();
        bool vpnReady = !selection.UseVpn || controller.VpnProvider.IsConfigured();
        List<string> details = [];
        if (selection.UseZapret)
        {
            if (controller.ZapretProvider.ResolveStrategyPath(controller.Settings.Strategy) is null)
            {
                controller.Settings.Strategy = controller.ZapretProvider.GetDefaultStrategy();
            }
            zapretReady &= controller.ZapretProvider.ResolveStrategyPath(controller.Settings.Strategy) is not null;
            details.Add(zapretReady ? "Zapret готов. Выбранная стратегия сохранена." : "В выбранной папке не найдены ядро или стратегия Zapret.");
        }
        if (selection.UseVpn) { details.Add(vpnReady ? "VPN-клиент найден. Сервер и подписка настраиваются в самом клиенте." : "VPN-клиент не найден."); }
        return Task.FromResult(new SetupReadiness(zapretReady, vpnReady, string.Join(Environment.NewLine, details)));
    }

    public Task<SingleStrategyCheckResult> TestStrategyAsync(string strategy, CancellationToken ct) =>
        new SingleStrategyCheck(controller.ZapretProvider, controller.VpnProvider, controller.StateMachine, controller.HybridProvider).RunAsync(strategy,
            new ModeSwitchOptions(controller.Settings.Strategy, true, controller.Settings.HideHappWindow,
                controller.Settings.AutoResolveConflicts, true, controller.Settings.ConnectivityEndpoints, TimeSpan.FromSeconds(4)), ct);

    public void SaveCompleted(SetupSelection selection)
    {
        bool previous = controller.Settings.FirstRunCompleted;
        int oldRevision = controller.Settings.SetupRevision;
        bool oldZapret = controller.Settings.EnableZapretMode;
        bool oldVpn = controller.Settings.EnableVpnMode;
        controller.Settings.FirstRunCompleted = true;
        controller.Settings.SetupRevision = 1;
        controller.Settings.EnableZapretMode = selection.UseZapret;
        controller.Settings.EnableVpnMode = selection.UseVpn;
        try
        {
            controller.SaveSettings();
        }
        catch
        {
            controller.Settings.FirstRunCompleted = previous;
            controller.Settings.SetupRevision = oldRevision;
            controller.Settings.EnableZapretMode = oldZapret;
            controller.Settings.EnableVpnMode = oldVpn;
            throw;
        }
    }

}
