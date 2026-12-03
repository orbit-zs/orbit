using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Orbit.Core.Networking;

/// <summary>Creates HTTP transports that follow the current Windows proxy settings across mode switches.</summary>
public static class SystemProxyHttp
{
    public static HttpClientHandler CreateHandler(bool allowAutoRedirect = true,
        DecompressionMethods decompression = DecompressionMethods.None)
    {
        HttpClientHandler handler = new() { AllowAutoRedirect = allowAutoRedirect, AutomaticDecompression = decompression };
        // Explicit environment proxies retain their normal precedence over Windows Internet Options.
        if (OperatingSystem.IsWindows() && !HasEnvironmentProxy())
        { handler.Proxy = new LiveSystemProxy(WindowsProxyResolver.Resolve); }
        return handler;
    }

    private static bool HasEnvironmentProxy() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HTTP_PROXY"))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HTTPS_PROXY"))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALL_PROXY"));
}

internal sealed record SystemProxyRoute(string? Server, string? Bypass);

internal sealed class LiveSystemProxy(Func<Uri, SystemProxyRoute> resolve) : IWebProxy
{
    public ICredentials? Credentials { get; set; }
    // Resolve only once: SocketsHttpHandler calls GetProxy after IsBypassed returns false.
    public bool IsBypassed(Uri host) => false;

    public Uri? GetProxy(Uri destination)
    {
        SystemProxyRoute route = resolve(destination);
        if (string.IsNullOrWhiteSpace(route.Server)) { return null; }
        string? address = null;
        foreach (string entry in route.Server.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int equals = entry.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0) { address ??= entry; }
            else if (entry[..equals].Trim().Equals(destination.Scheme, StringComparison.OrdinalIgnoreCase))
            { address = entry[(equals + 1)..].Trim(); break; }
        }
        if (string.IsNullOrWhiteSpace(address)) { return null; }
        if (!address.Contains("://", StringComparison.Ordinal)) { address = "http://" + address; }
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? proxyUri))
        { throw new InvalidOperationException("Некорректный адрес системного прокси."); }
        string[] bypass = (route.Bypass ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] patterns = bypass.Where(value => !value.Equals("<local>", StringComparison.OrdinalIgnoreCase))
            .Select(value => "^(?:[a-z][a-z0-9+.-]*://)?" + Regex.Escape(value)
                .Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "(?::[0-9]+)?$").ToArray();
        WebProxy proxy = new(proxyUri, bypass.Contains("<local>", StringComparer.OrdinalIgnoreCase), patterns);
        return proxy.IsBypassed(destination) ? null : proxyUri;
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsProxyResolver
{
    public static SystemProxyRoute Resolve(Uri destination)
    {
        CurrentUserConfig config = default;
        try
        {
            if (!WinHttpGetIEProxyConfigForCurrentUser(out config))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 2) { return new(null, null); }
                throw new Win32Exception(error, "Не удалось прочитать текущие настройки прокси Windows.");
            }
            string? script = Marshal.PtrToStringUni(config.AutoConfigUrl);
            if (config.AutoDetect || !string.IsNullOrWhiteSpace(script))
            {
                using Session session = WinHttpOpen("ORBIT/2.0", 1, null, null, 0);
                if (session.IsInvalid) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
                _ = WinHttpSetTimeouts(session, 5000, 5000, 5000, 5000);
                AutoProxyOptions options = new()
                {
                    Flags = (config.AutoDetect ? 1u : 0) | (string.IsNullOrWhiteSpace(script) ? 0u : 2),
                    AutoDetectFlags = config.AutoDetect ? 3u : 0,
                    AutoConfigUrl = script
                };
                ProxyInfo info = default;
                try
                {
                    if (WinHttpGetProxyForUrl(session, destination.AbsoluteUri, ref options, out info))
                    { return new(Marshal.PtrToStringUni(info.Proxy), Marshal.PtrToStringUni(info.Bypass)); }
                    // If discovery/PAC is unavailable, retain the current manual settings, as WinINET does.
                }
                finally { Free(info.Proxy); Free(info.Bypass); }
            }
            return new(Marshal.PtrToStringUni(config.Proxy), Marshal.PtrToStringUni(config.Bypass));
        }
        finally { Free(config.AutoConfigUrl); Free(config.Proxy); Free(config.Bypass); }
    }

    private static void Free(IntPtr value) { if (value != IntPtr.Zero) { _ = GlobalFree(value); } }

    [StructLayout(LayoutKind.Sequential)]
    private struct CurrentUserConfig
    {
        [MarshalAs(UnmanagedType.Bool)] public bool AutoDetect;
        public IntPtr AutoConfigUrl;
        public IntPtr Proxy;
        public IntPtr Bypass;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AutoProxyOptions
    {
        public uint Flags;
        public uint AutoDetectFlags;
        [MarshalAs(UnmanagedType.LPWStr)] public string? AutoConfigUrl;
        public IntPtr Reserved;
        public uint ReservedFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool AutoLogonIfChallenged;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProxyInfo { public uint AccessType; public IntPtr Proxy; public IntPtr Bypass; }

    private sealed class Session : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Session() : base(true) { }
        protected override bool ReleaseHandle() => WinHttpCloseHandle(handle);
    }

    [DllImport("winhttp.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpGetIEProxyConfigForCurrentUser(out CurrentUserConfig config);
    [DllImport("winhttp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern Session WinHttpOpen(string agent, uint accessType, string? proxy, string? bypass, uint flags);
    [DllImport("winhttp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpGetProxyForUrl(Session session, string url, ref AutoProxyOptions options, out ProxyInfo info);
    [DllImport("winhttp.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpSetTimeouts(Session session, int resolve, int connect, int send, int receive);
    [DllImport("winhttp.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpCloseHandle(IntPtr session);
    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GlobalFree(IntPtr memory);
}
