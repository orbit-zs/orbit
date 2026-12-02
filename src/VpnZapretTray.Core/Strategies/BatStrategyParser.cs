using System.Text;
using System.Text.RegularExpressions;
using VpnZapretTray.Core.Abstractions;

namespace VpnZapretTray.Core.Strategies;

public sealed record ParsedStrategy(
    string StrategyName,
    string StrategyPath,
    string RawArguments,
    IReadOnlyList<string> Tokens,
    IReadOnlyDictionary<string, string> ResolvedVariables,
    IReadOnlyList<string> UnresolvedVariables,
    string EngineExecutable = ZapretEngineLocator.PrimaryV1Executable);

public static class ZapretEngineLocator
{
    public const string PrimaryV1Executable = "winws.exe";
    public const string PrimaryV2Executable = "winws2.exe";

    public static string? ResolveEnginePath(string? zapretDir, IFileSystem? fileSystem = null, string? preferredExecutable = null)
    {
        if (string.IsNullOrWhiteSpace(zapretDir))
        {
            return null;
        }

        IFileSystem fs = fileSystem ?? PhysicalFileSystem.Instance;
        if (!string.IsNullOrWhiteSpace(preferredExecutable))
        {
            string preferred = Path.Combine(zapretDir, "bin", preferredExecutable);
            if (fs.FileExists(preferred))
            {
                return preferred;
            }
        }

        string v2 = Path.Combine(zapretDir, "bin", PrimaryV2Executable);
        if (fs.FileExists(v2))
        {
            return v2;
        }

        string v1 = Path.Combine(zapretDir, "bin", PrimaryV1Executable);
        return fs.FileExists(v1) ? v1 : null;
    }

    public static bool HasEngineBinary(string? zapretDir, IFileSystem? fileSystem = null) =>
        ResolveEnginePath(zapretDir, fileSystem) is not null;
}

/// <summary>
/// Robust, OS-independent parser for zapret-discord-youtube .bat strategy scripts.
/// Supports caret line continuations (^), REM/:: comments, SET variable declarations,
/// nested %VAR% and !VAR! expansion with cycle detection, game_filter.enabled,
/// batch caret escaping (^!), and Windows command-line tokenization.
/// </summary>
public sealed partial class BatStrategyParser
{
    private const int MaxExpansionDepth = 8;

    private readonly IFileSystem _fileSystem;

    public BatStrategyParser(IFileSystem? fileSystem = null)
    {
        _fileSystem = fileSystem ?? PhysicalFileSystem.Instance;
    }

    [GeneratedRegex(@"^\s*set\s+""(?<name>[A-Za-z_][A-Za-z0-9_]*)=(?<value>[^""]*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuotedSetRegex();

    [GeneratedRegex(@"^\s*set\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)=(?<value>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnquotedSetRegex();

    [GeneratedRegex(@"%([A-Za-z0-9_~-]+)%", RegexOptions.CultureInvariant)]
    private static partial Regex PercentVarRegex();

    [GeneratedRegex(@"!([A-Za-z_][A-Za-z0-9_]*)!", RegexOptions.CultureInvariant)]
    private static partial Regex DelayedVarRegex();

    public ParsedStrategy ParseFile(string batPath, string zapretDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(zapretDir);

        if (!_fileSystem.FileExists(batPath))
        {
            throw new FileNotFoundException($"Strategy file not found: {batPath}", batPath);
        }

        string content = _fileSystem.ReadAllText(batPath);
        return ParseContent(content, Path.GetFileName(batPath), batPath, zapretDir);
    }

    public ParsedStrategy ParseContent(string batContent, string strategyName, string strategyPath, string zapretDir)
    {
        ArgumentNullException.ThrowIfNull(batContent);
        ArgumentException.ThrowIfNullOrWhiteSpace(zapretDir);

        string normalizedDir = zapretDir.Trim().Trim('"').TrimEnd('\\', '/');
        Dictionary<string, string> variables = BuildBaseVariables(normalizedDir);

        List<string> logicalLines = JoinContinuedLines(batContent);

        string? winwsTail = null;
        string engineExecutable = ZapretEngineLocator.PrimaryV1Executable;
        foreach (string logical in logicalLines)
        {
            string trimmed = logical.Trim();
            if (trimmed.Length == 0 ||
                trimmed.StartsWith("::", StringComparison.Ordinal) ||
                trimmed.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("rem", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryExtractSetVariable(trimmed, out string varName, out string varValue))
            {
                // Expand already known variables inside the RHS
                string expandedValue = ExpandVariables(varValue, variables, out _);
                variables[varName] = expandedValue;
                continue;
            }

            // Look for winws2.exe or winws.exe command line
            int idxV2 = logical.IndexOf(ZapretEngineLocator.PrimaryV2Executable, StringComparison.OrdinalIgnoreCase);
            int idxV1 = logical.IndexOf(ZapretEngineLocator.PrimaryV1Executable, StringComparison.OrdinalIgnoreCase);
            int idx = idxV2 >= 0 ? idxV2 : idxV1;
            if (idx >= 0)
            {
                engineExecutable = idxV2 >= 0
                    ? ZapretEngineLocator.PrimaryV2Executable
                    : ZapretEngineLocator.PrimaryV1Executable;
                int tailStart = idx + engineExecutable.Length;
                if (tailStart < logical.Length && logical[tailStart] == '"')
                {
                    tailStart++;
                }

                winwsTail = logical[tailStart..];
                break;
            }
        }

        if (winwsTail is null)
        {
            throw new FormatException($"Strategy '{strategyName}' does not contain a winws.exe or winws2.exe launch command.");
        }

        string expandedTail = ExpandVariables(winwsTail, variables, out HashSet<string> unresolved);

        // Strip any remaining unknown %VAR% placeholders (preserve empty semantics matching service.bat)
        expandedTail = PercentVarRegex().Replace(expandedTail, string.Empty);

        // Unescape batch caret sequences (^!, ^&, etc.)
        expandedTail = UnescapeCarets(expandedTail);

        List<string> rawTokens = Tokenize(expandedTail);
        List<string> normalizedTokens = new(rawTokens.Count);

        foreach (string token in rawTokens)
        {
            string norm = NormalizeToken(token, normalizedDir);
            if (norm.Length > 0)
            {
                normalizedTokens.Add(norm);
            }
        }

        string args = string.Join(' ', normalizedTokens);

        return new ParsedStrategy(
            strategyName,
            strategyPath,
            args,
            normalizedTokens,
            variables,
            unresolved.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToArray(),
            engineExecutable);
    }

    private Dictionary<string, string> BuildBaseVariables(string dir)
    {
        char sep = dir.Contains('\\', StringComparison.Ordinal) ? '\\' : Path.DirectorySeparatorChar;
        string dirWithSep = dir + sep;
        string binDir = dirWithSep + "bin" + sep;
        string listsDir = dirWithSep + "lists" + sep;
        string luaDir = dirWithSep + "lua" + sep;

        (string gameTcp, string gameUdp) = ReadGameFilter(dir);
        (string youtubeWsOptions, string youtubeWsProfile) = ReadYoutubeWsSettings(dir, luaDir);

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["~dp0"] = dirWithSep,
            ["BIN"] = binDir,
            ["LISTS"] = listsDir,
            ["LUA"] = luaDir,
            ["GameFilterTCP"] = gameTcp,
            ["GameFilterUDP"] = gameUdp,
            ["GameFilter"] = gameTcp,
            ["YoutubeWSOptions"] = youtubeWsOptions,
            ["YoutubeWSProfile"] = youtubeWsProfile
        };
    }

    private (string Options, string Profile) ReadYoutubeWsSettings(string dir, string luaDirWithSep)
    {
        string requestedMode = "ws-disorder";
        try
        {
            string flagPath = Path.Combine(dir, "utils", "youtube_ws.enabled");
            if (_fileSystem.FileExists(flagPath))
            {
                foreach (string line in _fileSystem.ReadAllLines(flagPath))
                {
                    int eq = line.IndexOf('=', StringComparison.Ordinal);
                    if (eq > 0 && line[..eq].Trim().Equals("mode", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = line[(eq + 1)..].Trim().ToLowerInvariant();
                        if (value.Length > 0)
                        {
                            requestedMode = value;
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back to default ws-disorder
        }

        if (requestedMode == "disabled")
        {
            return (string.Empty, string.Empty);
        }

        (string actions, string extra) = requestedMode switch
        {
            "ws-fake" => (
                "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero",
                "--blob=gz:0x00000000"),
            "ws-disorder2" => ("--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero", string.Empty),
            _ => ("--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero", string.Empty)
        };

        string options = $"--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"{luaDirWithSep}wssize-compensate.lua\" --lua-init=@\"{luaDirWithSep}wssize-retry.lua\"";
        if (!string.IsNullOrEmpty(extra))
        {
            options = $"{options} {extra}";
        }

        string profile = $"--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello {actions} --new";
        return (options, profile);
    }

    private (string Tcp, string Udp) ReadGameFilter(string dir)
    {
        string tcp = "12";
        string udp = "12";

        try
        {
            string flagPath = Path.Combine(dir, "utils", "game_filter.enabled");
            if (!_fileSystem.FileExists(flagPath))
            {
                return (tcp, udp);
            }

            string mode = "disabled";
            string tcpRange = "1024-65535";
            string udpRange = "1024-65535";

            foreach (string line in _fileSystem.ReadAllLines(flagPath))
            {
                int eq = line.IndexOf('=', StringComparison.Ordinal);
                if (eq <= 0)
                {
                    continue;
                }

                string key = line[..eq].Trim().ToLowerInvariant();
                string value = line[(eq + 1)..].Trim();

                if (key == "mode")
                {
                    mode = value.ToLowerInvariant();
                }
                else if (key == "tcp" && value.Length > 0)
                {
                    tcpRange = value;
                }
                else if (key == "udp" && value.Length > 0)
                {
                    udpRange = value;
                }
            }

            if (mode == "all")
            {
                return (tcpRange, udpRange);
            }

            if (mode == "tcp")
            {
                return (tcpRange, udp);
            }

            if (mode == "udp")
            {
                return (tcp, udpRange);
            }
        }
        catch
        {
            // Fallback to default game filter ports
        }

        return (tcp, udp);
    }

    internal static List<string> JoinContinuedLines(string content)
    {
        string[] raw = content.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        List<string> logical = new(raw.Length);
        StringBuilder current = new();

        foreach (string line in raw)
        {
            string trimmedEnd = line.TrimEnd();

            // Check if line ends with an unescaped caret (odd number of trailing '^')
            int trailingCarets = 0;
            for (int i = trimmedEnd.Length - 1; i >= 0 && trimmedEnd[i] == '^'; i--)
            {
                trailingCarets++;
            }

            if (trailingCarets % 2 == 1)
            {
                current.Append(trimmedEnd[..^1]);
                current.Append(' ');
            }
            else
            {
                current.Append(trimmedEnd);
                logical.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            logical.Add(current.ToString());
        }

        return logical;
    }

    private static bool TryExtractSetVariable(string line, out string name, out string value)
    {
        name = string.Empty;
        value = string.Empty;

        // Ignore setlocal / set /a / set /p
        if (!line.StartsWith("set ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Match quoted = QuotedSetRegex().Match(line);
        if (quoted.Success)
        {
            name = quoted.Groups["name"].Value;
            value = quoted.Groups["value"].Value;
            return true;
        }

        Match unquoted = UnquotedSetRegex().Match(line);
        if (unquoted.Success)
        {
            name = unquoted.Groups["name"].Value;
            value = unquoted.Groups["value"].Value.Trim();
            return true;
        }

        return false;
    }

    private static string ExpandVariables(
        string input,
        Dictionary<string, string> variables,
        out HashSet<string> unresolved)
    {
        unresolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string current = input;

        for (int pass = 0; pass < MaxExpansionDepth; pass++)
        {
            bool changed = false;

            // Special token %~dp0 does not end with %
            if (variables.TryGetValue("~dp0", out string? dp0) &&
                current.Contains("%~dp0", StringComparison.OrdinalIgnoreCase))
            {
                current = ReplaceOrdinalIgnoreCase(current, "%~dp0", dp0);
                changed = true;
            }

            HashSet<string> passUnresolved = new(StringComparer.OrdinalIgnoreCase);

            current = PercentVarRegex().Replace(current, match =>
            {
                string key = match.Groups[1].Value;
                if (variables.TryGetValue(key, out string? replacement))
                {
                    changed = true;
                    return replacement;
                }

                passUnresolved.Add(key);
                return match.Value;
            });

            // Only replace delayed expansion !VAR! if it's NOT preceded by '^' (escaped literal ^!)
            current = ReplaceDelayedVariables(current, variables, ref changed);

            if (!changed)
            {
                foreach (string u in passUnresolved)
                {
                    unresolved.Add(u);
                }

                break;
            }
        }

        return current;
    }

    private static string ReplaceDelayedVariables(
        string input,
        Dictionary<string, string> variables,
        ref bool changed)
    {
        bool localChanged = false;
        string result = DelayedVarRegex().Replace(input, match =>
        {
            // If preceded by '^', it's an escaped literal bang (e.g. ^!)
            if (match.Index > 0 && input[match.Index - 1] == '^')
            {
                return match.Value;
            }

            string key = match.Groups[1].Value;
            if (variables.TryGetValue(key, out string? replacement))
            {
                localChanged = true;
                return replacement;
            }

            return match.Value;
        });

        if (localChanged)
        {
            changed = true;
        }

        return result;
    }

    private static string ReplaceOrdinalIgnoreCase(string input, string from, string to)
    {
        int index = 0;
        StringBuilder sb = new(input.Length);
        while (true)
        {
            int found = input.IndexOf(from, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                sb.Append(input, index, input.Length - index);
                break;
            }

            sb.Append(input, index, found - index);
            sb.Append(to);
            index = found + from.Length;
        }

        return sb.ToString();
    }

    internal static string UnescapeCarets(string s)
    {
        StringBuilder sb = new(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '^' && i + 1 < s.Length)
            {
                sb.Append(s[i + 1]);
                i++;
            }
            else
            {
                sb.Append(s[i]);
            }
        }

        return sb.ToString();
    }

    internal static List<string> Tokenize(string input)
    {
        List<string> tokens = [];
        StringBuilder sb = new();
        bool inQuotes = false;

        foreach (char c in input)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                sb.Append(c);
                continue;
            }

            if (!inQuotes && (c == ' ' || c == '\t'))
            {
                if (sb.Length > 0)
                {
                    tokens.Add(sb.ToString());
                    sb.Clear();
                }

                continue;
            }

            sb.Append(c);
        }

        if (sb.Length > 0)
        {
            tokens.Add(sb.ToString());
        }

        return tokens;
    }

    private static string NormalizeToken(string token, string dir)
    {
        if (token.Length == 0 || token == "^")
        {
            return string.Empty;
        }

        string prefix = string.Empty;
        string value = token;

        int eq = token.IndexOf('=', StringComparison.Ordinal);
        if (eq > 0 && token.StartsWith("--", StringComparison.Ordinal))
        {
            prefix = token[..(eq + 1)];
            value = token[(eq + 1)..];
        }

        string atPrefix = string.Empty;
        if (value.StartsWith('@'))
        {
            atPrefix = "@";
            value = value[1..];
        }

        bool quoted = value.Length >= 2 && value[0] == '"' && value[^1] == '"';
        string inner = quoted ? value[1..^1] : value;
        if (inner.Length == 0)
        {
            return token;
        }

        while (inner.StartsWith("..\\", StringComparison.Ordinal) || inner.StartsWith("../", StringComparison.Ordinal))
        {
            inner = inner[3..];
        }

        bool looksLikeRelativePath =
            (inner.Contains('\\', StringComparison.Ordinal) || inner.Contains('/', StringComparison.Ordinal)) &&
            !inner.Contains(':', StringComparison.Ordinal) &&
            !inner.StartsWith('/') &&
            !inner.StartsWith('\\') &&
            !inner.Contains("://", StringComparison.Ordinal);

        if (looksLikeRelativePath)
        {
            char sep = dir.Contains('\\', StringComparison.Ordinal) ? '\\' : Path.DirectorySeparatorChar;
            string normalizedInner = inner.Replace('/', sep).Replace('\\', sep);
            inner = $"{dir}{sep}{normalizedInner}";
            quoted = true;
        }
        else if (inner.Contains(' ', StringComparison.Ordinal))
        {
            quoted = true;
        }

        return prefix + atPrefix + (quoted ? $"\"{inner}\"" : inner);
    }
}
