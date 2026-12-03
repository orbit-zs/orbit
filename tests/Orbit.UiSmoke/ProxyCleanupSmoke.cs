using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Core.StateMachine;
using Orbit.Ipc;
using Orbit.Providers.Happ;
using Orbit.Providers.V2rayN;

namespace Orbit.UiSmoke;

/// <summary>Exercises the real provider and HKCU settings using a dummy client on an ephemeral runner.</summary>
internal static class ProxyCleanupSmoke
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private static readonly string[] ValueNames = ["ProxyEnable", "ProxyServer", "ProxyOverride", "AutoConfigURL"];
    private static readonly string[] ClientProcesses = ["v2rayN", "Happ", "sing-box", "xray", "mihomo"];

    public static async Task RunAsync()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true"
            || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"
            || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        { throw new InvalidOperationException("Proxy tests may change HKCU and stop clients only on an ephemeral GitHub-hosted runner."); }
        foreach (string name in ClientProcesses)
        {
            Process[] processes = Process.GetProcessesByName(name);
            try { Require(processes.Length == 0, "A real VPN client is running; refusing to run proxy tests."); }
            finally { foreach (Process process in processes) { process.Dispose(); } }
        }

        using RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath);
        Dictionary<string, (object? Value, RegistryValueKind Kind)> backup = ValueNames.ToDictionary(name => name,
            name => (key.GetValue(name), key.GetValue(name) is null ? RegistryValueKind.None : key.GetValueKind(name)));
        string work = Path.GetFullPath(Path.Combine("artifacts", "proxy-smoke", Guid.NewGuid().ToString("N")));
        string exe = Path.Combine(work, "v2rayN.exe");
        Directory.CreateDirectory(Path.Combine(work, "guiConfigs"));
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), exe);
        Logger logger = new();
        AppSettings settings = new() { VpnClient = VpnClientKind.V2rayN, V2rayNPath = exe };
        V2rayNVpnProvider client = new(() => settings, new NamedPipeIpcClient("Orbit.ProxySmoke.Unused", 200), logger);
        SwitchableVpnProvider vpn = new(() => settings, new HappVpnProvider(() => settings, logger), client);
        Process? dummy = null;
        try
        {
            File.WriteAllText(Path.Combine(work, "guiConfigs", "guiNConfig.json"), "{\"inbound\":[{\"localPort\":10808}]}");
            ProcessStartInfo start = new(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
            start.ArgumentList.Add("/d"); start.ArgumentList.Add("/q"); start.ArgumentList.Add("/k");
            dummy = Process.Start(start) ?? throw new IOException("Could not start dummy client.");
            Require(!dummy.HasExited && client.IsAppRunning(), "Dummy client must be running before the transition.");
            SetProxy(key, "127.0.0.1:10808");
            Dpi dpi = new(() =>
            {
                Require(!client.IsAppRunning(), "Client is still running when Zapret starts.");
                VerifySettings(key, "127.0.0.1:10808", enabled: false);
            });
            using (ModeSwitchStateMachine machine = new(dpi, vpn, new Conflicts(), new Probe(), logger))
            {
                machine.SyncObservedMode(OperationMode.Vpn);
                SwitchResult result = await machine.SwitchAsync(OperationMode.Zapret,
                    new ModeSwitchOptions("synthetic.bat", false, true, false, false, []));
                Require(result.Succeeded && result.ResultingMode == OperationMode.Zapret && dpi.Enabled,
                    "VPN to Zapret transition failed: " + result.ErrorMessage);
            }
            Console.WriteLine("PASS: real provider stops dummy client and clears manual proxy before Zapret starts.");

            File.WriteAllText(Path.Combine(work, "guiConfigs", "guiNConfig.json"), "{\"inbound\":[{\"localPort\":20808}]}");
            SetProxy(key, "http=127.0.0.1:20808;https=localhost:20808");
            await vpn.DisconnectAsync();
            VerifySettings(key, "http=127.0.0.1:20808;https=localhost:20808", enabled: false);
            SetProxy(key, "127.0.0.1:20808");
            await vpn.StopProxyOnlyAsync();
            VerifySettings(key, "127.0.0.1:20808", enabled: false);
            Console.WriteLine("PASS: stale manual proxy and Hybrid proxy-only shutdown respect the custom client port.");

            foreach (string server in new[] { "127.0.0.1:10808", "192.0.2.1:8080", "http=127.0.0.1:20808;https=192.0.2.1:8080" })
            {
                SetProxy(key, server);
                await vpn.DisconnectAsync();
                VerifySettings(key, server, enabled: true);
            }
            Console.WriteLine("PASS: unrelated addresses, old ports, mixed proxy lists, PAC and bypass settings are preserved.");
        }
        finally
        {
            if (dummy is not null)
            {
                if (!dummy.HasExited) { dummy.Kill(entireProcessTree: true); await dummy.WaitForExitAsync(); }
                dummy.Dispose();
            }
            foreach ((string name, (object? value, RegistryValueKind kind)) in backup)
            {
                if (value is null) { key.DeleteValue(name, throwOnMissingValue: false); }
                else { key.SetValue(name, value, kind); }
            }
            Notify();
        }
    }

    private static void SetProxy(RegistryKey key, string server)
    {
        key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
        key.SetValue("ProxyServer", server);
        key.SetValue("ProxyOverride", "<local>;*.example.test");
        key.SetValue("AutoConfigURL", "http://127.0.0.1:9/sentinel.pac");
        Notify();
    }

    private static void VerifySettings(RegistryKey key, string server, bool enabled)
    {
        Require(Equals(key.GetValue("ProxyEnable"), enabled ? 1 : 0), "Manual proxy enable flag was not updated correctly.");
        Require(Equals(key.GetValue("ProxyServer"), server), "Remembered proxy address was changed.");
        Require(Equals(key.GetValue("ProxyOverride"), "<local>;*.example.test"), "Bypass list was changed.");
        Require(Equals(key.GetValue("AutoConfigURL"), "http://127.0.0.1:9/sentinel.pac"), "PAC URL was changed.");
    }

    private static void Notify()
    {
        Require(InternetSetOptionW(IntPtr.Zero, 39, IntPtr.Zero, 0), "Cannot notify Windows of test proxy settings.");
        Require(InternetSetOptionW(IntPtr.Zero, 37, IntPtr.Zero, 0), "Cannot refresh Windows test proxy settings.");
    }

    private static void Require(bool condition, string message)
    { if (!condition) { throw new InvalidOperationException(message); } }

    private sealed class Logger : IAppLogger
    {
        public event Action<AppLogEntry>? EntryLogged;
        public void Log(AppLogLevel level, string category, string message, Exception? exception = null) =>
            EntryLogged?.Invoke(new AppLogEntry(DateTimeOffset.UtcNow, level, category, message, exception?.ToString()));
        public IReadOnlyList<AppLogEntry> GetRecentEntries() => [];
    }

    private sealed class Dpi(Action beforeEnable) : IDpiBypassProvider
    {
        public bool Enabled { get; private set; }
        public string Name => "Synthetic Zapret";
        public bool IsConfigured() => true;
        public IReadOnlyList<string> ListStrategies() => ["synthetic.bat"];
        public string? ResolveStrategyPath(string? strategyName) => strategyName;
        public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProviderHealth(true, Enabled, Enabled, Enabled ? ServiceRuntimeState.Running : ServiceRuntimeState.Stopped, "", null));
        public Task<StrategyValidationResult> ValidateStrategyAsync(string strategyName, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StrategyValidationResult(strategyName, strategyName, true, "", [], [], []));
        public Task EnableAsync(string strategyName, CancellationToken cancellationToken = default)
        { beforeEnable(); Enabled = true; return Task.CompletedTask; }
        public Task DisableAsync(CancellationToken cancellationToken = default)
        { Enabled = false; return Task.CompletedTask; }
        public Task CleanupDriversAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Conflicts : IConflictDetector
    {
        public Task<ConflictReport> DetectAsync(OperationMode targetMode, CancellationToken cancellationToken = default) =>
            Task.FromResult(ConflictReport.Empty(DateTimeOffset.UtcNow));
    }

    private sealed class Probe : IConnectivityProbe
    {
        public Task<ConnectivityCheckResult> CheckAsync(IReadOnlyList<string> endpoints, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Network requests are forbidden in this proxy smoke test.");
    }

    [DllImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOptionW(IntPtr internet, int option, IntPtr buffer, int length);
}
