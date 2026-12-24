namespace GameLens.Analysis;

/// <summary>
/// Checks an LLM grouping before it is used. The groups must be a partition of the input themes
/// (each exactly once, so no theme is silently dropped or invented): anything else is rejected.
/// The text of a merged group is checked separately by <see cref="Settle"/>, because a bad
/// wording must not fail a whole paid analysis (D-047).
/// </summary>
public static class ThemeGroupingValidator
{
    /// <summary>Structural errors only: unknown, missing or repeated themes, empty groups.</summary>
    public static IReadOnlyList<string> Validate(ThemeGrouping grouping, ThemeGroupingRequest request)
    {
        var errors = new List<string>();
        var count = request.Themes.Count;
        var seen = new int[count];
        foreach (var group in grouping.Groups)
        {
            if (group.Members.Count == 0)
            {
                errors.Add("empty group");
                continue;
            }

            foreach (var member in group.Members)
            {
                if (member < 0 || member >= count)
                {
                    errors.Add($"unknown theme {member}");
                }
                else
                {
                    seen[member]++;
                }
            }
        }

        for (var i = 0; i < count; i++)
        {
            if (seen[i] == 0)
            {
                errors.Add($"theme {i} missing");
            }
            else if (seen[i] > 1)
            {
                errors.Add($"theme {i} in {seen[i]} places");
            }
        }

        return errors;
    }

    /// <summary>
    /// For a structurally valid grouping: a merged specific group whose title or summary breaks the
    /// theme text rules (missing, too long, a link, copied words) takes the text of its largest
    /// member, which already passed the same rules against its own reviews. The merged text is checked against the
    /// representatives of all its members, so a common phrase can match by chance even though the
    /// model never saw the reviews.
    /// </summary>
    public static (ThemeGrouping Grouping, IReadOnlyList<string> Replaced) Settle(ThemeGrouping grouping, ThemeGroupingRequest request)
    {
        var replaced = new List<string>();
        var groups = grouping.Groups.Select(group =>
        {
            if (group.Members.Count < 2 || !group.Specific)
            {
                return group;
            }

            var reviews = group.Members.SelectMany(m => request.Themes[m].Representatives).ToList();
            var errors = ThemeValidator.Validate(new ThemeDraft(group.Title ?? "", group.Summary ?? "", true, grouping.Model), reviews, showCopiedWords: true);
            if (errors.Count == 0)
            {
                return group;
            }

            var largest = request.Themes[group.Members.MaxBy(m => request.Themes[m].Reviews)];
            replaced.Add($"group [{string.Join(",", group.Members)}]: {string.Join("; ", errors)}");
            return group with { Title = largest.Title, Summary = largest.Summary };
        }).ToList();

        return (grouping with { Groups = groups }, replaced);
    }
}
