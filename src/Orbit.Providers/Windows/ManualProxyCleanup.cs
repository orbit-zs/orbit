using System.Net;
using Orbit.Core.Abstractions;

namespace Orbit.Providers.Windows;

internal sealed record ManualProxyState(bool Enabled, string? Server);

internal interface IManualProxySettings
{
    ManualProxyState Read();
    bool DisableIfUnchanged(ManualProxyState expected);
}

/// <summary>Removes a stopped client's manual proxy without changing PAC or another proxy configuration.</summary>
internal sealed class ManualProxyCleanup(IManualProxySettings settings)
{
    private static readonly string[] Protocols = ["http", "https", "ftp", "socks"];
    private static readonly string[] Schemes = ["http", "https", "socks", "socks5"];
    public async Task RunAsync(IEnumerable<ProxyEndpointInfo> endpoints,
        Func<CancellationToken, Task> stopClients, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ManualProxyState before = settings.Read();
        bool owned = before.Enabled && IsOwned(before.Server, endpoints);
        await stopClients(ct);
        if (owned) { settings.DisableIfUnchanged(before); }
    }

    internal static bool IsOwned(string? server, IEnumerable<ProxyEndpointInfo> endpoints)
    {
        if (string.IsNullOrWhiteSpace(server)) { return false; }
        ProxyEndpointInfo[] known = endpoints.Where(e => IsLocalhost(e.Host)).ToArray();
        if (known.Length == 0) { return false; }
        // A protocol-specific list can also contain an unrelated corporate proxy. Preserve that entire list.
        string[] entries = server.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length == 0) { return false; }
        foreach (string entry in entries)
        {
            string value = entry.Trim();
            int equals = value.IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                string protocol = value[..equals].Trim();
                if (!Protocols.Contains(protocol, StringComparer.OrdinalIgnoreCase)) { return false; }
                value = value[(equals + 1)..].Trim();
            }
            string address = value.Contains("://", StringComparison.Ordinal) ? value : "http://" + value;
            if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
                || !Schemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase)
                || !IsLocalhost(uri.Host) || uri.Port <= 0 || uri.UserInfo.Length != 0
                || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/"
                || !known.Any(e => e.SocksPort == uri.Port || e.HttpPort == uri.Port))
            { return false; }
        }
        return true;
    }

    private static bool IsLocalhost(string host)
    {
        if (host.TrimEnd('.').Equals("localhost", StringComparison.OrdinalIgnoreCase)) { return true; }
        return IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? ip)
            && (ip.Equals(IPAddress.Loopback) || ip.Equals(IPAddress.IPv6Loopback)
                || (ip.IsIPv4MappedToIPv6 && ip.MapToIPv4().Equals(IPAddress.Loopback)));
    }
}
