using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Orbit.Core.Branding;
using Orbit.Core.Domain;

namespace Orbit.UI.Services;

/// <summary>
/// Loads mascot sprites, allowing users to override them via PNG files placed in
/// "themes/custom/" next to the executable or under "%APPDATA%/Orbit/themes/custom/".
/// </summary>
public static class MascotAssetLoader
{
    public static Bitmap? LoadSprite(OperationMode mode)
    {
        (string shortName, string fullName, string embeddedUri) = mode switch
        {
            OperationMode.Zapret => ("zapret.png", "mascot_zapret.png", "avares://ORBIT/Assets/mascot_zapret.png"),
            OperationMode.Vpn => ("vpn.png", "mascot_vpn.png", "avares://ORBIT/Assets/mascot_vpn.png"),
            _ => ("off.png", "mascot_off.png", "avares://ORBIT/Assets/mascot_off.png")
        };

        foreach (string dir in GetCustomThemeDirectories())
        {
            foreach (string fileName in new[] { shortName, fullName })
            {
                string candidate = Path.Combine(dir, fileName);
                if (!File.Exists(candidate))
                {
                    continue;
                }

                try
                {
                    return new Bitmap(candidate);
                }
                catch
                {
                    // Fall back cleanly if custom image is unreadable or corrupt
                }
            }
        }

        try
        {
            using Stream stream = AssetLoader.Open(new Uri(embeddedUri));
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> GetCustomThemeDirectories()
    {
        string portableDir = Path.Combine(AppContext.BaseDirectory, "themes", "custom");
        yield return portableDir;

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            yield return Path.Combine(appData, "ORBIT", "themes", "custom");
            yield return Path.Combine(appData, LegacyCompatibility.ProductName, "themes", "custom");
        }
    }
}
