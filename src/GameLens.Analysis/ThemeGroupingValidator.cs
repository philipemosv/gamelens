namespace GameLens.Analysis;

/// <summary>
/// Checks an LLM grouping before it is used: the groups must be a partition of the input themes
/// (each exactly once, so no theme is silently dropped or invented) and merged text must pass
/// the same rules as a single theme name.
/// </summary>
public static class ThemeGroupingValidator
{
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

            if (group.Members.Count > 1 && group.Specific)
            {
                var title = group.Title ?? "";
                var summary = group.Summary ?? "";
                var reviews = group.Members.Where(m => m >= 0 && m < count).SelectMany(m => request.Themes[m].Representatives).ToList();
                errors.AddRange(ThemeValidator.Validate(new ThemeDraft(title, summary, true, grouping.Model), reviews)
                    .Select(e => $"group [{string.Join(",", group.Members)}]: {e}"));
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
}
