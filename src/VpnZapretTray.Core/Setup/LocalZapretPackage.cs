using System.IO.Compression;
using System.Security.Cryptography;
using VpnZapretTray.Core.Strategies;

namespace VpnZapretTray.Core.Setup;

/// <summary>Snapshots a selected installation with the caller's permissions, without running its scripts.</summary>
public static class LocalZapretPackage
{
    public const int MaxArchiveBytes = 64 * 1024 * 1024;
    private const long MaxExpandedBytes = 256 * 1024 * 1024;

    public static bool IsInstallation(string path) => File.Exists(Path.Combine(path, "service.bat")) &&
        ZapretEngineLocator.HasEngineBinary(path);

    public static async Task<MemoryStream> CreateSnapshotAsync(string directory, CancellationToken ct = default)
    {
        string root = Path.GetFullPath(directory);
        if (!IsInstallation(root)) { throw new InvalidDataException("В выбранной папке нужны service.bat и bin/winws.exe или bin/winws2.exe. Выберите папку вашей сборки Zapret."); }
        MemoryStream snapshot = new();
        try
        {
            long total = 0;
            int count = 0;
            using (ZipArchive archive = new(snapshot, ZipArchiveMode.Create, leaveOpen: true))
            {
                await AddDirectoryAsync(new DirectoryInfo(root));
                async Task AddDirectoryAsync(DirectoryInfo folder)
                {
                    ct.ThrowIfCancellationRequested();
                    if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) { throw new InvalidDataException("В выбранной сборке обнаружена ссылка. Используйте обычную папку без ссылок."); }
                    foreach (FileSystemInfo item in folder.EnumerateFileSystemInfos())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (++count > 8192) { throw new InvalidDataException("Слишком много файлов в выбранной сборке."); }
                        if ((item.Attributes & FileAttributes.ReparsePoint) != 0) { throw new InvalidDataException("Ссылки в выбранной сборке недопустимы."); }
                        string name = Path.GetRelativePath(root, item.FullName).Replace('\\', '/');
                        if (item is DirectoryInfo child)
                        {
                            archive.CreateEntry(name + "/");
                            await AddDirectoryAsync(child);
                            continue;
                        }
                        await using FileStream input = new(item.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (input.Length > MaxArchiveBytes || total + input.Length > MaxExpandedBytes) { throw new InvalidDataException("Выбранная сборка слишком велика для импорта."); }
                        await using Stream output = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
                        byte[] buffer = new byte[81920];
                        int read;
                        long fileBytes = 0;
                        while ((read = await input.ReadAsync(buffer, ct)) != 0)
                        {
                            total += read;
                            fileBytes += read;
                            if (total > MaxExpandedBytes || fileBytes > MaxArchiveBytes || snapshot.Length > MaxArchiveBytes)
                            { throw new InvalidDataException("Превышен размер выбранной сборки."); }
                            await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        }
                    }
                }
            }
            if (snapshot.Length > MaxArchiveBytes) { throw new InvalidDataException("Архив выбранной сборки слишком велик."); }
            snapshot.Position = 0;
            return snapshot;
        }
        catch { snapshot.Dispose(); throw; }
    }

    public static string GetDigest(MemoryStream snapshot) =>
        Convert.ToHexString(SHA256.HashData(snapshot.GetBuffer().AsSpan(0, checked((int)snapshot.Length)))).ToLowerInvariant();

    public static async Task ExtractSnapshotAsync(Stream input, string expectedDigest, string destination, CancellationToken ct = default)
    {
        if (expectedDigest.Length != 64 || !expectedDigest.All(Uri.IsHexDigit)) { throw new InvalidDataException("Некорректная контрольная сумма выбранной сборки."); }
        using MemoryStream snapshot = new();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) != 0)
        {
            if (snapshot.Length + read > MaxArchiveBytes) { throw new InvalidDataException("Превышен размер архива выбранной сборки."); }
            await snapshot.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expectedDigest), Convert.FromHexString(GetDigest(snapshot))))
        { throw new InvalidDataException("Выбранная сборка изменилась во время передачи. Импорт отменён."); }
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
        { throw new InvalidOperationException("Папка подготовки должна быть пустой."); }
        Directory.CreateDirectory(destination);
        if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0) { throw new InvalidDataException("Папка подготовки не должна быть ссылкой."); }
        snapshot.Position = 0;
        await OfficialZapretDownloader.ExtractAsync(snapshot, destination, ct);
        if (!IsInstallation(destination)) { throw new InvalidDataException("Переданная сборка не содержит service.bat и bin/winws.exe или bin/winws2.exe."); }
    }
}
