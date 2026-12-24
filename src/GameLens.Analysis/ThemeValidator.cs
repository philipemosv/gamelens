using System.Text.RegularExpressions;

namespace GameLens.Analysis;

/// <summary>
/// Checks LLM output before it can be published under the project's name. Theme text is built
/// from untrusted review text, so it may echo injected instructions, links or whole quotes.
/// </summary>
public static partial class ThemeValidator
{
    public const int MaxTitleLength = 60;
    public const int MaxSummaryLength = 200;

    /// <summary>Longest run of consecutive words allowed in common with any input review.</summary>
    public const int MaxCopiedWords = 7;

    /// <param name="showCopiedWords">
    /// Adds the copied words to the error, for a warning log only. Off by default: errors also end
    /// up in exceptions and the job's detail in the database, which should not keep review text.
    /// </param>
    public static IReadOnlyList<string> Validate(ThemeDraft draft, IReadOnlyList<string> reviews, bool showCopiedWords = false)
    {
        var errors = new List<string>();
        Check(errors, "title", draft.Title, MaxTitleLength);
        Check(errors, "summary", draft.Summary, MaxSummaryLength);

        var output = Words(draft.Title + " . " + draft.Summary);
        var (copied, end) = LongestCommonRun(output, reviews.Select(Words));
        if (copied > MaxCopiedWords)
        {
            var words = showCopiedWords ? $": \"{string.Join(' ', output[(end - copied)..end])}\"" : "";
            errors.Add($"copies {copied} consecutive words from a review (max {MaxCopiedWords}){words}");
        }

        return errors;
    }

    private static void Check(List<string> errors, string field, string value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{field} is empty");
            return;
        }

        if (value.Length > max)
        {
            errors.Add($"{field} is {value.Length} characters (max {max})");
        }

        if (Link().IsMatch(value))
        {
            errors.Add($"{field} contains a link");
        }

        if (value.IndexOfAny(['<', '>', '`', '{', '}', '|']) >= 0 || value.Contains('\n', StringComparison.Ordinal))
        {
            errors.Add($"{field} contains markup or line breaks");
        }
    }

    /// <summary>Apostrophes are dropped, so "doesn’t" in a review and "doesn't" in the output are the same word.</summary>
    private static string[] Words(string text) =>
        [.. WordPattern().Matches(text.ToLowerInvariant().Replace("'", "", StringComparison.Ordinal).Replace("’", "", StringComparison.Ordinal).Replace("‘", "", StringComparison.Ordinal))
            .Select(m => m.Value)];

    /// <summary>Longest run of consecutive words shared by the output and any review, and where it ends in the output (exclusive).</summary>
    internal static (int Length, int End) LongestCommonRun(string[] output, IEnumerable<string[]> reviews)
    {
        var longest = 0;
        var end = 0;
        foreach (var review in reviews)
        {
            // Classic dynamic programming over two word arrays; texts are short.
            var previous = new int[review.Length + 1];
            for (var i = 1; i <= output.Length; i++)
            {
                var current = new int[review.Length + 1];
                for (var j = 1; j <= review.Length; j++)
                {
                    if (output[i - 1] == review[j - 1])
                    {
                        current[j] = previous[j - 1] + 1;
                        if (current[j] > longest)
                        {
                            longest = current[j];
                            end = i;
                        }
                    }
                }

                previous = current;
            }
        }

        return (longest, end);
    }

    // A scheme, www., any domain followed by a path (t.me/x, bit.ly/x), or a bare domain on a common TLD.
    [GeneratedRegex(@"https?://|www\.|\b[a-z0-9-]+(\.[a-z0-9-]+)*\.[a-z]{2,}/\S|\b[a-z0-9-]+\.(com|net|org|io|gg|ru|cn|me|co|app|xyz|ly|tv|link|info|biz|site|online|shop|top|dev|store|gift|fun|club)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordPattern();
}
