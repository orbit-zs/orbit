using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using VpnZapretTray.Core.Setup;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class OfficialZapretDownloaderTests
{
    private sealed class Handler(byte[] zip, string? digest, string assetUrl) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsoluteUri == OfficialZapretDownloader.ReleaseApi)
            {
                string json = JsonSerializer.Serialize(new
                {
                    tag_name = "1.10.4",
                    assets = new[] { new { name = "zapret-discord-youtube-1.10.4.zip", browser_download_url = assetUrl, digest } }
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) });
        }
    }

    private const string OfficialAsset = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/1.10.4/zapret.zip";

    private static byte[] Archive(string? extra = null, bool symlink = false)
    {
        using MemoryStream stream = new();
        using (ZipArchive archive = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string name in new[] { "zapret/service.bat", "zapret/bin/winws.exe", "zapret/general.bat" })
            {
                using StreamWriter writer = new(archive.CreateEntry(name).Open());
                writer.Write("test data, never executed");
            }
            if (extra is not null)
            {
                ZipArchiveEntry entry = archive.CreateEntry(extra);
                if (symlink) { entry.ExternalAttributes = 0xA1FF << 16; }
                using StreamWriter writer = new(entry.Open());
                writer.Write("payload");
            }
        }
        return stream.ToArray();
    }

    private static async Task<ZapretPackage> DownloadAsync(string target, byte[] zip, string? digest = "valid", string url = OfficialAsset)
    {
        string? actualDigest = digest == "valid" ? "sha256:" + Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant() : digest;
        using Handler handler = new(zip, actualDigest, url);
        using HttpClient client = new(handler);
        return await new OfficialZapretDownloader(client).DownloadAsync(target);
    }

    [Fact]
    public async Task VerifiedOfficialArchiveExtractsAndFindsNestedRoot()
    {
        string target = Path.Combine(Path.GetTempPath(), $"orbit-setup-{Guid.NewGuid():N}");
        try
        {
            ZapretPackage result = await DownloadAsync(target, Archive());
            Assert.Equal("1.10.4", result.Version);
            Assert.Equal(Path.Combine(target, "zapret"), result.Directory);
            Assert.True(File.Exists(Path.Combine(result.Directory, "bin", "winws.exe")));
            Assert.Empty(await File.ReadAllTextAsync(Path.Combine(result.Directory, "lists", "list-general-user.txt")));
        }
        finally { if (Directory.Exists(target)) { Directory.Delete(target, recursive: true); } }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sha256:0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task MissingOrTamperedDigestDoesNotExtractFiles(string? digest)
    {
        string target = Path.Combine(Path.GetTempPath(), $"orbit-setup-{Guid.NewGuid():N}");
        await Assert.ThrowsAsync<InvalidDataException>(() => DownloadAsync(target, Archive(), digest));
        Assert.False(Directory.Exists(target));
    }

    [Theory]
    [InlineData("https://example.com/zapret.zip")]
    [InlineData("http://github.com/Flowseal/zapret-discord-youtube/releases/download/1/x.zip")]
    [InlineData("https://github.com/Flowseal/zapret-discord-youtube/releases/download/../../other/x.zip")]
    public async Task RejectsNonOfficialAssetLocation(string url)
    {
        string target = Path.Combine(Path.GetTempPath(), $"orbit-setup-{Guid.NewGuid():N}");
        await Assert.ThrowsAsync<InvalidDataException>(() => DownloadAsync(target, Archive(), url: url));
        Assert.False(Directory.Exists(target));
    }

    [Theory]
    [InlineData("../outside.exe", false)]
    [InlineData("zapret/../../outside.exe", false)]
    [InlineData("zapret/bin/winws.exe:payload", false)]
    [InlineData("zapret/link", true)]
    [InlineData("zapret/BIN/WINWS.EXE", false)]
    [InlineData("zapret/.. /.. /outside.exe", false)]
    [InlineData("zapret/bin/winws.exe.", false)]
    [InlineData("zapret/NUL.txt", false)]
    public async Task RejectsUnsafeArchiveEntries(string extra, bool symlink)
    {
        string target = Path.Combine(Path.GetTempPath(), $"orbit-setup-{Guid.NewGuid():N}");
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => DownloadAsync(target, Archive(extra, symlink)));
        }
        finally { if (Directory.Exists(target)) { Directory.Delete(target, recursive: true); } }
    }

    [Fact]
    public async Task DoesNotOverwriteExistingStagingData()
    {
        string target = Path.Combine(Path.GetTempPath(), $"orbit-setup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(target);
        string sentinel = Path.Combine(target, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "keep");
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => DownloadAsync(target, Archive()));
            Assert.Equal("keep", await File.ReadAllTextAsync(sentinel));
        }
        finally { Directory.Delete(target, recursive: true); }
    }

    [Fact]
    public async Task PreservesUserListProvidedByOfficialArchive()
    {
        string target = Path.Combine(Path.GetTempPath(), $"orbit-setup-{Guid.NewGuid():N}");
        try
        {
            ZapretPackage result = await DownloadAsync(target, Archive("zapret/lists/list-general-user.txt"));
            Assert.Equal("payload", await File.ReadAllTextAsync(Path.Combine(result.Directory, "lists", "list-general-user.txt")));
        }
        finally { if (Directory.Exists(target)) { Directory.Delete(target, recursive: true); } }
    }

    private sealed class ResponseHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task ApiRateLimitUsesPinnedReleaseWithoutRelaxingIntegrityChecks(HttpStatusCode status)
    {
        List<string> requests = [];
        using ResponseHandler handler = new(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            requests.Add(url);
            return url == OfficialZapretDownloader.ReleaseApi
                ? new HttpResponseMessage(status)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Archive()) };
        });
        using HttpClient client = new(handler);
        string target = Path.Combine(Path.GetTempPath(), $"orbit-setup-{Guid.NewGuid():N}");
        await Assert.ThrowsAsync<InvalidDataException>(() => new OfficialZapretDownloader(client).DownloadAsync(target));
        Assert.Equal(new[] { OfficialZapretDownloader.ReleaseApi, OfficialZapretDownloader.StableAsset }, requests);
        Assert.False(Directory.Exists(target));
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task OverallDeadlineAlsoBoundsResponseBodyReads()
    {
        using ResponseHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) });
        using HttpClient client = new(handler);
        string target = Path.Combine(Path.GetTempPath(), $"orbit-setup-{Guid.NewGuid():N}");
        await Assert.ThrowsAsync<TimeoutException>(() => new OfficialZapretDownloader(client, TimeSpan.FromMilliseconds(50)).DownloadAsync(target));
        Assert.False(Directory.Exists(target));
    }
}
