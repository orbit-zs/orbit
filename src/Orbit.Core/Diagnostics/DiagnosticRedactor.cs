using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Orbit.Core.Configuration;

namespace Orbit.Core.Diagnostics;

/// <summary>Redacts credentials and private paths in exported copies, keeping status codes and component names.</summary>
internal static partial class DiagnosticRedactor
{
    [GeneratedRegex(@"password|passwd|secret|token|apikey|privatekey|authorization|credential|subscription|cookie", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex SensitiveKey();
    [GeneratedRegex(@"([a-z]:[\\/]+Users[\\/]+)[^\\/""'\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex UserDirectory();
    [GeneratedRegex(@"(?:https?|socks5?|ss|trojan|vless|vmess|hysteria2|hy2|tg)://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Url();
    [GeneratedRegex(@"(\bAuthorization\s*[:=]\s*)[^\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Authorization();
    [GeneratedRegex(@"(\b(?:password|passwd|secret|access[_-]?token|refresh[_-]?token|token|api[_-]?key|private[_-]?key)\b[""']?\s*(?:[:=]|\s)\s*[""']?)[^\s,;""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex AssignedSecret();

    public static string Json<T>(T value)
    {
        JsonNode? node = JsonSerializer.SerializeToNode(value, SettingsStore.JsonOptions);
        Clean(node);
        return node?.ToJsonString(SettingsStore.JsonOptions) ?? "null";
    }

    private static void Clean(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach ((string key, JsonNode? value) in obj.ToArray())
            {
                string normalized = new(key.Where(char.IsLetterOrDigit).ToArray());
                if (SensitiveKey().IsMatch(normalized)) { obj[key] = "[redacted]"; }
                else if (value is JsonValue scalar && scalar.TryGetValue(out string? text)) { obj[key] = Text(text); }
                else { Clean(value); }
            }
        }
        else if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                if (array[i] is JsonValue scalar && scalar.TryGetValue(out string? text)) { array[i] = Text(text); }
                else { Clean(array[i]); }
            }
        }
    }

    public static string Text(string? text)
    {
        string value = UserDirectory().Replace(text ?? "", "$1[user]");
        value = Url().Replace(value, match =>
        {
            if (!Uri.TryCreate(match.Value, UriKind.Absolute, out Uri? uri)) { return "[redacted-url]"; }
            if (uri.Scheme is not ("http" or "https" or "socks" or "socks5" or "tg")) { return uri.Scheme + "://[redacted]"; }
            UriBuilder safe = new(uri) { UserName = "", Password = "", Query = "", Fragment = "", Path = "/" };
            string authority = safe.Uri.GetLeftPart(UriPartial.Authority);
            return authority + (uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 ? "/[redacted]" : "/");
        });
        value = Authorization().Replace(value, "$1[redacted]");
        return AssignedSecret().Replace(value, "$1[redacted]");
    }
}
