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

internal static class V2rayNRuntimeInspector
{
    private static readonly string[] CoreProcessNames = ["sing-box", "xray", "mihomo", "v2ray", "clash"];

    private static readonly string[] TunAdapterHints = ["singbox_tun", "sing-tun", "sing-box", "wintun", "tun"];

    public static bool IsAnyV2rayNElevated()
    {
        try
        {
            foreach (Process p in Process.GetProcessesByName("v2rayN"))
            {
                try
                {
                    if (!p.HasExited && WindowsPrivilegeHelper.IsProcessElevated(p))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Ignore exited processes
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

        return false;
    }

    public static bool HasActiveTunAdapter()
    {
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                string combined = $"{nic.Name} {nic.Description}";
                if (TunAdapterHints.Any(hint => combined.Contains(hint, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore adapter enumeration failure
        }

        return false;
    }

    public static bool IsTunnelUp(bool requireTun, string? dir)
    {
        bool appRunning = HasRunningProcess("v2rayN");
        bool tunAdapterUp = HasActiveTunAdapter();
        if (appRunning && tunAdapterUp)
        {
            return true;
        }

        // If full VPN (TUN) mode is desired and guiNConfig exists, don't treat proxy-only xray.exe without TUN as full VPN
        bool hasGuiConfig = !string.IsNullOrWhiteSpace(dir) &&
                            File.Exists(Path.Combine(dir, "guiConfigs", "guiNConfig.json"));

        if (requireTun && hasGuiConfig)
        {
            // Accept sing-box even right before the TUN interface finishes coming up only if tun adapter is up
            return tunAdapterUp && HasRunningProcess("sing-box");
        }

        foreach (string name in CoreProcessNames)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        string? path = null;
                        bool accessDenied = false;
                        try
                        {
                            path = p.MainModule?.FileName;
                        }
                        catch
                        {
                            accessDenied = true;
                        }

                        if (path is not null)
                        {
                            if (dir is not null && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }

                            if (path.Contains("v2rayN", StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }
                        }
                        else if (accessDenied && appRunning)
                        {
                            return true;
                        }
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
        }

        return false;
    }

    public static async Task<bool> WaitForLocalTcpPortAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using System.Net.Sockets.TcpClient client = new();
                using CancellationTokenSource attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(400);
                await client.ConnectAsync(host, port, attemptCts.Token);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                await Task.Delay(350, ct);
            }
        }

        return false;
    }

    public static bool HasRunningProcess(string name)
    {
        try
        {
            Process[] procs = Process.GetProcessesByName(name);
            bool any = procs.Length > 0;
            foreach (Process p in procs)
            {
                p.Dispose();
            }

            return any;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryKillProcessesLocal(string processName, string? dir)
    {
        bool accessDenied = false;

        try
        {
            foreach (Process p in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (p.HasExited)
                    {
                        continue;
                    }

                    if (!string.Equals(processName, "v2rayN", StringComparison.OrdinalIgnoreCase))
                    {
                        string? path = null;
                        try
                        {
                            path = p.MainModule?.FileName;
                        }
                        catch
                        {
                            accessDenied = true;
                            continue;
                        }

                        bool isOurs = (dir is not null && path is not null && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) ||
                                      (path is not null && path.Contains("v2rayN", StringComparison.OrdinalIgnoreCase));
                        if (!isOurs)
                        {
                            continue;
                        }
                    }

                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                }
                catch
                {
                    accessDenied = true;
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

        return accessDenied;
    }

}
