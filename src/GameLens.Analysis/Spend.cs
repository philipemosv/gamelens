namespace GameLens.Analysis;

/// <summary>
/// US$ per 1M tokens used to price what a run spends (D-048). DeepSeek is priced at its peak rates
/// at all times, so the cap never underestimates; raw tokens are kept, so the real cost can be
/// recomputed. Cohere Embed v4 gives no token count: its tokens are estimated from text length.
/// </summary>
public sealed class SpendPrices
{
    public const string SectionName = "Spend";

    public decimal ChatCacheHitPerMillion { get; set; } = 0.006m;

    public decimal ChatCacheMissPerMillion { get; set; } = 0.30m;

    public decimal ChatOutputPerMillion { get; set; } = 1.20m;

    public decimal EmbeddingPerMillion { get; set; } = 0.12m;
}

/// <summary>Tokens of one or more paid calls, and their price in micro-dollars (US$ 1 = 1,000,000), rounded up.</summary>
public sealed record SpendEntry(long ChatCacheHitTokens, long ChatCacheMissTokens, long ChatOutputTokens, long EmbeddingTokens, long MicroUsd);

/// <summary>Running totals of a <see cref="SpendMeter"/>; subtract two to get one run.</summary>
public sealed record SpendTally(long MicroUsd, long RejectedAnswers)
{
    public static SpendTally operator -(SpendTally after, SpendTally before)
    {
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(before);
        return new(after.MicroUsd - before.MicroUsd, after.RejectedAnswers - before.RejectedAnswers);
    }
}

/// <summary>
/// Adds up what paid calls cost while a run goes on; <see cref="Drain"/> takes the total so far
/// to be recorded. Thread-safe: embedding batches run in parallel. One per container, which runs
/// one message at a time (batch size 1), so a drain never mixes two runs.
/// </summary>
public sealed class SpendMeter(SpendPrices prices)
{
    private readonly Lock _gate = new();
    private long _hit;
    private long _miss;
    private long _output;
    private long _embedding;
    private long _drainedMicroUsd;
    private long _rejectedAnswers;

    /// <summary>A chat answer with a usage object: every attempt counts, also one rejected and retried.</summary>
    public void AddChat(long cacheHitTokens, long cacheMissTokens, long outputTokens)
    {
        lock (_gate)
        {
            _hit += Math.Max(0, cacheHitTokens);
            _miss += Math.Max(0, cacheMissTokens);
            _output += Math.Max(0, outputTokens);
        }
    }

    /// <summary>
    /// A chat call whose cost is unknown (timeout, 5xx, a body that did not parse): charged as the
    /// whole input uncached plus the maximum output, so the cap errs on the safe side.
    /// </summary>
    public void AddUnknownChat(long estimatedInputTokens, long maxOutputTokens) => AddChat(0, estimatedInputTokens, maxOutputTokens);

    public void AddEmbedding(long estimatedTokens)
    {
        lock (_gate)
        {
            _embedding += Math.Max(0, estimatedTokens);
        }
    }

    /// <summary>A chat answer rejected by validation (or unreadable) and asked again: a quality signal, reported per run (D-049).</summary>
    public void AddRejectedAnswer() => Interlocked.Increment(ref _rejectedAnswers);

    /// <summary>Takes what was spent since the last drain, or null when nothing was.</summary>
    public SpendEntry? Drain()
    {
        long hit, miss, output, embedding, microUsd;
        lock (_gate)
        {
            (hit, miss, output, embedding) = (_hit, _miss, _output, _embedding);
            _hit = _miss = _output = _embedding = 0;
            microUsd = MicroUsd(hit, miss, output, embedding);
            _drainedMicroUsd += microUsd;
        }

        return hit + miss + output + embedding == 0 ? null : new SpendEntry(hit, miss, output, embedding, microUsd);
    }

    /// <summary>
    /// Everything measured since the container started, drained or not, and never reset: a run's
    /// share is the difference between two readings, whether or not its ledger writes succeeded.
    /// </summary>
    public SpendTally Tally()
    {
        lock (_gate)
        {
            return new SpendTally(_drainedMicroUsd + MicroUsd(_hit, _miss, _output, _embedding), Interlocked.Read(ref _rejectedAnswers));
        }
    }

    /// <summary>tokens × (US$ per 1M) is already in micro-dollars; rounded up so many small calls never add up to less than they cost.</summary>
    internal long MicroUsd(long hit, long miss, long output, long embedding) =>
        (long)Math.Ceiling(hit * prices.ChatCacheHitPerMillion + miss * prices.ChatCacheMissPerMillion
            + output * prices.ChatOutputPerMillion + embedding * prices.EmbeddingPerMillion);

    /// <summary>Same rule as the run estimate: about 4 characters per token, rounded up.</summary>
    public static long EstimateTokens(string text) => (text.Length + 3) / 4;
}

/// <summary>
/// Charges each successful embedding call to the meter with its estimated tokens (the response has
/// no count). Cached texts never reach a client, so they cost nothing; a throttled call is not billed.
/// </summary>
public sealed class MeteredEmbeddingClient(IEmbeddingClient inner, SpendMeter spend) : IEmbeddingClient
{
    public string ModelKey => inner.ModelKey;

    public int MaxBatchSize => inner.MaxBatchSize;

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var vectors = await inner.EmbedAsync(texts, cancellationToken).ConfigureAwait(false);
        spend.AddEmbedding(texts.Sum(SpendMeter.EstimateTokens));
        return vectors;
    }
}
