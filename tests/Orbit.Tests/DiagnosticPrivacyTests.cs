using System.IO.Compression;
using System.Text.Json;
using Orbit.Core.Configuration;
using Orbit.Core.Diagnostics;
using Orbit.Core.Domain;
using Xunit;

namespace Orbit.Tests;

public sealed class DiagnosticPrivacyTests
{
    [Fact]
    public void EveryExportedEntryIsSanitizedWithoutChangingTheLiveSettings()
    {
        string work = Path.Combine(Path.GetTempPath(), "orbit-diag-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            using JsonDocument extension = JsonDocument.Parse("""
                {"apiToken":"config-secret","nested":{"subscriptionUrl":"https://provider.test/sub/private-subscription"}}
                """);
            AppSettings settings = new()
            {
                ZapretPath = @"C:\Users\Beta Tester\Downloads\zapret",
                AdditionalSettings = extension.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()),
                ConnectivityEndpoints = ["https://name:uri-password@probe.test/private-url-path?token=query-secret"]
            };
            string original = JsonSerializer.Serialize(settings, SettingsStore.JsonOptions);
            string log = Path.Combine(work, "app.log");
            File.WriteAllText(log, """
                HTTP 403 while fetching https://name:uri-password@probe.test/private-url-path?token=query-secret
                Authorization: Bearer bearer-secret
                password=log-password
                C:\Users\Beta Tester\Downloads\zapret\winws.exe
                vmess://encoded-profile-secret
                """);
            string zip = Path.Combine(work, "diagnostic.zip");
            ConnectivityCheckResult connectivity = new(DateTimeOffset.UtcNow,
                [new(settings.ConnectivityEndpoints[0], false, -1, 403, "Authorization: Bearer error-secret")]);
            DiagnosticBundleExporter.Export(zip, "test", ExecutionMode.PortableUnprivileged, settings, [log], null, connectivity);
            using ZipArchive archive = ZipFile.OpenRead(zip);
            string exported = string.Join("\n", archive.Entries.Select(entry =>
            {
                using StreamReader reader = new(entry.Open());
                return reader.ReadToEnd();
            }));
            foreach (string secret in new[] { "config-secret", "private-subscription", "uri-password", "private-url-path", "query-secret", "bearer-secret", "log-password", "Beta Tester", "encoded-profile-secret", "error-secret" })
            { Assert.DoesNotContain(secret, exported, StringComparison.Ordinal); }
            Assert.Contains("HTTP 403", exported, StringComparison.Ordinal);
            Assert.Contains("probe.test", exported, StringComparison.Ordinal);
            Assert.Contains("winws.exe", exported, StringComparison.Ordinal);
            Assert.Equal(original, JsonSerializer.Serialize(settings, SettingsStore.JsonOptions));
        }
        finally { Directory.Delete(work, true); }
    }
}
