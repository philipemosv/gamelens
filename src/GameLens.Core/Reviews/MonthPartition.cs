namespace GameLens.Core.Reviews;

/// <summary>
/// One unit of collection work: the reviews created during one calendar month.
/// </summary>
/// <param name="Range">The month's time range.</param>
/// <param name="IsOpen">
/// True for the current month: it still receives reviews, so it is never treated as
/// complete and is collected again on every run.
/// </param>
public sealed record MonthPartition(DateRange Range, bool IsOpen)
{
    public string Key => Range.MonthKey;
}
