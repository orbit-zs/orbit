using System.Globalization;
using System.Text;
using System.Text.Json;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;

namespace Orbit.Core.Hybrid;

public static class HybridDomainCatalog
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };
    public static readonly IReadOnlyList<string> AiDomains =
    [
        "openai.com",
        "chatgpt.com",
        "oaistatic.com",
        "oaiusercontent.com",
        "claude.ai",
        "anthropic.com",
        "gemini.google.com",
        "aistudio.google.com",
        "generativelanguage.googleapis.com",
        "copilot.microsoft.com",
        "perplexity.ai",
        "grok.com",
        "x.ai",
        "cursor.com",
        "cursor.sh",
        "huggingface.co"
    ];

    public static readonly IReadOnlyList<string> SocialDomains =
    [
        "instagram.com",
        "cdninstagram.com",
        "facebook.com",
        "fbcdn.net",
        "x.com",
        "twitter.com",
        "twimg.com",
        "threads.net"
    ];

    public static readonly IReadOnlyList<string> MediaAndDevDomains =
    [
        "spotify.com",
        "scdn.co",
        "soundcloud.com",
        "patreon.com",
        "notion.so",
        "figma.com",
        "canva.com",
        "linkedin.com",
        "medium.com",
        "rutracker.org"
    ];

    public static IReadOnlyList<string> BuildEffectiveProxyDomains(HybridSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);

        if (settings.RouteAiThroughProxy)
        {
            foreach (string d in AiDomains)
            {
                result.Add(d);
            }
        }

        if (settings.RouteSocialThroughProxy)
        {
            foreach (string d in SocialDomains)
            {
                result.Add(d);
            }
        }

        if (settings.RouteMediaAndDevThroughProxy)
        {
            foreach (string d in MediaAndDevDomains)
            {
                result.Add(d);
            }
        }

        foreach (string raw in settings.CustomProxyDomains)
        {
            string normalized = NormalizeDomainPattern(raw);
            if (!string.IsNullOrEmpty(normalized))
            {
                result.Add(normalized);
            }
        }

        return result.OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string NormalizeDomainPattern(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string s = raw.Trim().ToLowerInvariant();
        if (s.StartsWith("http://", StringComparison.Ordinal) || s.StartsWith("https://", StringComparison.Ordinal))
        {
            if (Uri.TryCreate(s, UriKind.Absolute, out Uri? uri))
            {
                s = uri.Host.ToLowerInvariant();
            }
        }

        int slash = s.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0)
        {
            s = s[..slash];
        }

        s = s.Trim();
        if (s.StartsWith("*.", StringComparison.Ordinal))
        {
            s = s[2..];
        }
        else if (s.StartsWith('.'))
        {
            s = s[1..];
        }

        return s;
    }

    public static string GeneratePacScript(HybridSettings settings, ProxyEndpointInfo endpoint)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(endpoint);

        IReadOnlyList<string> proxyDomains = BuildEffectiveProxyDomains(settings);
        string proxyDirective = endpoint.HttpPort is int httpPort && httpPort > 0
            ? $"SOCKS5 {endpoint.FormatAddress(endpoint.SocksPort)}; PROXY {endpoint.FormatAddress(httpPort)}; DIRECT"
            : $"SOCKS5 {endpoint.FormatAddress(endpoint.SocksPort)}; SOCKS {endpoint.FormatAddress(endpoint.SocksPort)}; DIRECT";

        StringBuilder sb = new();
        sb.AppendLine("// ORBIT Hybrid PAC (generated dynamically)");
        sb.AppendLine("function FindProxyForURL(url, host) {");
        sb.AppendLine("  host = host.toLowerCase();");
        sb.AppendLine("  if (isPlainHostName(host) ||");
        sb.AppendLine("      isInNet(host, \"127.0.0.0\", \"255.0.0.0\") ||");
        sb.AppendLine("      isInNet(host, \"10.0.0.0\", \"255.0.0.0\") ||");
        sb.AppendLine("      isInNet(host, \"172.16.0.0\", \"255.240.0.0\") ||");
        sb.AppendLine("      isInNet(host, \"192.168.0.0\", \"255.255.0.0\")) {");
        sb.AppendLine("    return \"DIRECT\";");
        sb.AppendLine("  }");

        string[] directPatterns = settings.DirectDomains
            .Select(d => d.Trim().ToLowerInvariant())
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (directPatterns.Length > 0)
        {
            sb.AppendLine("  var directRules = [");
            for (int i = 0; i < directPatterns.Length; i++)
            {
                string sep = i + 1 < directPatterns.Length ? "," : string.Empty;
                sb.AppendLine(CultureInfo.InvariantCulture, $"    \"{EscapeJsString(directPatterns[i])}\"{sep}");
            }
            sb.AppendLine("  ];");
            sb.AppendLine("  for (var i = 0; i < directRules.length; i++) {");
            sb.AppendLine("    var rule = directRules[i];");
            sb.AppendLine("    if (shExpMatch(host, rule) || dnsDomainIs(host, rule.replace(/^\\*\\./, \".\"))) {");
            sb.AppendLine("      return \"DIRECT\";");
            sb.AppendLine("    }");
            sb.AppendLine("  }");
        }

        if (proxyDomains.Count > 0)
        {
            sb.AppendLine("  var proxyDomains = [");
            for (int i = 0; i < proxyDomains.Count; i++)
            {
                string sep = i + 1 < proxyDomains.Count ? "," : string.Empty;
                sb.AppendLine(CultureInfo.InvariantCulture, $"    \"{EscapeJsString(proxyDomains[i])}\"{sep}");
            }
            sb.AppendLine("  ];");
            sb.AppendLine("  for (var j = 0; j < proxyDomains.length; j++) {");
            sb.AppendLine("    var dom = proxyDomains[j];");
            sb.AppendLine("    if (host === dom || dnsDomainIs(host, \".\" + dom)) {");
            sb.AppendLine(CultureInfo.InvariantCulture, $"      return \"{EscapeJsString(proxyDirective)}\";");
            sb.AppendLine("    }");
            sb.AppendLine("  }");
        }

        sb.AppendLine("  return \"DIRECT\";");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public static string BuildProxiFyreConfigJson(HybridSettings settings, ProxyEndpointInfo endpoint)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(endpoint);

        string[] appNames = settings.ProxyAppExecutables
            .Select(a => a.Trim())
            .Where(a => a.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var config = new
        {
            logLevel = "Warning",
            proxies = new[]
            {
                new
                {
                    appNames,
                    socks5ProxyEndpoint = endpoint.FormatAddress(endpoint.SocksPort),
                    supportedProtocols = new[] { "TCP", "UDP" }
                }
            }
        };

        return JsonSerializer.Serialize(config, IndentedJsonOptions);
    }

    private static string EscapeJsString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
}
