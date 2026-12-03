using Orbit.Core.Branding;
using Xunit;

namespace Orbit.Tests;

public sealed class BrandCompatibilityTests
{
    [Fact]
    public void FreshDataUsesOrbitButExistingSettingsKeepTheirDirectory()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-brand-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Assert.Equal(Path.Combine(root, "ORBIT"), LegacyCompatibility.ResolveDataDirectory(root));
            string previous = Path.Combine(root, LegacyCompatibility.ProductName);
            Directory.CreateDirectory(previous);
            File.WriteAllText(Path.Combine(previous, "settings.json"), "custom settings");
            Assert.Equal(previous, LegacyCompatibility.ResolveDataDirectory(root));
            Assert.Equal("custom settings", File.ReadAllText(Path.Combine(previous, "settings.json")));
            string current = Path.Combine(root, "ORBIT");
            Directory.CreateDirectory(current);
            File.WriteAllText(Path.Combine(current, "settings.json"), "new settings");
            Assert.Equal(current, LegacyCompatibility.ResolveDataDirectory(root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void LegacyIniIsRecognizedWithoutMovingOrOverwritingIt()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-brand-" + Guid.NewGuid().ToString("N"));
        string previous = Path.Combine(root, LegacyCompatibility.ProductName);
        Directory.CreateDirectory(previous);
        try
        {
            File.WriteAllText(Path.Combine(previous, "settings.ini"), "strategy=custom.bat");
            Assert.Equal(previous, LegacyCompatibility.ResolveDataDirectory(root));
            Assert.Equal("strategy=custom.bat", File.ReadAllText(Path.Combine(previous, "settings.ini")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
