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

internal static class WarpCliRunner
{
    public static string RunCliQuick(string cliPath, string args)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = cliPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using Process? p = Process.Start(psi);
            if (p is null)
            {
                return string.Empty;
            }

            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(2000);
            return output;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static async Task<string> RunCliAsync(string cliPath, string args, CancellationToken ct)
    {
        ProcessStartInfo psi = new()
        {
            FileName = cliPath,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using Process? p = Process.Start(psi);
        if (p is null)
        {
            return string.Empty;
        }

        string stdout = await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return stdout;
    }
}
