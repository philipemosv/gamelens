namespace GameLens.Core.Reviews;

/// <summary>One point of the "positive reviews over time" chart.</summary>
public sealed record MonthlyScore(string Month, int Positive, int Negative)
{
    public int Total => Positive + Negative;
}
