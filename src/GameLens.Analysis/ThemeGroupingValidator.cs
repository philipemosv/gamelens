namespace GameLens.Analysis;

/// <summary>
/// Checks an LLM grouping before it is used. The groups must be a partition of the input themes
/// (each exactly once, so no theme is silently dropped or invented). A grouping that is not is
/// repaired by <see cref="Repair"/>, not rejected: at temperature 0 a retry repeats the same
/// answer, and a whole paid analysis failed on one repeated theme (D-050). The text of a merged
/// group is checked separately by <see cref="Settle"/>, for the same reason (D-047).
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
    /// Turns any grouping into a partition, deterministically, and says what it changed (nothing
    /// for a valid one). Empty groups are dropped; a theme listed more than once stays in the first
    /// specific group that lists it (a theme the model also called specific is never hidden as
    /// generic); a theme left out becomes a specific group of its own. An index that does not
    /// exist means the answer misread the numbering (1-based, say), so none of its groups can be
    /// trusted: every theme then stands alone, unmerged. The worst a repair does is leave similar
    /// themes unmerged. A group left with one member is published with that member's own text,
    /// which passed the rules; a group that still merges two or more keeps its text, which
    /// <see cref="Settle"/> checks next.
    /// </summary>
    public static (ThemeGrouping Grouping, IReadOnlyList<string> Repairs) Repair(ThemeGrouping grouping, ThemeGroupingRequest request)
    {
        ArgumentNullException.ThrowIfNull(grouping);
        ArgumentNullException.ThrowIfNull(request);
        var errors = Validate(grouping, request);
        if (errors.Count == 0)
        {
            return (grouping, errors);
        }

        var count = request.Themes.Count;
        var placed = new bool[count];
        var groups = new List<ThemeGroup>();
        var misnumbered = grouping.Groups.Any(g => g.Members.Any(m => m < 0 || m >= count));

        // Specific groups first (a stable sort): order does not matter downstream, which picks by size.
        foreach (var group in misnumbered ? Enumerable.Empty<ThemeGroup>() : grouping.Groups.OrderByDescending(g => g.Specific))
        {
            var members = group.Members.Where(m => !placed[m]).Distinct().ToList();
            if (members.Count == 0)
            {
                continue;
            }

            foreach (var member in members)
            {
                placed[member] = true;
            }

            groups.Add(group with { Members = members });
        }

        for (var i = 0; i < count; i++)
        {
            if (!placed[i])
            {
                groups.Add(new ThemeGroup([i], true, null, null));
            }
        }

        return (grouping with { Groups = groups }, errors);
    }

    /// <summary>
    /// For a partition (after <see cref="Repair"/>): a grouping with fewer specific groups than
    /// <paramref name="minGroups"/> while it has at least that many specific themes is split until
    /// it has enough (D-053). Each step moves the member with most reviews of the merged specific
    /// group with most reviews into a group of its own (ties: lowest index). A group that loses a
    /// member takes the text of its largest remaining member: a merged title would still cover the
    /// theme moved out and take its reviews at classification. A move that would publish a title
    /// already offered (same words, case ignored) is skipped for the next largest member; a group
    /// with no such member is left as it is, and the grouping may then end with fewer groups.
    /// Generic groups are never touched. Deterministic, so it runs again on every read of the
    /// cached answer, like the repair.
    /// </summary>
    public static (ThemeGrouping Grouping, IReadOnlyList<string> Moves) Spread(ThemeGrouping grouping, ThemeGroupingRequest request, int minGroups)
    {
        ArgumentNullException.ThrowIfNull(grouping);
        ArgumentNullException.ThrowIfNull(request);
        var groups = grouping.Groups.ToList();
        var moves = new List<string>();
        if (groups.Where(g => g.Specific).Sum(g => g.Members.Count) < minGroups)
        {
            return (grouping, moves);
        }

        int Size(int member) => request.Themes[member].Reviews;
        string Shown(ThemeGroup g) => Normalize(g.Members.Count == 1 ? request.Themes[g.Members[0]].Title : g.Title ?? request.Themes[Largest(g.Members, request)].Title);
        var stuck = new HashSet<int>();   // first member of each group that has no member worth moving
        while (groups.Count(g => g.Specific) < minGroups)
        {
            var index = groups.Select((g, i) => (Group: g, Index: i))
                .Where(x => x.Group.Specific && x.Group.Members.Count > 1 && !stuck.Contains(x.Group.Members.Min()))
                .OrderByDescending(x => x.Group.Members.Sum(Size)).ThenBy(x => x.Group.Members.Min())
                .Select(x => (int?)x.Index).FirstOrDefault();
            if (index is not { } i)
            {
                break;
            }

            var group = groups[i];
            var others = groups.Where((g, j) => j != i && g.Specific).Select(Shown).ToHashSet(StringComparer.Ordinal);
            int? moved = null;
            foreach (var member in group.Members.OrderByDescending(Size).ThenBy(m => m))
            {
                var title = Normalize(request.Themes[member].Title);
                var restTitle = Normalize(request.Themes[Largest(group.Members.Where(m => m != member), request)].Title);
                if (title != restTitle && !others.Contains(title) && !others.Contains(restTitle))
                {
                    moved = member;
                    break;
                }
            }

            if (moved is not { } m)
            {
                stuck.Add(group.Members.Min());
                continue;
            }

            var rest = group.Members.Where(x => x != m).ToList();
            var largest = request.Themes[Largest(rest, request)];
            groups[i] = rest.Count == 1
                ? new ThemeGroup(rest, true, null, null)
                : new ThemeGroup(rest, true, largest.Title, largest.Summary);
            groups.Add(new ThemeGroup([m], true, null, null));
            moves.Add($"theme {m} moved out of a group of {rest.Count + 1}");
        }

        return (moves.Count == 0 ? grouping : grouping with { Groups = groups }, moves);
    }

    /// <summary>The member with most reviews; ties go to the lowest index (one rule for Spread and Settle).</summary>
    private static int Largest(IEnumerable<int> members, ThemeGroupingRequest request) =>
        members.OrderByDescending(m => request.Themes[m].Reviews).ThenBy(m => m).First();

    private static string Normalize(string title) => title.Trim().ToUpperInvariant();

    /// <summary>
    /// For a structurally valid grouping: a merged specific group whose title or summary breaks the
    /// theme text rules (missing, too long, a link, copied words) takes the text of its largest
    /// member, which already passed the same rules against its own reviews. The merged text is checked against the
    /// representatives of all its members, so a common phrase can match by chance even though the
    /// model never saw the reviews.
    /// </summary>
    /// <param name="showCopiedWords">
    /// Whether the reasons name the review words a merged text copied: useful in private logs,
    /// never in public ones (CI logs of a public repository, D-038, D-052).
    /// </param>
    public static (ThemeGrouping Grouping, IReadOnlyList<string> Replaced) Settle(ThemeGrouping grouping, ThemeGroupingRequest request, bool showCopiedWords = true)
    {
        var replaced = new List<string>();
        var groups = grouping.Groups.Select(group =>
        {
            if (group.Members.Count < 2 || !group.Specific)
            {
                return group;
            }

            var reviews = group.Members.SelectMany(m => request.Themes[m].Representatives).ToList();
            var errors = ThemeValidator.Validate(new ThemeDraft(group.Title ?? "", group.Summary ?? "", true, grouping.Model), reviews, showCopiedWords);
            if (errors.Count == 0)
            {
                return group;
            }

            var largest = request.Themes[Largest(group.Members, request)];
            replaced.Add($"group [{string.Join(",", group.Members)}]: {string.Join("; ", errors)}");
            return group with { Title = largest.Title, Summary = largest.Summary };
        }).ToList();

        return (grouping with { Groups = groups }, replaced);
    }
}
