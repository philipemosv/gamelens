using System.Globalization;
using System.Text;

namespace GameLens.Analysis;

public static class Slug
{
    /// <summary>"Camera in tight spaces!" → "camera-in-tight-spaces". Not stable across re-clustering.</summary>
    public static string From(string title)
    {
        var builder = new StringBuilder();
        foreach (var c in title.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "theme" : slug;
    }
}
