namespace Orbit.Core.Branding;

/// <summary>Identifiers retained solely to upgrade existing installations without losing their state.</summary>
public static class LegacyCompatibility
{
    public const string ProductName = "VpnZapretTray";
    public const string ExecutableName = ProductName + ".exe";
    public const string HelperExecutableName = ProductName + ".Service.exe";
    public const string ServiceId = ProductName + "Svc";
    public const string PipeId = ProductName + ".Ipc.v1";
    public const string InstanceId = "Local\\" + ProductName + ".SingleInstance.v2";
    public const string ShowEventId = "Local\\" + ProductName + ".Show.v2";

    public static string ResolveDataDirectory(string parent)
    {
        string current = Path.Combine(parent, "ORBIT");
        string previous = Path.Combine(parent, ProductName);
        if (File.Exists(Path.Combine(current, "settings.json")) || File.Exists(Path.Combine(current, "settings.ini"))) { return current; }
        return File.Exists(Path.Combine(previous, "settings.json")) || File.Exists(Path.Combine(previous, "settings.ini")) ? previous : current;
    }
}
