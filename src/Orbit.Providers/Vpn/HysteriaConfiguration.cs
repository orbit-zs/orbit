using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Core.Versioning;
using Orbit.Ipc;
using Orbit.Providers.Windows;

namespace Orbit.Providers.Vpn;

internal static partial class HysteriaConfiguration
{
    public static (int SocksPort, int? HttpPort) ReadLocalPorts(string? configPath)
    {
        int socks = HysteriaVpnProvider.DefaultSocksPort;
        int? http = null;
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            return (socks, http);
        }

        try
        {
            string text = File.ReadAllText(configPath, Encoding.UTF8);
            Match socksMatch = SocksListenRegex().Match(text);
            if (socksMatch.Success && int.TryParse(socksMatch.Groups["port"].Value, out int parsedSocks) && parsedSocks is > 0 and <= 65535)
            {
                socks = parsedSocks;
            }

            Match httpMatch = HttpListenRegex().Match(text);
            if (httpMatch.Success && int.TryParse(httpMatch.Groups["port"].Value, out int parsedHttp) && parsedHttp is > 0 and <= 65535)
            {
                http = parsedHttp;
            }
        }
        catch
        {
            // Keep defaults
        }

        return (socks, http);
    }

    public static (string? Host, int Port) ReadRemoteServer(string? configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            return (null, 443);
        }

        try
        {
            string text = File.ReadAllText(configPath, Encoding.UTF8);
            Match m = ServerLineRegex().Match(text);
            if (m.Success)
            {
                string raw = m.Groups["val"].Value.Trim().Trim('"', '\'');
                int colon = raw.LastIndexOf(':');
                if (colon > 0 && int.TryParse(raw[(colon + 1)..], out int p))
                {
                    return (raw[..colon].Trim('[', ']'), p);
                }

                return (raw, 443);
            }
        }
        catch
        {
            // Non-fatal
        }

        return (null, 443);
    }

    [GeneratedRegex(@"socks5\s*:\s*(?:\{[^}]*?listen\s*:\s*|[""']?(?:127\.0\.0\.1|0\.0\.0\.0|localhost)?\s*[:]|listen\s*:\s*[""']?(?:127\.0\.0\.1|0\.0\.0\.0|localhost)?\s*:)\s*(?<port>\d{2,5})", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex SocksListenRegex();

    [GeneratedRegex(@"http\s*:\s*(?:\{[^}]*?listen\s*:\s*|listen\s*:\s*[""']?(?:127\.0\.0\.1|0\.0\.0\.0|localhost)?\s*:)\s*(?<port>\d{2,5})", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HttpListenRegex();

    [GeneratedRegex(@"server\s*:\s*(?<val>[^\r\n,}]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ServerLineRegex();
}
