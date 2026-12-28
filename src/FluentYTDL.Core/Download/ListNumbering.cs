using System.Globalization;

namespace FluentYTDL.Core.Download;

/// <summary>Puts the place of a video in its playlist in front of the file name.</summary>
public static class ListNumbering
{
    /// <param name="position">Null for a video that was not taken from a list.</param>
    /// <param name="lastPosition">The highest place among the videos added together; decides how many digits all of them get.</param>
    public static string Apply(string template, int? position, int lastPosition)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (position is not > 0)
        {
            return template;
        }

        int digits = Math.Max(2, lastPosition.ToString(CultureInfo.InvariantCulture).Length);
        string number = position.Value.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        return template.Insert(template.LastIndexOfAny(['/', '\\']) + 1, number + " - ");
    }
}
