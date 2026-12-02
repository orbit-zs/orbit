using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace VpnZapretTray.Providers.Windows;

/// <summary>
/// A service must never execute binaries or strategies controlled by its unprivileged caller.
/// Check the complete runtime (including DLLs/drivers), its owner, and replacement rights on ancestors.
/// Deny rules are deliberately not used to relax this conservative allow-list.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class TrustedZapretDirectory
{
    private const FileSystemRights WriteRights = FileSystemRights.Write | FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership |
        (FileSystemRights)0x50000000;
    private const FileSystemRights AncestorRights = FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | (FileSystemRights)0x10000000;

    internal static void EnsureProtectedParent(string path)
    {
        DirectoryInfo? parent = Directory.GetParent(path);
        if (parent is null) { throw Untrusted(path); }
        CheckEntry(parent, isAncestor: false);
        for (DirectoryInfo? ancestor = parent.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            CheckEntry(ancestor, isAncestor: true);
        }
    }

    internal static void EnsureTrustedFile(string path)
    {
        EnsureProtectedParent(path);
        CheckEntry(new FileInfo(path), isAncestor: false);
    }

    public static void EnsureTrusted(string directory)
    {
        DirectoryInfo root = new(Path.GetFullPath(directory));
        if (!root.Exists || root.FullName.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw Untrusted(directory);
        }

        for (DirectoryInfo? ancestor = root.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            CheckEntry(ancestor, isAncestor: true);
        }
        CheckTree(root);
    }

    private static void CheckTree(DirectoryInfo directory)
    {
        CheckEntry(directory, isAncestor: false);
        foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
        {
            // Inspect the link itself before recursing; never follow a junction/symlink.
            CheckEntry(entry, isAncestor: false);
            if (entry is DirectoryInfo child)
            {
                CheckTree(child);
            }
        }
    }

    private static void CheckEntry(FileSystemInfo entry, bool isAncestor)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw Untrusted(entry.FullName);
        }
        FileSystemSecurity security = entry is DirectoryInfo directory
            ? directory.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
            : ((FileInfo)entry).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        if (!IsTrustedSecurity(security, isAncestor))
        {
            throw Untrusted(entry.FullName);
        }
    }

    internal static bool IsTrustedSecurity(FileSystemSecurity security, bool isAncestor = false)
    {
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !IsTrustedIdentity(owner))
        {
            return false;
        }
        // A missing/null DACL grants everyone full control.
        RawSecurityDescriptor descriptor = new(security.GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.DiscretionaryAcl is null)
        {
            return false;
        }
        FileSystemRights forbidden = isAncestor ? AncestorRights : WriteRights;
        foreach (GenericAce ace in descriptor.DiscretionaryAcl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0)
            {
                continue;
            }
            // Include callback/object ACEs and raw GENERIC_WRITE/GENERIC_ALL masks;
            // GetAccessRules alone can omit unsupported ACE types.
            if (ace is not QualifiedAce rule)
            {
                return false;
            }
            if (rule.AceQualifier == AceQualifier.AccessAllowed &&
                ((FileSystemRights)rule.AccessMask & forbidden) != 0 &&
                !IsTrustedIdentity(rule.SecurityIdentifier))
            {
                return false;
            }
            if (rule.AceQualifier is not (AceQualifier.AccessAllowed or AceQualifier.AccessDenied))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsTrustedIdentity(SecurityIdentifier sid) =>
        sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
        sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
        sid.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; // TrustedInstaller

    private static InvalidOperationException Untrusted(string path) => new(
        $"Служба не может запускать zapret из изменяемой пользователем папки: {path}. " +
        "Установите zapret от имени администратора в защищённый каталог (например, Program Files) " +
        "с правом записи только у Administrators/SYSTEM или используйте portable-режим с UAC.");
}
