namespace GameLens.Analysis.Tests;

public class ThemeGroupingValidatorTests
{
    private static readonly ThemeGroupingRequest Request = new("Sekiro", Polarity.Negative,
    [
        new("Parry timing", "Deflect windows feel inconsistent.", 30, ["The deflect window feels random against the last boss every single time."]),
        new("Unfair bosses", "Bosses chain attacks with no opening.", 20, ["Bosses never stop attacking and there is no opening at all."]),
        new("PC crashes", "The game crashes on launch.", 10, ["Crashes on launch with a black screen."]),
    ]);

    private static ThemeGrouping Of(params ThemeGroup[] groups) => new(groups, "model");

    private static ThemeGroup Single(int i) => new([i], true, null, null);

    [Fact]
    public void Repair_ValidGrouping_ChangesNothing()
    {
        var grouping = Of(new([0, 1], true, "Punishing combat", "Parries and bosses feel unfair."), Single(2));

        var (repaired, repairs) = ThemeGroupingValidator.Repair(grouping, Request);

        Assert.Same(grouping, repaired);
        Assert.Empty(repairs);
    }

    [Fact]
    public void Repair_ThemeInTwoGroups_StaysWhereItFirstAppears()
    {
        var grouping = Of(new([0, 1], true, "Punishing combat", "Parries and bosses feel unfair."), new([1, 2], true, "Bosses and crashes", "Mixed."));

        var (repaired, repairs) = ThemeGroupingValidator.Repair(grouping, Request);

        Assert.Equal([[0, 1], [2]], repaired.Groups.Select(g => g.Members.ToArray()));
        Assert.Equal("Punishing combat", repaired.Groups[0].Title);
        Assert.Contains("theme 1 in 2 places", repairs);
        Assert.Empty(ThemeGroupingValidator.Validate(repaired, Request));
    }

    [Fact]
    public void Repair_MissingTheme_BecomesItsOwnSpecificGroup()
    {
        var (repaired, _) = ThemeGroupingValidator.Repair(Of(new ThemeGroup([0, 1], true, "Punishing combat", "Parries and bosses feel unfair.")), Request);

        var added = repaired.Groups[^1];
        Assert.Equal([2], added.Members);
        Assert.True(added.Specific);
        Assert.Null(added.Title);   // a single member is published with its own text
    }

    [Fact]
    public void Repair_EmptyGroupsAndRepeatsInOneGroup_AreDropped_AndAGroupKeepsItsVerdict()
    {
        var grouping = Of(new ThemeGroup([], true, null, null), new ThemeGroup([0, 0], false, null, null), Single(1), Single(2));

        var (repaired, _) = ThemeGroupingValidator.Repair(grouping, Request);

        Assert.Equal([[1], [2], [0]], repaired.Groups.Select(g => g.Members.ToArray()));
        Assert.False(repaired.Groups[^1].Specific);
    }

    [Fact]
    public void Repair_ThemeInAGenericAndASpecificGroup_StaysSpecific()
    {
        var grouping = Of(new ThemeGroup([0], false, null, null), new ThemeGroup([0, 1], true, "Punishing combat", "Parries and bosses feel unfair."), Single(2));

        var (repaired, _) = ThemeGroupingValidator.Repair(grouping, Request);

        Assert.Equal([0, 1], repaired.Groups.Single(g => g.Members.Contains(0)).Members);
        Assert.All(repaired.Groups, g => Assert.True(g.Specific));
    }

    [Theory]
    [InlineData("misnumbered")]
    [InlineData("empty")]
    public void Repair_MisnumberedOrEmptyAnswer_LeavesEveryThemeAlone(string answer)
    {
        var grouping = answer == "empty" ? Of() : Of(new ThemeGroup([1, 2], true, "Bosses and crashes", "Wrong pair."), Single(3));

        var (repaired, repairs) = ThemeGroupingValidator.Repair(grouping, Request);

        Assert.Equal([[0], [1], [2]], repaired.Groups.Select(g => g.Members.ToArray()));
        Assert.All(repaired.Groups, g => Assert.True(g.Specific));
        Assert.NotEmpty(repairs);
    }

    [Fact]
    public void Validate_EveryThemeOnce_IsValid()
    {
        var grouping = Of(new([0, 1], true, "Punishing combat", "Parries and bosses feel unfair."), Single(2));

        Assert.Empty(ThemeGroupingValidator.Validate(grouping, Request));
    }

    [Fact]
    public void Validate_ThemeLeftOut_IsRejected()
    {
        Assert.Contains("theme 2 missing", ThemeGroupingValidator.Validate(Of(Single(0), Single(1)), Request));
    }

    [Fact]
    public void Validate_ThemeInTwoGroups_IsRejected()
    {
        Assert.Contains("theme 1 in 2 places", ThemeGroupingValidator.Validate(Of(Single(0), Single(1), Single(1), Single(2)), Request));
    }

    [Fact]
    public void Validate_UnknownIndexOrEmptyGroup_IsRejected()
    {
        var errors = ThemeGroupingValidator.Validate(Of(Single(0), Single(1), Single(2), Single(7), new([], true, null, null)), Request);

        Assert.Contains("unknown theme 7", errors);
        Assert.Contains("empty group", errors);
    }

    [Fact]
    public void Validate_BadMergedText_IsNotAStructuralError()
    {
        Assert.Empty(ThemeGroupingValidator.Validate(Of(new([0, 1], true, null, null), Single(2)), Request));
    }

    [Fact]
    public void Settle_MergedTextCopyingAMemberReview_TakesTheLargestMembersText()
    {
        var grouping = Of(new([1, 0], true, "Punishing combat", "Bosses never stop attacking and there is no opening at all."), Single(2));

        var (settled, replaced) = ThemeGroupingValidator.Settle(grouping, Request);

        Assert.Equal(("Parry timing", "Deflect windows feel inconsistent."), (settled.Groups[0].Title, settled.Groups[0].Summary));
        Assert.Equal([1, 0], settled.Groups[0].Members);
        Assert.Contains("\"bosses never stop attacking and there is no opening at all\"", Assert.Single(replaced), StringComparison.Ordinal);
    }

    [Fact]
    public void Settle_WithoutCopiedWords_StillReplacesTheText_ButQuotesNoReview()
    {
        var grouping = Of(new([1, 0], true, "Punishing combat", "Bosses never stop attacking and there is no opening at all."), Single(2));

        var (settled, replaced) = ThemeGroupingValidator.Settle(grouping, Request, showCopiedWords: false);

        Assert.Equal("Parry timing", settled.Groups[0].Title);
        Assert.DoesNotContain("bosses never stop", Assert.Single(replaced), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Settle_MergedGroupWithoutText_TakesTheLargestMembersText()
    {
        var (settled, _) = ThemeGroupingValidator.Settle(Of(new([0, 1], true, null, null), Single(2)), Request);

        Assert.Equal("Parry timing", settled.Groups[0].Title);
    }

    [Fact]
    public void Settle_GoodTextAndDroppedGroups_AreKept()
    {
        var grouping = Of(new([0, 1], true, "Punishing combat", "Parries and bosses feel unfair."), new([2], false, null, null));

        var (settled, replaced) = ThemeGroupingValidator.Settle(grouping, Request);

        Assert.Equal(grouping.Groups, settled.Groups);
        Assert.Empty(replaced);
    }

    private static readonly ThemeGroupingRequest Five = new("Sekiro", Polarity.Positive,
    [
        new("Parry combat", "Deflecting attacks feels great.", 50, []),
        new("Rewarding difficulty", "Beating hard bosses feels earned.", 40, []),
        new("Learning curve", "Players improve step by step.", 30, []),
        new("Prosthetic tools", "The arm tools add variety.", 20, []),
        new("Great game", "Players love it.", 60, []),
    ]);

    [Fact]
    public void Spread_FewerGroupsThanMinimum_MovesTheLargestMemberOfTheLargestMergedGroupOut()
    {
        var (spread, moves) = ThemeGroupingValidator.Spread(Of(new([0, 1, 2, 3], true, "Combat mastery", "All about combat."), new([4], false, null, null)), Five, 3);

        Assert.Equal([[2, 3], [4], [0], [1]], spread.Groups.Select(g => g.Members.ToArray()));
        Assert.Equal(2, moves.Count);
    }

    [Fact]
    public void Spread_GroupThatLosesAMember_TakesItsLargestRemainingMembersText()
    {
        var (spread, _) = ThemeGroupingValidator.Spread(Of(new([0, 1, 2, 3], true, "Combat mastery", "All about combat."), new([4], false, null, null)), Five, 3);

        Assert.Equal(("Learning curve", "Players improve step by step."), (spread.Groups[0].Title, spread.Groups[0].Summary));
    }

    [Fact]
    public void Spread_FewerSpecificThemesThanMinimum_ChangesNothing()
    {
        var grouping = Of(new([0, 1], true, "Combat mastery", "All about combat."), new([2, 3, 4], false, null, null));

        var (spread, moves) = ThemeGroupingValidator.Spread(grouping, Five, 3);

        Assert.Same(grouping, spread);
        Assert.Empty(moves);
    }

    [Fact]
    public void Spread_GenericGroups_AreNeverSplit()
    {
        var (spread, _) = ThemeGroupingValidator.Spread(Of(new([0, 1], true, "Combat mastery", "All about combat."), Single(2), new([3, 4], false, null, null)), Five, 3);

        Assert.Contains(spread.Groups, g => !g.Specific && g.Members.SequenceEqual([3, 4]));
        Assert.Equal(3, spread.Groups.Count(g => g.Specific));
    }

    [Fact]
    public void Spread_EnoughGroups_ChangesNothing()
    {
        var grouping = Of(new([0, 1], true, "Combat mastery", "All about combat."), Single(2), Single(3), new([4], false, null, null));

        Assert.Same(grouping, ThemeGroupingValidator.Spread(grouping, Five, 3).Grouping);
    }

    [Fact]
    public void Spread_Ties_BreakByLowestIndex()
    {
        var even = new ThemeGroupingRequest("Sekiro", Polarity.Positive, [.. Enumerable.Range(0, 4).Select(i => new CandidateTheme($"Theme {i}", "Summary.", 10, []))]);

        var (spread, _) = ThemeGroupingValidator.Spread(Of(new([3, 2], true, "B", "B."), new([1, 0], true, "A", "A.")), even, 3);

        Assert.Equal([0], spread.Groups[^1].Members);
    }

    [Fact]
    public void Spread_SplitsTheMergedGroupWithMostReviews()
    {
        // [3, 1] covers 60 reviews, [0, 2] 80: the second one is split although it comes later.
        var (spread, _) = ThemeGroupingValidator.Spread(Of(new([1, 3], true, "Hard", "Hard."), new([0, 2], true, "Combat", "Combat.")), Five, 3);

        Assert.Equal([0], spread.Groups[^1].Members);
        Assert.Equal([2], spread.Groups[1].Members);
    }

    [Fact]
    public void Spread_GroupLeftWithOneMember_HasNoTextOfItsOwn()
    {
        var (spread, _) = ThemeGroupingValidator.Spread(Of(new([0, 1], true, "Combat mastery", "All about combat."), Single(2)), Five, 3);

        Assert.Equal((null, null), (spread.Groups[0].Title, spread.Groups[0].Summary));
    }

    [Fact]
    public void Spread_NeverOffersTheSameTitleTwice()
    {
        var twins = new ThemeGroupingRequest("Sekiro", Polarity.Positive,
        [
            new("Parry combat", "Deflecting feels great.", 50, []),
            new("parry combat ", "Deflecting is satisfying.", 40, []),
            new("Rewarding difficulty", "Hard bosses feel earned.", 30, []),
        ]);

        var (spread, _) = ThemeGroupingValidator.Spread(Of(new ThemeGroup([0, 1, 2], true, "Combat mastery", "All about combat.")), twins, 3);

        Assert.Equal([[0, 1], [2]], spread.Groups.Select(g => g.Members.ToArray()));
        Assert.Equal("Parry combat", spread.Groups[0].Title);
    }
}
