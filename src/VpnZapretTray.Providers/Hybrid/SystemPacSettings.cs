using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace VpnZapretTray.Providers.Hybrid;

public interface ISystemPacSettings
{
    string? Read();
    void Write(string? value);
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsSystemPacSettings : ISystemPacSettings
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    public string? Read()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue("AutoConfigURL") as string;
    }

    public void Write(string? value)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (value is null) { key.DeleteValue("AutoConfigURL", throwOnMissingValue: false); }
        else { key.SetValue("AutoConfigURL", value, RegistryValueKind.String); }
        _ = InternetSetOptionW(IntPtr.Zero, 39, IntPtr.Zero, 0);
        _ = InternetSetOptionW(IntPtr.Zero, 37, IntPtr.Zero, 0);
    }

    [DllImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOptionW(IntPtr internet, int option, IntPtr buffer, int length);
}
