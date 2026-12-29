using System.Globalization;
using System.Text.RegularExpressions;

namespace FluentYTDL.Core.Toolchain;

/// <summary>A version by the rules of semver.org: <c>2.10.0-rc.1</c> is below <c>2.10.0</c>, text after <c>+</c> does not count.</summary>
internal sealed partial record SemanticVersion(int Major, int Minor, int Patch, string Prerelease) : IComparable<SemanticVersion>
{
    public static SemanticVersion? TryParse(string? text)
    {
        Match match = SemVerRegex().Match(text?.Trim() ?? string.Empty);
        return match.Success ? new(Number("major"), Number("minor"), Number("patch"), match.Groups["pre"].Value) : null;

        int Number(string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        int release = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (release != 0 || Prerelease == other.Prerelease)
        {
            return release;
        }

        return Prerelease.Length == 0 ? 1 : other.Prerelease.Length == 0 ? -1 : ComparePrerelease(Prerelease.Split('.'), other.Prerelease.Split('.'));
    }

    private static int ComparePrerelease(string[] left, string[] right)
    {
        for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            bool leftIsNumber = long.TryParse(left[i], NumberStyles.None, CultureInfo.InvariantCulture, out long l);
            bool rightIsNumber = long.TryParse(right[i], NumberStyles.None, CultureInfo.InvariantCulture, out long r);
            int order = leftIsNumber && rightIsNumber
                ? l.CompareTo(r)
                : leftIsNumber != rightIsNumber ? (leftIsNumber ? -1 : 1) : string.CompareOrdinal(left[i], right[i]);
            if (order != 0)
            {
                return order;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    [GeneratedRegex(@"^[vV]?(?<major>\d{1,9})\.(?<minor>\d{1,9})\.(?<patch>\d{1,9})(?:-(?<pre>[0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SemVerRegex();
}
