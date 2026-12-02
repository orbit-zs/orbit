using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.Core.Diagnostics;

/// <summary>
/// Exports a self-contained ZIP bundle containing application logs, service logs,
/// sanitized settings, system environment summary, and conflict diagnostics.
/// </summary>
public static class DiagnosticBundleExporter
{
    public static void Export(
        string outputZipPath,
        string appVersion,
        ExecutionMode executionMode,
        AppSettings settings,
        IEnumerable<string> logFiles,
        ConflictReport? conflictReport,
        ConnectivityCheckResult? connectivityResult,
        IReadOnlyList<string>? availableStrategies = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputZipPath);
        ArgumentNullException.ThrowIfNull(settings);

        string? parentDir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        if (File.Exists(outputZipPath))
        {
            File.Delete(outputZipPath);
        }

        using ZipArchive zip = ZipFile.Open(outputZipPath, ZipArchiveMode.Create);

        WriteTextEntry(zip, "summary.txt", BuildSummary(appVersion, executionMode, conflictReport, connectivityResult, availableStrategies));

        string settingsJson = JsonSerializer.Serialize(settings, SettingsStore.JsonOptions);
        WriteTextEntry(zip, "settings.json", settingsJson);

        if (conflictReport is not null)
        {
            string conflictJson = JsonSerializer.Serialize(conflictReport, SettingsStore.JsonOptions);
            WriteTextEntry(zip, "conflicts.json", conflictJson);
        }

        if (connectivityResult is not null)
        {
            string connJson = JsonSerializer.Serialize(connectivityResult, SettingsStore.JsonOptions);
            WriteTextEntry(zip, "connectivity.json", connJson);
        }

        int fileIndex = 0;
        foreach (string logPath in logFiles)
        {
            if (string.IsNullOrWhiteSpace(logPath) || !File.Exists(logPath))
            {
                continue;
            }

            try
            {
                string fileName = Path.GetFileName(logPath);
                string entryName = $"logs/{fileIndex++:D2}_{fileName}";
                using FileStream fs = new(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                using Stream es = entry.Open();
                fs.CopyTo(es);
            }
            catch
            {
                // Best effort for locked log files
            }
        }
    }

    private static string BuildSummary(
        string appVersion,
        ExecutionMode executionMode,
        ConflictReport? conflicts,
        ConnectivityCheckResult? connectivity,
        IReadOnlyList<string>? strategies)
    {
        StringBuilder sb = new();
        sb.AppendLine("VpnZapretTray Diagnostic Summary");
        sb.AppendLine("================================");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Generated UTC:   {DateTimeOffset.UtcNow:O}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"App Version:     {appVersion}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Execution Mode:  {executionMode}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OS Description:  {RuntimeInformation.OSDescription}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OS Architecture: {RuntimeInformation.OSArchitecture}");
        sb.AppendLine(CultureInfo.InvariantCulture, $".NET Runtime:    {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine();

        if (strategies is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Available Strategies ({strategies.Count}):");
            foreach (string s in strategies)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  - {s}");
            }

            sb.AppendLine();
        }

        if (conflicts is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Conflicts ({conflicts.Items.Count}):");
            foreach (ConflictItem c in conflicts.Items)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  [{c.Severity}] {c.Code} ({c.Source}): {c.Description}");
            }

            sb.AppendLine();
        }

        if (connectivity is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Connectivity ({connectivity.ReachableCount}/{connectivity.Endpoints.Count}, median {connectivity.MedianLatencyMs} ms):");
            foreach (EndpointProbeResult ep in connectivity.Endpoints)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {(ep.IsReachable ? "OK  " : "FAIL")} {ep.Endpoint} ({ep.LatencyMs} ms) {ep.Error}");
            }
        }

        return sb.ToString();
    }

    private static void WriteTextEntry(ZipArchive zip, string entryName, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using StreamWriter writer = new(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }
}
