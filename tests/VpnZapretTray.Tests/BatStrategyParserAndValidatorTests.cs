using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Strategies;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class BatStrategyParserAndValidatorTests
{
    private sealed class InMemoryFileSystem : IFileSystem
    {
        private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);

        public void AddDir(string path) => _dirs.Add(Normalize(path));

        public void AddFile(string path, string content = "")
        {
            string norm = Normalize(path);
            _files[norm] = content;
            string? dir = Path.GetDirectoryName(norm);
            while (!string.IsNullOrEmpty(dir))
            {
                _dirs.Add(dir);
                dir = Path.GetDirectoryName(dir);
            }
        }

        public bool FileExists(string path) => _files.ContainsKey(Normalize(path));
        public bool DirectoryExists(string path) => _dirs.Contains(Normalize(path));
        public string ReadAllText(string path) => _files[Normalize(path)];
        public string[] ReadAllLines(string path) => _files[Normalize(path)].Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        public IEnumerable<string> GetFiles(string directory, string searchPattern) => Array.Empty<string>();
        public string GetFullPath(string path) => Normalize(path);

        private static string Normalize(string path) =>
            Path.GetFullPath(path.Replace('\\', Path.DirectorySeparatorChar));
    }

    [Fact]
    public void ParseContent_HandlesLineContinuation_Comments_SetVariables_AndCaretEscaping()
    {
        InMemoryFileSystem fs = new();
        string dir = Path.Combine(Path.GetTempPath(), "zapret-test");
        fs.AddFile(Path.Combine(dir, "utils", "game_filter.enabled"), "mode=tcp\ntcp=2000-5000\nudp=6000-7000");

        string bat = """
            @echo off
            rem Comment with winws.exe that must be ignored
            :: Another comment with winws.exe
            set "CUSTOM_FAKE=%BIN%tls_clienthello_www_google_com.bin"
            set EXTRA_PORT=8443
            start "zapret: general" /min "%BIN%winws.exe" ^
              --wf-tcp=80,443,%EXTRA_PORT%,%GameFilterTCP% ^
              --wf-udp=443,%GameFilterUDP% ^
              --filter-tcp=443 --hostlist="%LISTS%list-general.txt" ^
              --dpi-desync=fake --dpi-desync-fake-tls=^! ^
              --dpi-desync-fake-quic="%CUSTOM_FAKE%"
            """;

        BatStrategyParser parser = new(fs);
        ParsedStrategy parsed = parser.ParseContent(bat, "general.bat", Path.Combine(dir, "general.bat"), dir);

        Assert.Contains("--wf-tcp=80,443,8443,2000-5000", parsed.Tokens);
        Assert.Contains("--wf-udp=443,12", parsed.Tokens);
        Assert.Contains("--dpi-desync-fake-tls=!", parsed.Tokens);
        Assert.Contains(parsed.Tokens, t => t.StartsWith("--dpi-desync-fake-quic=", StringComparison.Ordinal) && t.Contains("tls_clienthello_www_google_com.bin", StringComparison.Ordinal));
        Assert.DoesNotContain(parsed.Tokens, t => t.Contains("Comment", StringComparison.Ordinal));
    }

    [Fact]
    public void ParseContent_HandlesGameFilterAllAndDelayedExpansion()
    {
        InMemoryFileSystem fs = new();
        string dir = Path.Combine(Path.GetTempPath(), "zapret-gf");
        fs.AddFile(Path.Combine(dir, "utils", "game_filter.enabled"), "mode=all\ntcp=1024-65535\nudp=1024-65535");

        string bat = """
            set "MY_MODE=multisplit"
            "%BIN%winws.exe" --wf-tcp=443,%GameFilterTCP% --wf-udp=443,%GameFilterUDP% --dpi-desync=!MY_MODE!
            """;

        BatStrategyParser parser = new(fs);
        ParsedStrategy parsed = parser.ParseContent(bat, "alt.bat", Path.Combine(dir, "alt.bat"), dir);

        Assert.Contains("--wf-tcp=443,1024-65535", parsed.Tokens);
        Assert.Contains("--wf-udp=443,1024-65535", parsed.Tokens);
        Assert.Contains("--dpi-desync=multisplit", parsed.Tokens);
    }

    [Fact]
    public void ParseContent_ThrowsWhenWinwsMissing()
    {
        BatStrategyParser parser = new();
        Assert.Throws<FormatException>(() =>
            parser.ParseContent("@echo off\necho hello", "broken.bat", "/tmp/broken.bat", "/tmp"));
    }

    [Fact]
    public void Validator_PassesValidDryRun_AndChecksAllReferencedFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vzt-val-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, "bin"));
            Directory.CreateDirectory(Path.Combine(tempDir, "lists"));
            File.WriteAllText(Path.Combine(tempDir, "bin", "winws.exe"), "stub");
            File.WriteAllText(Path.Combine(tempDir, "bin", "quic.bin"), "stub");
            File.WriteAllText(Path.Combine(tempDir, "lists", "list-general.txt"), "youtube.com");

            string stratPath = Path.Combine(tempDir, "general.bat");
            File.WriteAllText(stratPath, """
                @echo off
                "%BIN%winws.exe" --wf-tcp=443 --hostlist="%LISTS%list-general.txt" --dpi-desync-fake-tls=^! --dpi-desync-fake-quic="%BIN%quic.bin"
                """);

            StrategyValidator validator = new();
            StrategyValidationResult res = validator.Validate(stratPath, tempDir);

            Assert.True(res.IsValid, string.Join("; ", res.Errors));
            Assert.Equal(2, res.ReferencedFiles.Count);
            Assert.Empty(res.Errors);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Validator_FailsOnMissingHostlist_AndShellInjection_AndPathTraversal()
    {
        Assert.False(StrategyValidator.IsSafeStrategyFileName(@"..\evil.bat"));
        Assert.False(StrategyValidator.IsSafeStrategyFileName("sub/file.bat"));
        Assert.True(StrategyValidator.IsSafeStrategyFileName("general (ALT2).bat"));

        string tempDir = Path.Combine(Path.GetTempPath(), $"vzt-bad-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, "bin"));
            File.WriteAllText(Path.Combine(tempDir, "bin", "winws.exe"), "stub");

            string stratPath = Path.Combine(tempDir, "bad.bat");
            File.WriteAllText(stratPath, """
                "%BIN%winws.exe" --wf-tcp=443 --hostlist="%LISTS%missing.txt" --dpi-desync=fake && calc.exe
                """);

            StrategyValidator validator = new();
            StrategyValidationResult res = validator.Validate(stratPath, tempDir);

            Assert.False(res.IsValid);
            Assert.Contains(res.Errors, e => e.Contains("does not exist", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(res.Errors, e => e.Contains("unsafe shell sequence", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ParseAndValidate_SupportsWinws2LuaAndYoutubeWsOptions()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vzt-v2-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, "bin"));
            Directory.CreateDirectory(Path.Combine(tempDir, "lists"));
            Directory.CreateDirectory(Path.Combine(tempDir, "lua"));
            File.WriteAllText(Path.Combine(tempDir, "bin", "winws2.exe"), "stub");
            File.WriteAllText(Path.Combine(tempDir, "lists", "list-general.txt"), "youtube.com");
            File.WriteAllText(Path.Combine(tempDir, "lua", "blobs.lua"), "-- blobs");
            File.WriteAllText(Path.Combine(tempDir, "lua", "wssize-compensate.lua"), "-- ws");
            File.WriteAllText(Path.Combine(tempDir, "lua", "wssize-retry.lua"), "-- retry");

            string stratPath = Path.Combine(tempDir, "general.bat");
            File.WriteAllText(stratPath, """
                @echo off
                set "BIN=%~dp0bin\"
                set "LISTS=%~dp0lists\"
                set "LUA=%~dp0lua\"
                start "zapret: general" /min "%BIN%winws2.exe" --wf-tcp-out=80,443,%GameFilterTCP% %YoutubeWSOptions% ^
                --lua-init=@"%LUA%blobs.lua" ^
                %YoutubeWSProfile% ^
                --filter-tcp=443 --hostlist="%LISTS%list-general.txt" --lua-desync=multisplit:pos=1
                """);

            BatStrategyParser parser = new();
            ParsedStrategy parsed = parser.ParseFile(stratPath, tempDir);
            Assert.Equal("winws2.exe", parsed.EngineExecutable);
            Assert.Contains(parsed.Tokens, t => t.StartsWith("--lua-init=@", StringComparison.Ordinal) && t.Contains("blobs.lua", StringComparison.Ordinal));
            Assert.Contains(parsed.Tokens, t => t.StartsWith("--wf-tcp-out=", StringComparison.Ordinal));

            StrategyValidator validator = new();
            StrategyValidationResult res = validator.Validate(stratPath, tempDir);
            Assert.True(res.IsValid, string.Join("; ", res.Errors));
            Assert.Equal("winws2.exe", res.EngineExecutable);
            Assert.Empty(res.Warnings);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
