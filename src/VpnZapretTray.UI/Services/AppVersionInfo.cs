using System.Reflection;

namespace VpnZapretTray.UI.Services;

public static class AppVersionInfo
{
    public static string CurrentVersion { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        Assembly asm = typeof(AppVersionInfo).Assembly;
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+', StringComparison.Ordinal);
            return plus > 0 ? info[..plus] : info;
        }

        Version? v = asm.GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}.{v.Build}" : "2.0.0";
    }
}
