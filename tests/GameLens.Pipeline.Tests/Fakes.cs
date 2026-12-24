using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

using GameLens.Analysis;
using GameLens.Core.Reviews;
using GameLens.Core.Steam;

namespace GameLens.Pipeline.Tests;

/// <summary>An S3 bucket in memory, with ETags and conditional writes.</summary>
internal sealed class InMemoryObjectStore : IObjectStore
{
    private int _version;

    public ConcurrentDictionary<string, (byte[] Content, string ETag, ObjectHeaders Headers)> Objects { get; } = new(StringComparer.Ordinal);

    /// <summary>Runs before each conditional write: lets a test play "another writer got there first".</summary>
    public Action<string>? BeforeConditionalPut { get; set; }

    public byte[] Read(string key) => Objects[key].Content;

    public Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(Objects.TryGetValue(key, out var o) ? new StoredObject(o.Content, o.ETag) : null);

    /// <summary>How many next plain puts fail, as if S3 were unreachable.</summary>
    public int FailPuts { get; set; }

    public Task PutAsync(string key, byte[] content, ObjectHeaders headers, CancellationToken cancellationToken)
    {
        if (FailPuts > 0)
        {
            FailPuts--;
            throw new HttpRequestException("S3 unreachable");
        }

        Objects[key] = (content, NextETag(), headers);
        return Task.CompletedTask;
    }

    public Task<bool> TryPutAsync(string key, byte[] content, ObjectHeaders headers, string? ifMatchETag, CancellationToken cancellationToken)
    {
        BeforeConditionalPut?.Invoke(key);
        lock (Objects)
        {
            var exists = Objects.TryGetValue(key, out var current);
            if (ifMatchETag is null ? exists : !exists || current.ETag != ifMatchETag)
            {
                return Task.FromResult(false);
            }

            Objects[key] = (content, NextETag(), headers);
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([.. Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)]);

    public async Task<bool> DownloadAsync(string key, string path, CancellationToken cancellationToken)
    {
        if (!Objects.TryGetValue(key, out var o))
        {
            return false;
        }

        await File.WriteAllBytesAsync(path, o.Content, cancellationToken);
        return true;
    }

    public async Task UploadAsync(string path, string key, ObjectHeaders headers, CancellationToken cancellationToken) =>
        Objects[key] = (await File.ReadAllBytesAsync(path, cancellationToken), NextETag(), headers);

    public Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        foreach (var key in keys)
        {
            Objects.TryRemove(key, out _);
        }

        return Task.CompletedTask;
    }

    private string NextETag() => "\"" + Interlocked.Increment(ref _version).ToString(CultureInfo.InvariantCulture) + "\"";
}

internal sealed class FakeSender : IAnalyzeSender
{
    public ConcurrentQueue<AnalyzeRequest> Sent { get; } = new();

    public Task SendAsync(AnalyzeRequest request, CancellationToken cancellationToken)
    {
        Sent.Enqueue(request);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Steam with a fixed set of reviews, spread evenly over each month. Answers counts for any date
/// range (query_summary) and newest-first pages filtered by polarity, like the real API.
/// </summary>
internal sealed class FakeSteam : ISteamReviewClient
{
    private readonly List<Review> _reviews = [];

    public ConcurrentQueue<(DateRange Range, int PageSize, ReviewKind Kind)> Calls { get; } = new();

    /// <param name="eligibleEvery">Every n-th review has a long, eligible text; the others are too short.</param>
    public static FakeSteam WithMonths(DateOnly firstDay, IReadOnlyList<(int Positive, int Negative)> months, int eligibleEvery = 1)
    {
        var steam = new FakeSteam();
        var id = 0;
        for (var m = 0; m < months.Count; m++)
        {
            var start = new DateTimeOffset(firstDay.Year, firstDay.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(m);
            if (m == 0)
            {
                start = new DateTimeOffset(firstDay.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            }

            var end = new DateTimeOffset(firstDay.Year, firstDay.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(m + 1);
            var total = months[m].Positive + months[m].Negative;
            for (var i = 0; i < total; i++)
            {
                var created = start.AddSeconds((end - start).TotalSeconds * (i + 0.5) / total);
                // Polarities interleaved evenly through the month.
                var up = (long)(i + 1) * months[m].Positive / total > (long)i * months[m].Positive / total;
                steam._reviews.Add(MakeReview(++id, created, up, eligibleEvery));
            }
        }

        return steam;
    }

    public int Count => _reviews.Count;

    public Task<ReviewPage> GetPageAsync(
        SteamAppId appId, DateRange range, string cursor, CancellationToken cancellationToken, int pageSize = ISteamReviewClient.FullPageSize,
        ReviewKind kind = ReviewKind.All)
    {
        Calls.Enqueue((range, pageSize, kind));
        var inRange = _reviews.Where(r => r.CreatedAt >= range.Start && r.CreatedAt < range.End).ToList();
        var matching = inRange.Where(r => kind == ReviewKind.All || r.VotedUp == (kind == ReviewKind.Positive)).ToList();
        var summary = new ReviewSummary(matching.Count, matching.Count(r => r.VotedUp), matching.Count(r => !r.VotedUp));
        var page = matching.OrderByDescending(r => r.CreatedAt).Take(pageSize).ToList();
        return Task.FromResult(new ReviewPage(page, "next", summary));
    }

    private static Review MakeReview(int id, DateTimeOffset created, bool up, int eligibleEvery)
    {
        var topic = (up ? 4 : 0) + (id % 4);
        var text = id % eligibleEvery == 0
            ? $"Review {id} is mostly about topic-{topic} and explains it in a few sentences of useful detail."
            : "short";
        return new Review(id.ToString("D7", CultureInfo.InvariantCulture), created, created, "english", up, 600, 0, false, text);
    }
}

/// <summary>Small analysis fakes: each eligible review names its topic ("topic-N"), and the fakes answer from it.</summary>
internal static partial class FakeAnalysis
{
    public static int TopicOf(string text) => int.Parse(TopicPattern().Match(text).Groups[1].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"topic[- ](\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex TopicPattern();

    internal sealed class Embeddings : IEmbeddingClient
    {
        private int _calls;

        public int Calls => _calls;

        /// <summary>Called after each batch: lets a test hit the deadline in the middle of a run.</summary>
        public Action<int>? AfterBatch { get; set; }

        public string ModelKey => "fake/8";

        public int MaxBatchSize => 50;

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var calls = Interlocked.Increment(ref _calls);
            IReadOnlyList<float[]> vectors = [.. texts.Select(text =>
            {
                var vector = new float[8];
                vector[TopicOf(text)] = 1f;
                vector[(text.Length + TopicOf(text)) % 8] += 0.01f * (text.Length % 5);
                return vector;
            })];
            AfterBatch?.Invoke(calls);
            return Task.FromResult(vectors);
        }
    }

    internal sealed class Writer : IThemeWriter
    {
        public string ModelKey => "fake-writer";

        public string GroupingModelKey => "fake-grouper";

        public Task<ThemeDraft> DescribeAsync(ThemeRequest request, CancellationToken cancellationToken)
        {
            var topic = TopicOf(request.Reviews[0]);
            return Task.FromResult(new ThemeDraft($"Topic {topic}", $"Players discuss topic {topic} at length.", topic % 4 != 0, "fake-model-1"));
        }

        public Task<ThemeGrouping> GroupAsync(ThemeGroupingRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new ThemeGrouping([.. request.Themes.Select((t, i) => new ThemeGroup([i], true, null, null))], "fake-model-1"));
    }

    internal sealed class Classifier : IThemeClassifier
    {
        public string ModelKey => "fake-classifier";

        public Task<JudgeAnswer> LabelAsync(JudgeRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new JudgeAnswer([.. request.Reviews.Select(review =>
            {
                var topic = TopicOf(review).ToString(CultureInfo.InvariantCulture);
                var theme = request.Themes.FirstOrDefault(t => t.Title.EndsWith(" " + topic, StringComparison.Ordinal));
                return new JudgeLabel(theme?.Number ?? 0, []);
            })], "fake-model-1"));
    }
}
