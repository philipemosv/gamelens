using System.Globalization;

using GameLens.Core.Reviews;

namespace GameLens.Analysis;

/// <summary>A review prepared for analysis.</summary>
public sealed record SampledReview(string Id, bool VotedUp, DateTimeOffset CreatedAt, string Text);

public sealed record SampleOptions(int StartMonths = 12, int MinPerPolarity = 500, int MaxPerPolarity = 2000, int Seed = 20190322);

/// <param name="From">First day of the oldest month in the window.</param>
/// <param name="To">Date of the newest review.</param>
public sealed record ReviewSample(
    DateOnly From,
    DateOnly To,
    int Months,
    int EligiblePositive,
    int EligibleNegative,
    IReadOnlyList<SampledReview> Positive,
    IReadOnlyList<SampledReview> Negative);

public sealed class InsufficientReviewsException(string message) : Exception(message);

/// <summary>Chooses the review window and draws a reproducible sample from it.</summary>
public static class ReviewSampler
{
    /// <summary>
    /// The window starts at the last <see cref="SampleOptions.StartMonths"/> months (themes should
    /// describe the game as it is now) and grows backwards, one month at a time, until each
    /// polarity has at least <see cref="SampleOptions.MinPerPolarity"/> eligible reviews. Old games
    /// get few negative reviews per month; clustering a few hundred points gives unstable themes.
    /// </summary>
    public static ReviewSample Draw(IEnumerable<Review> reviews, SampleOptions options)
    {
        // Clean, filter and drop duplicates once. Sorting by id makes every later step independent
        // of file order.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var eligible = new List<SampledReview>();
        foreach (var review in reviews.OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            var text = ReviewText.Clean(review.Text);
            if (ReviewText.IsEligible(text) && seen.Add(ReviewText.DuplicateKey(text)))
            {
                eligible.Add(new SampledReview(review.Id, review.VotedUp, review.CreatedAt, text));
            }
        }

        if (eligible.Count == 0)
        {
            throw new InsufficientReviewsException("No eligible reviews.");
        }

        var newest = eligible.Max(r => r.CreatedAt).UtcDateTime;
        var newestMonth = new DateOnly(newest.Year, newest.Month, 1);
        var oldest = eligible.Min(r => r.CreatedAt).UtcDateTime;
        var oldestMonth = new DateOnly(oldest.Year, oldest.Month, 1);

        var months = options.StartMonths;
        DateOnly from;
        List<SampledReview> positive, negative;
        while (true)
        {
            from = newestMonth.AddMonths(-(months - 1));
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var inWindow = eligible.Where(r => r.CreatedAt >= start).ToList();
            positive = [.. inWindow.Where(r => r.VotedUp)];
            negative = [.. inWindow.Where(r => !r.VotedUp)];

            var enough = positive.Count >= options.MinPerPolarity && negative.Count >= options.MinPerPolarity;
            if (enough || from <= oldestMonth)
            {
                break;
            }

            months++;
        }

        if (positive.Count < options.MinPerPolarity || negative.Count < options.MinPerPolarity)
        {
            throw new InsufficientReviewsException(string.Create(CultureInfo.InvariantCulture,
                $"Only {positive.Count} positive and {negative.Count} negative eligible reviews in the whole history; at least {options.MinPerPolarity} of each are needed."));
        }

        return new ReviewSample(
            from,
            DateOnly.FromDateTime(newest),
            months,
            positive.Count,
            negative.Count,
            Pick(positive, options.MaxPerPolarity, options.Seed),
            Pick(negative, options.MaxPerPolarity, options.Seed + 1));
    }

    /// <summary>Seeded uniform sample, returned in id order. Same input and seed, same sample.</summary>
    internal static List<SampledReview> Pick(List<SampledReview> items, int max, int seed)
    {
        if (items.Count <= max)
        {
            return items;
        }

        var shuffled = items.ToArray();
#pragma warning disable CA5394 // Not security: a fixed seed is the point (reproducible sample).
        new Random(seed).Shuffle(shuffled);
#pragma warning restore CA5394
        return [.. shuffled.Take(max).OrderBy(r => r.Id, StringComparer.Ordinal)];
    }
}
