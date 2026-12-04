using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Core.Versioning;
using Orbit.Ipc;
using Orbit.Providers.Windows;

namespace Orbit.Providers.Vpn;

internal static class VpnProcessHelpers
{
    public static string? ResolveExe(string configuredPath, Func<string> autoDetect, params string[] fallbackExeNames)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string trimmed = configuredPath.Trim().Trim('"');
            if (File.Exists(trimmed))
            {
                return trimmed;
            }

            if (Directory.Exists(trimmed))
            {
                foreach (string name in fallbackExeNames)
                {
                    string candidate = Path.Combine(trimmed, name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        string detected = autoDetect();
        return string.IsNullOrWhiteSpace(detected) ? null : detected;
    }

    public static string ReadVersion(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return string.Empty;
        }

        try
        {
            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exePath);
            string? ver = string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.FileVersion : fvi.ProductVersion;
            return SemanticVersion.Normalize(ver);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static bool HasRunningProcess(params string[] processNames)
    {
        foreach (string name in processNames)
        {
            try
            {
                Process[] procs = Process.GetProcessesByName(name);
                bool any = procs.Length > 0;
                foreach (Process p in procs)
                {
                    p.Dispose();
                }

                if (any)
                {
                    return true;
                }
            }
            catch
            {
                // Ignore process enumeration error
            }
        }

        return false;
    }

    public static bool HasActiveAdapter(params string[] hints)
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
                if (hints.Any(h => combined.Contains(h, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore adapter enumeration error
        }

        return false;
    }

    public static bool KillProcessesByName(params string[] names)
    {
        bool accessDenied = false;
        foreach (string name in names)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(name))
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
                // Ignore
            }
        }

        return accessDenied;
    }

    public static async Task<bool> WaitForTcpPortAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            if (await IsTcpPortOpenAsync(host, port, ct))
            {
                return true;
            }

            await Task.Delay(300, ct);
        }

        return false;
    }

    public static async Task<bool> IsTcpPortOpenAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            using TcpClient client = new();
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(350);
            await client.ConnectAsync(host, port, cts.Token);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public static int MeasureTcpPing(string host, int port)
    {
        try
        {
            Stopwatch sw = Stopwatch.StartNew();
            using TcpClient tcp = new();
            IAsyncResult ar = tcp.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(2)))
            {
                return -1;
            }

            tcp.EndConnect(ar);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch
        {
            return -1;
        }
    }

    public static void LaunchGui(string exePath, bool minimized, bool preferAdmin)
    {
        string? dir = Path.GetDirectoryName(exePath);
        ProcessStartInfo psi = new()
        {
            FileName = exePath,
            UseShellExecute = true,
            WorkingDirectory = dir ?? string.Empty,
            WindowStyle = minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal
        };
        if (preferAdmin && !WindowsPrivilegeHelper.IsCurrentProcessElevated())
        {
            psi.Verb = "runas";
        }

        try
        {
            Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException($"Запуск {Path.GetFileName(exePath)} от имени администратора отменён пользователем.");
        }
    }
}
