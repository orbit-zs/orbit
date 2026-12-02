using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.Core.Strategies;

/// <summary>
/// Dry-run validator for zapret .bat strategies.
/// Ensures path confinement, checks referenced hostlist/ipset/fake files exist,
/// verifies winws.exe presence, and rejects dangerous shell metacharacters.
/// </summary>
public sealed class StrategyValidator
{
    private static readonly string[] FilePathFlags =
    [
        "--hostlist=",
        "--hostlist-exclude=",
        "--ipset=",
        "--ipset-exclude=",
        "--dpi-desync-fake-tls=",
        "--dpi-desync-fake-quic=",
        "--dpi-desync-fake-http=",
        "--dpi-desync-fake-unknown=",
        "--dpi-desync-fake-unknown-udp=",
        "--dpi-desync-fake-syndata=",
        "--dpi-desync-fake-wireguard=",
        "--dpi-desync-fake-dht=",
        "--dpi-desync-fake-discord=",
        "--dpi-desync-fake-stun=",
        "--lua-init="
    ];

    private static readonly char[] ForbiddenControlChars = ['\r', '\n', '\0'];
    private static readonly string[] DangerousShellSequences = ["&&", "||", "|", ";", "`", "$(", ">>", ">", "<"];

    private readonly BatStrategyParser _parser;
    private readonly IFileSystem _fileSystem;

    public StrategyValidator(BatStrategyParser? parser = null, IFileSystem? fileSystem = null)
    {
        _fileSystem = fileSystem ?? PhysicalFileSystem.Instance;
        _parser = parser ?? new BatStrategyParser(_fileSystem);
    }

    /// <summary>
    /// Validates that <paramref name="strategyFileName"/> resolves strictly inside <paramref name="zapretDir"/>
    /// without directory traversal.
    /// </summary>
    public static bool IsSafeStrategyFileName(string? strategyFileName)
    {
        if (string.IsNullOrWhiteSpace(strategyFileName))
        {
            return false;
        }

        string trimmed = strategyFileName.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/', StringComparison.Ordinal) ||
            trimmed.Contains('\\', StringComparison.Ordinal) ||
            trimmed.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        return trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    public static bool IsPathInsideDirectory(string candidatePath, string baseDirectory, IFileSystem? fileSystem = null)
    {
        IFileSystem fs = fileSystem ?? PhysicalFileSystem.Instance;
        try
        {
            string fullBase = fs.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string fullCandidate = fs.GetFullPath(candidatePath);
            return fullCandidate.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public StrategyValidationResult Validate(string strategyPath, string zapretDir)
    {
        List<string> errors = [];
        List<string> warnings = [];
        List<string> referencedFiles = [];
        string strategyName = Path.GetFileName(strategyPath);

        if (string.IsNullOrWhiteSpace(zapretDir) || !_fileSystem.DirectoryExists(zapretDir))
        {
            errors.Add("Zapret directory does not exist.");
            return new StrategyValidationResult(strategyName, strategyPath, false, null, errors, warnings, referencedFiles);
        }

        if (!IsPathInsideDirectory(strategyPath, zapretDir, _fileSystem))
        {
            errors.Add("Strategy file path escapes the configured zapret directory.");
            return new StrategyValidationResult(strategyName, strategyPath, false, null, errors, warnings, referencedFiles);
        }

        if (!_fileSystem.FileExists(strategyPath))
        {
            errors.Add($"Strategy file not found: {strategyName}");
            return new StrategyValidationResult(strategyName, strategyPath, false, null, errors, warnings, referencedFiles);
        }

        ParsedStrategy parsed;
        try
        {
            parsed = _parser.ParseFile(strategyPath, zapretDir);
        }
        catch (Exception ex)
        {
            errors.Add($"Failed to parse strategy: {ex.Message}");
            return new StrategyValidationResult(strategyName, strategyPath, false, null, errors, warnings, referencedFiles);
        }

        string? enginePath = ZapretEngineLocator.ResolveEnginePath(zapretDir, _fileSystem, parsed.EngineExecutable);
        if (enginePath is null || !Path.GetFileName(enginePath).Equals(parsed.EngineExecutable, StringComparison.OrdinalIgnoreCase))
        {
            string expectedPath = Path.Combine(zapretDir, "bin", parsed.EngineExecutable);
            errors.Add($"{parsed.EngineExecutable} not found at {expectedPath}");
        }

        if (parsed.Tokens.Count == 0)
        {
            errors.Add($"Parsed {parsed.EngineExecutable} argument list is empty.");
        }

        if (parsed.RawArguments.IndexOfAny(ForbiddenControlChars) >= 0)
        {
            errors.Add("Parsed arguments contain illegal control characters.");
        }

        foreach (string token in parsed.Tokens)
        {
            CheckTokenSafety(token, errors);
            CheckReferencedFile(token, referencedFiles, errors);
        }

        if (parsed.UnresolvedVariables.Count > 0)
        {
            warnings.Add($"Unresolved batch variables stripped: {string.Join(", ", parsed.UnresolvedVariables)}");
        }

        bool hasFilter = parsed.Tokens.Any(t =>
            t.StartsWith("--wf-tcp=", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("--wf-tcp-out=", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("--wf-udp=", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("--wf-udp-out=", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("--wf-l3=", StringComparison.OrdinalIgnoreCase));

        if (!hasFilter)
        {
            warnings.Add("No WinDivert packet filter (--wf-tcp/--wf-tcp-out/--wf-udp/--wf-udp-out/--wf-l3) detected in strategy.");
        }

        return new StrategyValidationResult(
            strategyName,
            strategyPath,
            errors.Count == 0,
            parsed.RawArguments,
            errors,
            warnings,
            referencedFiles,
            parsed.EngineExecutable);
    }

    private static void CheckTokenSafety(string token, List<string> errors)
    {
        // Strip quotes to inspect raw payload
        string unquoted = token.Replace("\"", string.Empty, StringComparison.Ordinal);
        foreach (string seq in DangerousShellSequences)
        {
            if (unquoted.Contains(seq, StringComparison.Ordinal))
            {
                errors.Add($"Potentially unsafe shell sequence '{seq}' detected in token '{token}'.");
            }
        }
    }

    private void CheckReferencedFile(string token, List<string> referencedFiles, List<string> errors)
    {
        foreach (string flag in FilePathFlags)
        {
            if (!token.StartsWith(flag, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string rawVal = token[flag.Length..].TrimStart('@').Trim('"');
            if (string.IsNullOrWhiteSpace(rawVal))
            {
                continue;
            }

            // Special winws literals for fake payloads: "!", "0x...", "^!", "+..."
            if (rawVal == "!" ||
                rawVal.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                rawVal.StartsWith('+') ||
                rawVal.StartsWith('!'))
            {
                return;
            }

            // Strip optional winws modifier suffixes like ":mod=..." or "+sni=..."
            string filePart = rawVal;
            int modIdx = filePart.IndexOf(':', StringComparison.Ordinal);
            // Preserve drive letter colon on Windows (e.g. C:\...)
            if (modIdx == 1 && filePart.Length > 2 && (filePart[2] == '\\' || filePart[2] == '/'))
            {
                modIdx = filePart.IndexOf(':', 2);
            }

            if (modIdx > 0)
            {
                filePart = filePart[..modIdx];
            }

            if (string.IsNullOrWhiteSpace(filePart))
            {
                return;
            }

            referencedFiles.Add(filePart);

            if (!_fileSystem.FileExists(filePart))
            {
                errors.Add($"Referenced file does not exist: {filePart}");
            }

            return;
        }
    }
}
