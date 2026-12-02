using System.Globalization;
using System.Text.RegularExpressions;

namespace VpnZapretTray.Core.Versioning;

/// <summary>
/// Parses and compares semantic and numeric versions (e.g. "v1.7.2", "1.7.2.0", "2.0.0-beta.1", "zapret-1.9.3").
/// </summary>
public readonly partial record struct SemanticVersion(
    int Major,
    int Minor,
    int Patch,
    int Revision,
    string? PreRelease) : IComparable<SemanticVersion>
{
    [GeneratedRegex(@"^v?(?<major>\d+)(?:\.(?<minor>\d+))?(?:\.(?<patch>\d+))?(?:\.(?<rev>\d+))?(?:-(?<pre>[0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StrictVersionRegex();

    [GeneratedRegex(@"(?<major>\d+)\.(?<minor>\d+)(?:\.(?<patch>\d+))?(?:\.(?<rev>\d+))?(?:-(?<pre>[0-9A-Za-z.-]+))?", RegexOptions.CultureInvariant)]
    private static partial Regex EmbeddedVersionRegex();

    public bool IsPreRelease => !string.IsNullOrEmpty(PreRelease);

    public static bool TryParse(string? raw, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        Match match = StrictVersionRegex().Match(trimmed);
        if (!match.Success)
        {
            match = EmbeddedVersionRegex().Match(trimmed);
            if (!match.Success)
            {
                return false;
            }
        }

        if (!int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int major))
        {
            return false;
        }

        int minor = ParseOptionalGroup(match.Groups["minor"]);
        int patch = ParseOptionalGroup(match.Groups["patch"]);
        int rev = ParseOptionalGroup(match.Groups["rev"]);
        string? pre = match.Groups["pre"].Success ? match.Groups["pre"].Value : null;

        version = new SemanticVersion(major, minor, patch, rev, pre);
        return true;
    }

    public static string Normalize(string? raw)
    {
        if (!TryParse(raw, out SemanticVersion parsed))
        {
            return string.Empty;
        }

        return parsed.ToNormalizedString();
    }

    public static bool IsNewer(string? candidate, string? current)
    {
        if (!TryParse(candidate, out SemanticVersion c) || !TryParse(current, out SemanticVersion cur))
        {
            return false;
        }

        return c.CompareTo(cur) > 0;
    }

    public static int CompareStrings(string? a, string? b)
    {
        bool parsedA = TryParse(a, out SemanticVersion va);
        bool parsedB = TryParse(b, out SemanticVersion vb);

        if (parsedA && parsedB)
        {
            return va.CompareTo(vb);
        }

        if (parsedA != parsedB)
        {
            return parsedA ? 1 : -1;
        }

        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public int CompareTo(SemanticVersion other)
    {
        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = Revision.CompareTo(other.Revision);
        if (cmp != 0)
        {
            return cmp;
        }

        // Release > PreRelease per SemVer 2.0.0
        if (!IsPreRelease && !other.IsPreRelease)
        {
            return 0;
        }

        if (!IsPreRelease)
        {
            return 1;
        }

        if (!other.IsPreRelease)
        {
            return -1;
        }

        return ComparePreRelease(PreRelease!, other.PreRelease!);
    }

    public string ToNormalizedString()
    {
        string core = Revision > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}.{Revision}")
            : string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

        return IsPreRelease ? $"{core}-{PreRelease}" : core;
    }

    public override string ToString() => ToNormalizedString();

    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;

    private static int ParseOptionalGroup(Group group)
    {
        if (!group.Success || string.IsNullOrEmpty(group.Value))
        {
            return 0;
        }

        return int.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value
            : 0;
    }

    private static int ComparePreRelease(string a, string b)
    {
        string[] pa = a.Split('.');
        string[] pb = b.Split('.');
        int count = Math.Min(pa.Length, pb.Length);

        for (int i = 0; i < count; i++)
        {
            bool numA = int.TryParse(pa[i], NumberStyles.None, CultureInfo.InvariantCulture, out int ia);
            bool numB = int.TryParse(pb[i], NumberStyles.None, CultureInfo.InvariantCulture, out int ib);

            int cmp;
            if (numA && numB)
            {
                cmp = ia.CompareTo(ib);
            }
            else if (numA != numB)
            {
                // Numeric identifiers always have lower precedence than non-numeric identifiers
                cmp = numA ? -1 : 1;
            }
            else
            {
                cmp = string.Compare(pa[i], pb[i], StringComparison.OrdinalIgnoreCase);
            }

            if (cmp != 0)
            {
                return cmp;
            }
        }

        return pa.Length.CompareTo(pb.Length);
    }
}
