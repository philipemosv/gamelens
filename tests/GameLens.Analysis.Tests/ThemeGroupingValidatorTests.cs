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
    public void Validate_MergedGroupWithoutText_IsRejected()
    {
        var errors = ThemeGroupingValidator.Validate(Of(new([0, 1], true, null, null), Single(2)), Request);

        Assert.Contains(errors, e => e.Contains("title is empty", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_MergedTextCopyingAMemberReview_IsRejected()
    {
        var grouping = Of(new([0, 1], true, "Punishing combat", "Bosses never stop attacking and there is no opening at all."), Single(2));

        Assert.Contains(ThemeGroupingValidator.Validate(grouping, Request), e => e.Contains("copies", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_DroppedGroup_NeedsNoText()
    {
        Assert.Empty(ThemeGroupingValidator.Validate(Of(new([0, 1], false, null, null), Single(2)), Request));
    }
}
