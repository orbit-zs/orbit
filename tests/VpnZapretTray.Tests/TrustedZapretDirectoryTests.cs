using System.Security.AccessControl;
using VpnZapretTray.Providers.Windows;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class TrustedZapretDirectoryTests
{
    [Theory]
    [InlineData("BA")]
    [InlineData("SY")]
    [InlineData("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")]
    public void TrustsAdminOwnedRuntimeWithReadOnlyUserAccess(string owner)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        FileSecurity security = new();
        security.SetSecurityDescriptorSddlForm($"O:{owner}G:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;BU)");
        Assert.True(TrustedZapretDirectory.IsTrustedSecurity(security));
    }

    [Theory]
    [InlineData("FW")]
    [InlineData("GW")]
    [InlineData("GA")]
    [InlineData("0x40")]
    [InlineData("SD")]
    [InlineData("WD")]
    [InlineData("WO")]
    public void RejectsUserWriteOrReplacementPermissions(string rights)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        DirectorySecurity security = new();
        security.SetSecurityDescriptorSddlForm($"O:BAG:BAD:P(A;;FA;;;SY)(A;;{rights};;;BU)");
        Assert.False(TrustedZapretDirectory.IsTrustedSecurity(security));
    }

    [Theory]
    [InlineData("OICI")]
    [InlineData("ID")]
    public void RejectsInheritedOrInheritableUserWriteAccess(string flags)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        DirectorySecurity security = new();
        security.SetSecurityDescriptorSddlForm($"O:BAG:BAD:P(A;;FA;;;SY)(A;{flags};FW;;;BU)");
        Assert.False(TrustedZapretDirectory.IsTrustedSecurity(security));
    }

    [Fact]
    public void RejectsUserOwnershipEvenWhenAclOnlyGrantsReadAccess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        FileSecurity security = new();
        security.SetSecurityDescriptorSddlForm("O:BUG:BAD:P(A;;FA;;;SY)(A;;FR;;;BU)");
        Assert.False(TrustedZapretDirectory.IsTrustedSecurity(security));
    }

    [Fact]
    public void RejectsNullDacl()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        FileSecurity security = new();
        security.SetSecurityDescriptorSddlForm("O:BAG:BAD:NO_ACCESS_CONTROL");
        Assert.False(TrustedZapretDirectory.IsTrustedSecurity(security));
    }

    [Fact]
    public void ChecksAncestorReplacementRightsWithoutRejectingCreationOfUnrelatedFolders()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        DirectorySecurity security = new();
        security.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;;FA;;;SY)(A;;0x4;;;BU)");
        Assert.True(TrustedZapretDirectory.IsTrustedSecurity(security, isAncestor: true));
        Assert.False(TrustedZapretDirectory.IsTrustedSecurity(security));
        security.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;;FA;;;SY)(A;;0x40;;;BU)");
        Assert.False(TrustedZapretDirectory.IsTrustedSecurity(security, isAncestor: true));
    }

    [Fact]
    public void RejectsExecutableInUserTemporaryDirectoryBeforeAnyServiceOperations()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        // The test only checks trust. It never submits EnableZapret or touches SCM.
        string directory = Path.Combine(Path.GetTempPath(), $"vzt-untrusted-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "winws.exe"), "untrusted binary");
            Assert.Throws<InvalidOperationException>(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    TrustedZapretDirectory.EnsureTrusted(directory);
                }
            });
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
