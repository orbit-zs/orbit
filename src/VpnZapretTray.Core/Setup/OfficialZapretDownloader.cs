using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using VpnZapretTray.Core.Strategies;

namespace VpnZapretTray.Core.Setup;

public sealed record ZapretPackage(string Directory, string Version, string Sha256);

/// <summary>Downloads only official release assets, requires the GitHub asset digest, and never executes archive content.</summary>
public sealed class OfficialZapretDownloader(HttpClient http, TimeSpan? overallTimeout = null)
{
    public const string ReleaseApi = "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest";
    private const string AssetPrefix = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/";
    public const string StableVersion = "1.10.4";
    public const string StableAsset = AssetPrefix + "1.10.4/zapret-discord-youtube-1.10.4.zip";
    public const string StableDigest = "sha256:291af673bd0238506f9548e0e94ca0abf244000f4c9a06960544fb01c5f97b34";
    private const int MaxArchiveBytes = 64 * 1024 * 1024;

    public async Task<ZapretPackage> DownloadAsync(string stagingDirectory, CancellationToken ct = default)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(overallTimeout ?? TimeSpan.FromMinutes(3));
        try
        {
            return await DownloadCoreAsync(stagingDirectory, deadline.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Загрузка Zapret заняла слишком много времени. Проверьте соединение и настройки прокси, затем повторите установку.", ex);
        }
    }

    private async Task<ZapretPackage> DownloadCoreAsync(string stagingDirectory, CancellationToken ct)
    {
        (string version, string url, string digest) = await GetReleaseAsync(ct);
        if (!url.StartsWith(AssetPrefix, StringComparison.Ordinal) ||
            !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Host != "github.com" ||
            !uri.AbsoluteUri.StartsWith(AssetPrefix, StringComparison.Ordinal) || uri.UserInfo.Length != 0 ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71)
        {
            throw new InvalidDataException("Не удалось подтвердить источник и SHA-256 официального архива Zapret.");
        }
        byte[] expected = Convert.FromHexString(digest[7..]);
        using HttpResponseMessage download = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        download.EnsureSuccessStatusCode();
        if (download.RequestMessage?.RequestUri is Uri finalUri && finalUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException("Загрузка Zapret должна использовать HTTPS.");
        }
        await using Stream input = await download.Content.ReadAsStreamAsync(ct);
        using MemoryStream archiveBytes = new();
        await CopyBoundedAsync(input, archiveBytes, MaxArchiveBytes, ct);
        byte[] actual = SHA256.HashData(archiveBytes.GetBuffer().AsSpan(0, checked((int)archiveBytes.Length)));
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            throw new InvalidDataException("SHA-256 архива Zapret не совпадает. Установка отменена.");
        }
        if (Directory.Exists(stagingDirectory) && Directory.EnumerateFileSystemEntries(stagingDirectory).Any())
        {
            throw new InvalidOperationException("Папка подготовки должна быть пустой.");
        }
        Directory.CreateDirectory(stagingDirectory);
        if ((File.GetAttributes(stagingDirectory) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Папка подготовки не должна быть ссылкой.");
        }
        archiveBytes.Position = 0;
        await ExtractAsync(archiveBytes, stagingDirectory, ct);
        string[] roots = Directory.GetFiles(stagingDirectory, "service.bat", SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName).OfType<string>()
            .Where(d => ZapretEngineLocator.HasEngineBinary(d)).ToArray();
        if (roots.Length != 1)
        {
            throw new InvalidDataException("Архив не содержит однозначной установки Zapret (service.bat и bin/winws.exe или bin/winws2.exe).");
        }
        // Upstream service.bat normally creates these optional user lists on first run.
        // Our installer prepares them directly instead of executing a batch script elevated.
        string lists = Path.Combine(roots[0], "lists");
        Directory.CreateDirectory(lists);
        foreach (string name in new[] { "list-general-user.txt", "list-exclude-user.txt", "ipset-exclude-user.txt" })
        {
            string path = Path.Combine(lists, name);
            if (!File.Exists(path))
            {
                using FileStream empty = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
        }
        return new ZapretPackage(roots[0], version,
            Convert.ToHexString(actual).ToLowerInvariant());
    }

    private async Task<(string Version, string Url, string Digest)> GetReleaseAsync(CancellationToken ct)
    {
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, ReleaseApi);
            request.Headers.UserAgent.ParseAdd("ORBIT-Setup/2.0");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using HttpResponseMessage manifest = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (manifest.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests)
            {
                return (StableVersion, StableAsset, StableDigest);
            }
            manifest.EnsureSuccessStatusCode();
            await using Stream manifestStream = await manifest.Content.ReadAsStreamAsync(ct);
            using MemoryStream manifestBytes = new();
            await CopyBoundedAsync(manifestStream, manifestBytes, 2 * 1024 * 1024, ct);
            using JsonDocument release = JsonDocument.Parse(manifestBytes.ToArray());
            JsonElement asset = release.RootElement.GetProperty("assets").EnumerateArray().FirstOrDefault(a =>
                (a.GetProperty("name").GetString() ?? "").StartsWith("zapret-discord-youtube-", StringComparison.Ordinal) &&
                (a.GetProperty("name").GetString() ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            if (asset.ValueKind == JsonValueKind.Undefined)
            {
                throw new InvalidDataException("В официальном релизе Zapret не найден ZIP-архив.");
            }
            return (release.RootElement.GetProperty("tag_name").GetString() ?? "",
                asset.GetProperty("browser_download_url").GetString() ?? "",
                asset.TryGetProperty("digest", out JsonElement value) ? value.GetString() ?? "" : "");
        }
        catch (HttpRequestException)
        {
            return (StableVersion, StableAsset, StableDigest);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (StableVersion, StableAsset, StableDigest);
        }
    }

    internal static async Task ExtractAsync(Stream input, string destination, CancellationToken ct)
    {
        using ZipArchive archive = new(input, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > 8192)
        {
            throw new InvalidDataException("Слишком много файлов в архиве Zapret.");
        }
        string root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            int kind = (entry.ExternalAttributes >> 16) & 0xF000;
            if (name.Contains(':', StringComparison.Ordinal) || name.StartsWith('/') ||
                name.TrimEnd('/').Split('/').Any(IsUnsafeSegment) || kind == 0xA000 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Недопустимый путь или ссылка в архиве Zapret.");
            }
            string target = Path.GetFullPath(Path.Combine(destination, name));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !paths.Add(target))
            {
                throw new InvalidDataException("Путь архива выходит за папку подготовки или повторяется.");
            }
            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            total = checked(total + entry.Length);
            if (total > 256 * 1024 * 1024 || entry.Length > MaxArchiveBytes)
            {
                throw new InvalidDataException("Превышен допустимый размер распакованного архива.");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using Stream source = entry.Open();
            await using FileStream output = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await CopyBoundedAsync(source, output, entry.Length, ct);
        }
    }

    private static bool IsUnsafeSegment(string segment)
    {
        if (segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ') ||
            segment.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c, StringComparison.Ordinal)))
        {
            return true;
        }
        string stem = segment.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CLOCK$" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
             stem[3] is >= '1' and <= '9');
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, long limit, CancellationToken ct)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) != 0)
        {
            total += read;
            if (total > limit)
            {
                throw new InvalidDataException("Превышен допустимый размер загрузки.");
            }
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }
}
