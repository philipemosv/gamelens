using GameLens.Core.Reviews;

namespace GameLens.Analysis.Tests;

internal static class TestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A review long enough to be eligible, unique per id.</summary>
    public static Review Review(int id, bool votedUp, DateTimeOffset createdAt, string? topic = null) =>
        new(id.ToString("D6", System.Globalization.CultureInfo.InvariantCulture), createdAt, createdAt, "english", votedUp, 600, 0, false,
            $"Review number {id} talks about {topic ?? "the game"} in enough detail to be useful for clustering and theme naming.");

    public static IEnumerable<Review> Monthly(int months, int positivePerMonth, int negativePerMonth)
    {
        var id = 0;
        for (var m = 0; m < months; m++)
        {
            var date = Now.AddMonths(-m);
            for (var i = 0; i < positivePerMonth; i++)
            {
                yield return Review(++id, true, date);
            }

            for (var i = 0; i < negativePerMonth; i++)
            {
                yield return Review(++id, false, date);
            }
        }
    }
}
