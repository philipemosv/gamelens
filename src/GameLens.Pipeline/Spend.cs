using GameLens.Analysis;

using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

/// <summary>Spend caps in US$ (D-048). Section "Spend", shared with <see cref="SpendPrices"/>.</summary>
public sealed class SpendCaps
{
    public const string SectionName = SpendPrices.SectionName;

    public decimal DailyCapUsd { get; set; } = 2m;

    /// <summary>Below the US$ 20 monthly budget of D-039, which only alerts.</summary>
    public decimal MonthlyCapUsd { get; set; } = 15m;

    public long DailyMicroUsd => ToMicroUsd(DailyCapUsd);

    public long MonthlyMicroUsd => ToMicroUsd(MonthlyCapUsd);

    public static long ToMicroUsd(decimal usd) => (long)Math.Round(usd * 1_000_000m, MidpointRounding.AwayFromZero);
}

/// <param name="OwnerJob">The job was requested by the owner: never refused, still counted.</param>
public sealed record SpendTotals(long TodayMicroUsd, long MonthMicroUsd, bool OwnerJob);

/// <summary>The spend ledger in the database (GameLens.Database: table spend, migration 0002).</summary>
public interface ISpendLedger
{
    /// <summary>Idempotent on <paramref name="entryId"/>: a repeated write with the same id counts once.</summary>
    Task RecordAsync(string entryId, string requestId, SpendEntry entry, CancellationToken cancellationToken);

    Task<SpendTotals> TotalsAsync(string requestId, CancellationToken cancellationToken);
}

/// <summary>
/// Moves what the <see cref="SpendMeter"/> measured into the ledger, during the run (after each
/// phase) and at its end, so a killed Lambda loses at most one phase. One per container, like the
/// meter. An entry that could not be written stays pending with the same id and its own request,
/// so a later flush retries it without counting twice or under another analysis.
/// </summary>
public sealed partial class SpendRecorder(SpendMeter meter, ISpendLedger ledger, SpendCaps caps, ILogger<SpendRecorder> logger)
{
    /// <summary>What the meter measured since the container started (see <see cref="SpendMeter.Tally"/>).</summary>
    public SpendTally Tally() => meter.Tally();

    /// <summary>Longest wait for one whole flush, every pending entry included: part of the deadline margin (D-048).</summary>
    public static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly List<(string Id, string RequestId, SpendEntry Entry)> _pending = [];

    /// <summary>
    /// Never throws. A failed write is kept for the next flush and logged with everything still
    /// pending: as a warning during the run (the final flush retries it), as an error on the
    /// final flush (the pipeline alarm), when what is pending may be lost with the container.
    /// </summary>
    public async Task FlushAsync(string requestId, bool final, CancellationToken cancellationToken)
    {
        List<(string Id, string RequestId, SpendEntry Entry)> batch;
        lock (_gate)
        {
            if (meter.Drain() is { } fresh)
            {
                _pending.Add((Guid.NewGuid().ToString("D"), requestId, fresh));
            }

            batch = [.. _pending];
        }

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(FlushTimeout);
        foreach (var (id, owner, entry) in batch)
        {
            try
            {
                await ledger.RecordAsync(id, owner, entry, bounded.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    _pending.RemoveAll(p => p.Id == id);
                }
            }
#pragma warning disable CA1031 // Spend must never turn a finished or failing run into another outcome.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                long pending;
                lock (_gate)
                {
                    pending = _pending.Sum(p => p.Entry.MicroUsd);
                }

                if (final)
                {
                    LogNotRecorded(requestId, pending, ex.GetType().Name, ex.Message);
                }
                else
                {
                    LogNotRecordedYet(requestId, pending, ex.GetType().Name, ex.Message);
                }

                return;
            }
        }
    }

    /// <summary>The reason a paid run must not start, or null. Compares spend already recorded, never estimates.</summary>
    public async Task<string?> RefusalAsync(string requestId, CancellationToken cancellationToken)
    {
        var totals = await ledger.TotalsAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (totals.OwnerJob)
        {
            return null;
        }

        if (totals.TodayMicroUsd >= caps.DailyMicroUsd)
        {
            return $"Daily spend cap reached (US$ {caps.DailyCapUsd}).";
        }

        return totals.MonthMicroUsd >= caps.MonthlyMicroUsd ? $"Monthly spend cap reached (US$ {caps.MonthlyCapUsd})." : null;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Spend not recorded at the end of request {RequestId}: {MicroUsd} micro-US$ pending, lost if the container is recycled: {Type}: {Reason}")]
    private partial void LogNotRecorded(string requestId, long microUsd, string type, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Spend of request {RequestId} not recorded yet ({MicroUsd} micro-US$ pending, retried at the next flush): {Type}: {Reason}")]
    private partial void LogNotRecordedYet(string requestId, long microUsd, string type, string reason);
}
