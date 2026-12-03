using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Orbit.Core.Abstractions;
using Orbit.Core.Networking;
using Orbit.Core.Versioning;

namespace Orbit.Core.Updates;

public sealed record SelfUpdateStageResult(bool Succeeded, string? InstallerPath, string? ExpectedSha256, string? Error);

/// <summary>Stages only an official ORBIT installer. Installation never overwrites user data.</summary>
public sealed partial class SelfUpdater : IDisposable
{
    private readonly HttpClient _http;
    private readonly IAppLogger? _logger;
    public const string OfficialReleasePrefix = "https://github.com/orbit-zs/orbit/releases/download/";
    private const int MaxInstallerBytes = 128 * 1024 * 1024;

    [GeneratedRegex(@"^(?<hash>[A-Fa-f0-9]{64})\s+\*?(?<file>[^/\\]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256LineRegex();

    public SelfUpdater(HttpMessageHandler? handler = null, IAppLogger? logger = null)
    {
        _logger = logger;
        _http = handler is null ? new HttpClient(SystemProxyHttp.CreateHandler()) : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromMinutes(3);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ORBIT-Updater/2.0");
    }

    public static Dictionary<string, string> ParseSha256Sums(string content)
    {
        Dictionary<string, string> sums = new(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in content.Replace('\r', '\n').Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) { continue; }
            Match match = Sha256LineRegex().Match(line);
            if (!match.Success) { throw new InvalidDataException("Некорректный файл контрольных сумм."); }
            if (!sums.TryAdd(match.Groups["file"].Value, match.Groups["hash"].Value.ToLowerInvariant()))
            { throw new InvalidDataException("Повторяющаяся запись в файле контрольных сумм."); }
        }
        return sums;
    }

    public static bool VerifySha256Hex(string expectedHex, string actualHex)
    {
        try
        {
            byte[] expected = Convert.FromHexString(expectedHex.Trim());
            byte[] actual = Convert.FromHexString(actualHex.Trim());
            return expected.Length == 32 && actual.Length == 32 && CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentNullException) { return false; }
    }

    public static async Task<string> ComputeFileSha256HexAsync(string path, CancellationToken ct = default)
    {
        await using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, ct)).ToLowerInvariant();
    }

    public static bool IsOfficialInstaller(ReleaseCheckResult release)
    {
        if (!SemanticVersion.TryParse(release.LatestVersion, out var version)) { return false; }
        string name = $"ORBIT-Setup-{version.ToNormalizedString()}-win-x64.exe";
        if (release.AssetFileName != name || release.AssetDownloadUrl is null || release.ChecksumsUrl is null) { return false; }
        if (!Uri.TryCreate(release.AssetDownloadUrl, UriKind.Absolute, out Uri? asset) ||
            !release.AssetDownloadUrl.StartsWith(OfficialReleasePrefix, StringComparison.Ordinal) || asset.UserInfo.Length != 0 ||
            asset.Query.Length != 0 || asset.Fragment.Length != 0) { return false; }
        string[] parts = asset.AbsolutePath.Split('/');
        if (parts.Length != 7 || parts[6] != name || !SemanticVersion.TryParse(Uri.UnescapeDataString(parts[5]), out var tag) || tag != version) { return false; }
        return release.ChecksumsUrl == release.AssetDownloadUrl[..^name.Length] + "SHA256SUMS.txt";
    }

    public async Task<SelfUpdateStageResult> DownloadAndStageAsync(ReleaseCheckResult release, string stagingRoot, CancellationToken ct = default)
    {
        if (!IsOfficialInstaller(release)) { return new(false, null, null, "Не подтверждён официальный источник обновления ORBIT."); }
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        string stage = Path.Combine(stagingRoot, $"update-{Guid.NewGuid():N}");
        string? installer = null;
        try
        {
            using MemoryStream sumsBytes = new();
            await DownloadBoundedAsync(release.ChecksumsUrl!, sumsBytes, 256 * 1024, deadline.Token);
            Dictionary<string, string> sums = ParseSha256Sums(System.Text.Encoding.UTF8.GetString(sumsBytes.ToArray()).TrimStart('\uFEFF'));
            if (!sums.TryGetValue(release.AssetFileName!, out string? expected)) { throw new InvalidDataException("В релизе отсутствует контрольная сумма установщика."); }
            if (release.AssetDigest is not null &&
                (!release.AssetDigest.StartsWith("sha256:", StringComparison.Ordinal) || !VerifySha256Hex(release.AssetDigest[7..], expected)))
            { throw new InvalidDataException("Контрольные суммы метаданных релиза не совпадают."); }
            Directory.CreateDirectory(stage);
            if ((File.GetAttributes(stage) & FileAttributes.ReparsePoint) != 0) { throw new IOException("Папка обновления не должна быть ссылкой."); }
            installer = Path.Combine(stage, release.AssetFileName!);
            await using (FileStream output = new(installer, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await DownloadBoundedAsync(release.AssetDownloadUrl!, output, MaxInstallerBytes, deadline.Token); }
            string actual = await ComputeFileSha256HexAsync(installer, deadline.Token);
            if (!VerifySha256Hex(expected, actual)) { throw new InvalidDataException("SHA-256 установщика не совпадает. Обновление отменено."); }
            return new(true, installer, expected, null);
        }
        catch (Exception ex)
        {
            if (installer is not null && File.Exists(installer)) { File.Delete(installer); }
            if (ex is OperationCanceledException && ct.IsCancellationRequested) { throw; }
            string message = ex is OperationCanceledException ? "Истекло время загрузки обновления. Попробуйте позже." : ex.Message;
            _logger?.Warn("SelfUpdater", message);
            return new(false, null, null, message);
        }
    }

    private async Task DownloadBoundedAsync(string url, Stream target, long limit, CancellationToken ct)
    {
        using HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is Uri final && final.Scheme != Uri.UriSchemeHttps)
        { throw new InvalidDataException("Загрузка обновления должна использовать HTTPS."); }
        if (response.Content.Headers.ContentLength > limit) { throw new InvalidDataException("Превышен размер файла обновления."); }
        await using Stream input = await response.Content.ReadAsStreamAsync(ct);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) != 0)
        {
            total += read;
            if (total > limit) { throw new InvalidDataException("Превышен размер файла обновления."); }
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    public void Dispose() => _http.Dispose();
}
