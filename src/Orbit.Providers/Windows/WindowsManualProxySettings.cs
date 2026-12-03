using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Orbit.Providers.Windows;

[SupportedOSPlatform("windows")]
internal sealed class WindowsManualProxySettings : IManualProxySettings
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    public ManualProxyState Read()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return Read(key);
    }

    public bool DisableIfUnchanged(ManualProxyState expected)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (!expected.Enabled || Read(key) != expected) { return false; }
        // Keep the remembered server, bypass list, PAC URL and auto-detection settings intact.
        key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
        bool changed = InternetSetOptionW(IntPtr.Zero, 39, IntPtr.Zero, 0);
        int changeError = changed ? 0 : Marshal.GetLastWin32Error();
        bool refreshed = InternetSetOptionW(IntPtr.Zero, 37, IntPtr.Zero, 0);
        if (!changed || !refreshed)
        { throw new Win32Exception(changed ? Marshal.GetLastWin32Error() : changeError, "Windows не подтвердила обновление системного прокси."); }
        return true;
    }

    private static ManualProxyState Read(RegistryKey? key) =>
        new(key?.GetValue("ProxyEnable") is int enabled && enabled != 0, key?.GetValue("ProxyServer") as string);

    [DllImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOptionW(IntPtr internet, int option, IntPtr buffer, int length);
}
