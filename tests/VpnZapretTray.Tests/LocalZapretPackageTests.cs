using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Pipes;
using System.Security.Cryptography;
using VpnZapretTray.Core.Setup;
using VpnZapretTray.Ipc;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class LocalZapretPackageTests
{
    [Fact]
    public async Task OldCoreCustomStrategyAndUserListsArePreservedExactly()
    {
        string work = NewWork();
        try
        {
            string source = Path.Combine(work, "source");
            CreateInstallation(source);
            using MemoryStream snapshot = await LocalZapretPackage.CreateSnapshotAsync(source);
            string target = Path.Combine(work, "target");
            await LocalZapretPackage.ExtractSnapshotAsync(snapshot, LocalZapretPackage.GetDigest(snapshot), target);
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                Assert.Equal(await File.ReadAllBytesAsync(file), await File.ReadAllBytesAsync(Path.Combine(target, Path.GetRelativePath(source, file))));
            }
            Assert.Equal(Directory.GetFiles(source, "*", SearchOption.AllDirectories).Length,
                Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length);
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    [Fact]
    public async Task DigestMismatchDoesNotCreateDestination()
    {
        string work = NewWork();
        try
        {
            CreateInstallation(work);
            using MemoryStream snapshot = await LocalZapretPackage.CreateSnapshotAsync(work);
            string target = Path.Combine(work, "target");
            await Assert.ThrowsAsync<InvalidDataException>(() => LocalZapretPackage.ExtractSnapshotAsync(snapshot, new string('0', 64), target));
            Assert.False(Directory.Exists(target));
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    [Fact]
    public async Task MissingRuntimeFailsBeforeCreatingSnapshot()
    {
        string work = NewWork();
        try { await Assert.ThrowsAsync<InvalidDataException>(() => LocalZapretPackage.CreateSnapshotAsync(work)); }
        finally { Directory.Delete(work, recursive: true); }
    }

    [Theory]
    [InlineData("../outside.txt", false)]
    [InlineData("C:/outside.txt", false)]
    [InlineData("bin/link.exe", true)]
    public async Task ImportedArchiveRejectsTraversalAndLinks(string name, bool link)
    {
        string work = NewWork();
        try
        {
            using MemoryStream snapshot = new();
            using (ZipArchive archive = new(snapshot, ZipArchiveMode.Create, leaveOpen: true))
            {
                ZipArchiveEntry entry = archive.CreateEntry(name);
                if (link) { entry.ExternalAttributes = 0xA1FF << 16; }
            }
            snapshot.Position = 0;
            await Assert.ThrowsAsync<InvalidDataException>(() => LocalZapretPackage.ExtractSnapshotAsync(snapshot,
                LocalZapretPackage.GetDigest(snapshot), Path.Combine(work, "target")));
            Assert.False(File.Exists(Path.Combine(work, "outside.txt")));
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    [Fact]
    public async Task ExistingDestinationIsNeverOverwritten()
    {
        string work = NewWork();
        try
        {
            CreateInstallation(work);
            using MemoryStream snapshot = await LocalZapretPackage.CreateSnapshotAsync(work);
            await Assert.ThrowsAsync<InvalidOperationException>(() => LocalZapretPackage.ExtractSnapshotAsync(snapshot,
                LocalZapretPackage.GetDigest(snapshot), work));
            Assert.Equal("custom settings", await File.ReadAllTextAsync(Path.Combine(work, "lists", "list-general-user.txt")));
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    [Fact]
    public async Task PipeTransfersSelectedBytesAndWaitsForImportAcknowledgement()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        string name = ZapretImportPipe.CreateName();
        await using NamedPipeServerStream server = ZapretImportPipe.CreateServer(name);
        using MemoryStream source = new();
        byte[] expected = RandomNumberGenerator.GetBytes(256 * 1024);
        source.Write(expected);
        Task send = ZapretImportPipe.SendAsync(server, source, deadline.Token);
        await using NamedPipeClientStream client = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        using MemoryStream received = await ZapretImportPipe.ReceiveAsync(client, deadline.Token);
        Assert.Equal(expected, received.ToArray());
        Assert.False(send.IsCompleted);
        await client.WriteAsync(new byte[] { 1 }, deadline.Token);
        await client.FlushAsync(deadline.Token);
        await send;
    }

    [Fact]
    public async Task PipeRejectsOversizedPayloadBeforeAllocatingIt()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        string name = ZapretImportPipe.CreateName();
        await using NamedPipeServerStream server = ZapretImportPipe.CreateServer(name);
        Task connection = server.WaitForConnectionAsync(deadline.Token);
        await using NamedPipeClientStream client = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        Task<MemoryStream> receive = ZapretImportPipe.ReceiveAsync(client, deadline.Token);
        await connection;
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, LocalZapretPackage.MaxArchiveBytes + 1);
        await server.WriteAsync(length, deadline.Token);
        await server.FlushAsync(deadline.Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => receive);
    }

    private static string NewWork()
    {
        string work = Path.Combine(Path.GetTempPath(), $"orbit-local-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        return work;
    }

    private static void CreateInstallation(string path)
    {
        Directory.CreateDirectory(Path.Combine(path, "bin"));
        Directory.CreateDirectory(Path.Combine(path, "lists"));
        Directory.CreateDirectory(Path.Combine(path, "empty"));
        File.WriteAllBytes(Path.Combine(path, "bin", "winws.exe"), [1, 10, 3, 0]);
        File.WriteAllText(Path.Combine(path, "service.bat"), "not executed");
        File.WriteAllText(Path.Combine(path, "general (UFANET CUSTOM).bat"), "custom strategy");
        File.WriteAllText(Path.Combine(path, "lists", "list-general-user.txt"), "custom settings");
    }
}
