namespace GameLens.Core.Reviews;

/// <summary>One page of reviews plus the cursor that points to the next page.</summary>
/// <param name="Summary">Only present on the first page (cursor "*").</param>
public sealed record ReviewPage(
    IReadOnlyList<Review> Reviews,
    string? NextCursor,
    ReviewSummary? Summary);

/// <summary>Counts for the whole queried range, not just this page.</summary>
public sealed record ReviewSummary(int TotalReviews, int TotalPositive, int TotalNegative);
