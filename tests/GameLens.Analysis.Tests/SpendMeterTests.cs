namespace GameLens.Analysis.Tests;

public class SpendMeterTests
{
    private static SpendMeter Meter() => new(new SpendPrices());

    [Fact]
    public void Drain_PricesCacheHitMissOutputAndEmbeddingsSeparately()
    {
        var meter = Meter();
        meter.AddChat(cacheHitTokens: 1_000_000, cacheMissTokens: 1_000_000, outputTokens: 1_000_000);
        meter.AddEmbedding(1_000_000);

        // 0.006 + 0.30 + 1.20 + 0.12 US$ = 1,626,000 micro-US$
        Assert.Equal(new SpendEntry(1_000_000, 1_000_000, 1_000_000, 1_000_000, 1_626_000), meter.Drain());
    }

    [Fact]
    public void Drain_RoundsUp_SoSmallCallsNeverAddUpToLess()
    {
        var meter = Meter();
        meter.AddChat(0, 1, 0);   // 0.30 micro-US$

        Assert.Equal(1, meter.Drain()!.MicroUsd);
    }

    [Fact]
    public void Drain_TakesWhatWasSpentSinceTheLastDrain()
    {
        var meter = Meter();
        meter.AddEmbedding(100);

        Assert.NotNull(meter.Drain());
        Assert.Null(meter.Drain());
    }

    [Fact]
    public void Tally_KeepsCountingAcrossDrains_SoARunIsTheDifferenceOfTwoReadings()
    {
        var meter = Meter();
        meter.AddChat(0, 1_000_000, 0);
        var before = meter.Tally();
        meter.Drain();
        meter.AddChat(0, 1_000_000, 0);
        meter.AddRejectedAnswer();

        Assert.Equal(new SpendTally(300_000, 1), meter.Tally() - before);
    }

    [Fact]
    public void AddUnknownChat_ChargesTheWholeInputUncachedAndTheMaximumOutput()
    {
        var meter = Meter();
        meter.AddUnknownChat(estimatedInputTokens: 1_000, maxOutputTokens: 500);

        Assert.Equal(new SpendEntry(0, 1_000, 500, 0, 900), meter.Drain());   // 300 + 600
    }

    [Fact]
    public async Task MeteredEmbeddingClient_ChargesOnlySuccessfulCalls_ByEstimatedTokens()
    {
        var meter = Meter();
        var client = new MeteredEmbeddingClient(new FailingOnce(), meter);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.EmbedAsync(["12345678"], TestContext.Current.CancellationToken));
        await client.EmbedAsync(["12345678", "1234"], TestContext.Current.CancellationToken);

        Assert.Equal(3, meter.Drain()!.EmbeddingTokens);   // 2 + 1, the failed call not charged
    }

    private sealed class FailingOnce : IEmbeddingClient
    {
        private static readonly float[] Unit = [1f];

        private bool _failed;

        public string ModelKey => "fake";

        public int MaxBatchSize => 96;

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            if (!_failed)
            {
                _failed = true;
                throw new InvalidOperationException("throttled");
            }

            return Task.FromResult<IReadOnlyList<float[]>>([.. texts.Select(_ => Unit)]);
        }
    }
}
