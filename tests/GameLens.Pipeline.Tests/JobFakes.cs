using System.Collections.Concurrent;

using GameLens.Analysis;
using GameLens.Core.Steam;

namespace GameLens.Pipeline.Tests;

/// <summary>The jobs table in memory, with the same transition rule as the SQL.</summary>
internal sealed class FakeJobStore : IJobStore
{
    public Dictionary<string, JobState> Jobs { get; } = new(StringComparer.Ordinal);

    public List<(string RequestId, JobState Target, string Detail)> Moves { get; } = [];

    /// <summary>What RequestAnalysisAsync answers; null: create the job with the name "Celeste".</summary>
    public AnalysisRequestResult? Answer { get; set; }

    public Exception? Failure { get; set; }

    public int Requests { get; private set; }

    public RequestLimits? LastLimits { get; private set; }

    public Task<AnalysisRequestResult> RequestAnalysisAsync(
        uint appId, string requestId, Requester requester, string? fallbackName, RequestLimits limits, CancellationToken cancellationToken)
    {
        Requests++;
        LastLimits = limits;
        if (Failure is not null)
        {
            throw Failure;
        }

        if (Answer is not null)
        {
            return Task.FromResult(Answer);
        }

        Jobs[requestId] = JobState.Queued;
        return Task.FromResult(new AnalysisRequestResult(RequestOutcome.Created, requestId, JobState.Queued, "Celeste"));
    }

    public Task<bool> MoveAsync(string requestId, JobState target, string detail, CancellationToken cancellationToken)
    {
        Moves.Add((requestId, target, detail));
        if (!Jobs.TryGetValue(requestId, out var current) || !JobStates.AllowedFrom(target).Contains(current))
        {
            return Task.FromResult(false);
        }

        Jobs[requestId] = target;
        return Task.FromResult(true);
    }
}

internal sealed class FakeCollectSender : ICollectSender
{
    public List<CollectRequest> Sent { get; } = [];

    public Exception? Failure { get; set; }

    public Task SendAsync(CollectRequest request, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Sent.Add(request);
        return Task.CompletedTask;
    }
}

internal sealed class FakeAppList(params AppListPage[] pages) : ISteamAppList
{
    public List<uint> Calls { get; } = [];

    public Task<AppListPage> GetPageAsync(uint lastAppId, CancellationToken cancellationToken)
    {
        Calls.Add(lastAppId);
        return Task.FromResult(pages[Calls.Count - 1]);
    }
}

internal sealed class FakeCatalogStore : ICatalogStore
{
    public List<CatalogGame> Games { get; } = [];

    public Task<long> UpsertAsync(IReadOnlyCollection<CatalogGame> games, CancellationToken cancellationToken)
    {
        Games.AddRange(games);
        return Task.FromResult((long)games.Count);
    }
}

internal sealed class InMemoryEmbeddingStore : IEmbeddingStore
{
    public ConcurrentDictionary<string, float[]> Vectors { get; } = new(StringComparer.Ordinal);

    public Task<IReadOnlyDictionary<string, float[]>> GetAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, float[]>>(keys.Where(Vectors.ContainsKey).Distinct().ToDictionary(k => k, k => Vectors[k]));

    /// <summary>Writes fail, as if the database were unavailable.</summary>
    public bool Down { get; set; }

    public Task AddAsync(IReadOnlyCollection<KeyValuePair<string, float[]>> embeddings, CancellationToken cancellationToken)
    {
        if (Down)
        {
            throw new InvalidOperationException("database unavailable");
        }

        foreach (var (key, vector) in embeddings)
        {
            Vectors.TryAdd(key, vector);
        }

        return Task.CompletedTask;
    }
}

internal sealed class FakeSpendLedger : ISpendLedger
{
    public List<(string Id, string RequestId, SpendEntry Entry)> Entries { get; } = [];

    public List<string> FailedIds { get; } = [];

    public SpendTotals Totals { get; set; } = new(0, 0, OwnerJob: false);

    public bool FailNext { get; set; }

    public Task RecordAsync(string entryId, string requestId, SpendEntry entry, CancellationToken cancellationToken)
    {
        if (FailNext)
        {
            FailNext = false;
            FailedIds.Add(entryId);
            throw new InvalidOperationException("database down");
        }

        if (Entries.All(e => e.Id != entryId))
        {
            Entries.Add((entryId, requestId, entry));
        }

        return Task.CompletedTask;
    }

    public Task<SpendTotals> TotalsAsync(string requestId, CancellationToken cancellationToken) => Task.FromResult(Totals);
}
