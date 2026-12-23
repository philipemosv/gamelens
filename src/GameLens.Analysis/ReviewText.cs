using System.Text;

namespace GameLens.Analysis;

/// <summary>Text rules applied before anything is sent to a model.</summary>
public static class ReviewText
{
    /// <summary>Shorter reviews rarely name a concrete topic ("good game", "10/10").</summary>
    public const int MinLength = 80;

    /// <summary>Longer text costs more and adds noise; the topic is almost always early.</summary>
    public const int MaxLength = 2000;

    /// <summary>Below this share of letters the text is usually ASCII art, emoji or a meme.</summary>
    public const double MinLetterRatio = 0.5;

    /// <summary>Collapses whitespace and trims. This exact string is embedded and cache-keyed.</summary>
    public static string Clean(string text)
    {
        var builder = new StringBuilder(Math.Min(text.Length, MaxLength));
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
            if (builder.Length >= MaxLength)
            {
                break;
            }
        }

        return builder.ToString();
    }

    public static bool IsEligible(string cleaned)
    {
        if (cleaned.Length < MinLength)
        {
            return false;
        }

        var letters = cleaned.Count(char.IsLetter);
        return (double)letters / cleaned.Length >= MinLetterRatio;
    }

    /// <summary>Letters and digits only, lower case: catches copypasta that differs in spacing or punctuation.</summary>
    public static string DuplicateKey(string cleaned) =>
        string.Concat(cleaned.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}
