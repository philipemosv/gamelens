using GameLens.Analysis;
using GameLens.Core.Analysis;
using GameLens.Core.Games;
using GameLens.Core.Steam;
using GameLens.Publishing;

using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

/// <summary>
/// Handles one analyze message: themes from the snapshot (Bedrock + DeepSeek), then the report on
/// the site. Idempotent: themes.json is keyed by request id and checked first, paid results are
/// cached by content hash in the data bucket, and publishing overwrites.
/// </summary>
/// <param name="workRoot">Local scratch space (Lambda: /tmp). Cleared per request.</param>
/// <param name="embeddingStore">Shared embeddings (pgvector). Without it they stay in cache/{appId}/embeddings.jsonl.</param>
/// <param name="spend">Records what the run spends and refuses a paid run over the spend caps (D-048). Without it nothing is recorded or capped.</param>
/// <param name="metrics">Cost, rejected answers and embedding reuse of each attempt that reached the paid calls (D-049).</param>
public sealed partial class AnalyzeJob(
    IObjectStore data,
    ThemeAnalyzer analyzer,
    ReportPublisher publisher,
    AnalyzerOptions analyzerOptions,
    PipelineOptions options,
    int writerAttempts,
    string workRoot,
    ILogger<AnalyzeJob> logger,
    IEmbeddingStore? embeddingStore = null,
    SpendRecorder? spend = null,
    IMetrics? metrics = null)
{
    /// <summary>
    /// Time left to save paid results after the deadline token fires. Part of the Lambda's 75 s
    /// margin: final embedding flush (15 s) + spend flush (5 s) + this (20 s) + closing the job on
    /// the last receive (20 s).
    /// </summary>
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(20);

    public async Task HandleAsync(AnalyzeRequest request, CancellationToken cancellationToken)
    {
        var manifestObject = await data.GetAsync(StorageKeys.Manifest(request.AppId, request.RequestId), cancellationToken).ConfigureAwait(false)
            ?? throw new TerminalPipelineException($"No complete snapshot for request {request.RequestId}.");
        var manifest = PipelineJson.Deserialize(manifestObject.Content, PipelineJson.Context.SnapshotManifest, "manifest.json");
        var game = new Game(manifest.Name, new SteamAppId(manifest.AppId), manifest.ReviewsSince, manifest.ReleaseDate);
        var monthly = await data.GetAsync(StorageKeys.Monthly(request.AppId, request.RequestId), cancellationToken).ConfigureAwait(false)
            ?? throw new TerminalPipelineException($"Snapshot of request {request.RequestId} has no monthly.json.");
        var series = ContractJson.ReadSeries(new MemoryStream(monthly.Content));

        var themesKey = StorageKeys.Themes(request.AppId, request.RequestId);
        AnalysisResult? result;
        if (await data.GetAsync(themesKey, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            LogThemesExist(request.RequestId);
            result = ContractJson.ReadAnalysis(new MemoryStream(existing.Content));
        }
        else
        {
            result = await AnalyseAsync(request, game, cancellationToken).ConfigureAwait(false);
        }

        await publisher.PublishAsync(game, series, result, cancellationToken).ConfigureAwait(false);
    }

    private void EmitRunMetrics(AnalyzeRequest request, AnalysisPlan plan, SpendTally? run)
    {
        if (metrics is null)
        {
            return;
        }

        var reviews = plan.Sample.Positive.Count + plan.Sample.Negative.Count;
        List<MetricValue> values = reviews == 0
            ? []
            : [new(MetricNames.EmbeddingsReused, Math.Clamp(100.0 * (reviews - plan.ReviewsToEmbed) / reviews, 0, 100), MetricUnit.Percent)];
        if (run is not null)
        {
            values.Add(new(MetricNames.AnalysisCostUsd, run.MicroUsd / 1_000_000d, MetricUnit.None));
            values.Add(new(MetricNames.AnswersRejected, run.RejectedAnswers, MetricUnit.Count));
        }

        if (values.Count > 0)
        {
            metrics.Emit(values, request.RequestId, request.AppId);
        }
    }

    private async Task<AnalysisResult?> AnalyseAsync(AnalyzeRequest request, Game game, CancellationToken cancellationToken)
    {
        var reviewsObject = await data.GetAsync(StorageKeys.Reviews(request.AppId, request.RequestId), cancellationToken).ConfigureAwait(false)
            ?? throw new TerminalPipelineException($"Snapshot of request {request.RequestId} has no reviews.jsonl.");

        ReviewSample sample;
        try
        {
            sample = ReviewSampler.Draw(PipelineJson.ReadReviews(reviewsObject.Content), analyzerOptions.Sample);
        }
        catch (InsufficientReviewsException ex)
        {
            // Not a failure: the page shows the chart and says there are too few reviews for themes.
            LogChartOnly(game.Name, ex.Message);
            return null;
        }

        var work = Path.Combine(workRoot, request.RequestId);
        if (Directory.Exists(work))
        {
            Directory.Delete(work, recursive: true);
        }

        Directory.CreateDirectory(work);
        if (spend is not null)
        {
            // Left over by a run of this container that was cut short.
            await spend.FlushAsync(request.RequestId, final: false, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var cacheFiles = await DownloadCacheAsync(request.AppId, work, cancellationToken).ConfigureAwait(false);
            AnalysisOutcome outcome;
            using (var cache = new AnalysisCache(work, embeddingStore))
            {
                await cache.PreloadEmbeddingsAsync(analyzer.EmbeddingKeys(sample), cancellationToken).ConfigureAwait(false);
                var plan = analyzer.Plan(sample, cache, writerAttempts);
                LogPlan(game.Name, plan.ReviewsToEmbed, plan.EstimatedUsd);
                if (plan.EstimatedUsd > options.MaxUsdPerRun)
                {
                    throw new TerminalPipelineException(
                        $"{game.Name}: worst-case estimate US$ {plan.EstimatedUsd} is over the cap of US$ {options.MaxUsdPerRun} per run.");
                }

                // Checked again here (also at request time): jobs queued before the cap was reached
                // would otherwise all run. Themes already computed never get here (publish only).
                if (spend is not null && await spend.RefusalAsync(request.RequestId, cancellationToken).ConfigureAwait(false) is { } refusal)
                {
                    throw new TerminalPipelineException($"{game.Name}: {refusal}");
                }

                var before = spend?.Tally();
                try
                {
                    outcome = await analyzer.RunAsync(game.Name, plan, cache,
                        spend is null ? null : ct => spend.FlushAsync(request.RequestId, final: false, ct), cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    if (spend is not null)
                    {
                        // Before the cache: the bounded flush must fit the deadline margin, and spend is the number that matters.
                        await spend.FlushAsync(request.RequestId, final: true, CancellationToken.None).ConfigureAwait(false);
                    }

                    // Also on failure and on the deadline: what was paid for is kept for the retry.
                    await SaveCacheAsync(request.AppId, work, cacheFiles).ConfigureAwait(false);

                    // Per attempt, also failed or cut by the deadline: a retry really paid again (D-048, D-049).
                    // After the cache: nothing here may cost what was paid for.
                    EmitRunMetrics(request, plan, before is null ? null : spend!.Tally() - before);
                }
            }

            var themes = AnalysisJson.Serialize(outcome.Result);
            await data.PutAsync(StorageKeys.Assignments(request.AppId, request.RequestId),
                AnalysisJson.Serialize(new AssignmentsFile(AnalysisJson.Sha256(themes), outcome.Assignments, outcome.ThemeOrder)),
                StorageKeys.Json, cancellationToken).ConfigureAwait(false);
            await data.PutAsync(StorageKeys.Themes(request.AppId, request.RequestId), themes, StorageKeys.Json, cancellationToken)
                .ConfigureAwait(false);
            return outcome.Result;
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>Never throws: a failed upload must not replace the analysis's own outcome (a terminal error would become a retry).</summary>
    private async Task SaveCacheAsync(uint appId, string work, Dictionary<string, long> downloaded)
    {
        try
        {
            using var save = new CancellationTokenSource(SaveTimeout);
            await UploadCacheAsync(appId, work, downloaded, save.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Any failure here is logged; the paid results are only lost for the cache.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogCacheNotSaved(ex.GetType().Name, ex.Message);
        }
    }

    /// <returns>Size of each downloaded file, to upload only what changed.</returns>
    private async Task<Dictionary<string, long>> DownloadCacheAsync(uint appId, string work, CancellationToken cancellationToken)
    {
        var prefix = StorageKeys.Cache(appId);
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var key in await data.ListAsync(prefix, cancellationToken).ConfigureAwait(false))
        {
            var path = LocalPath(work, key[prefix.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (await data.DownloadAsync(key, path, cancellationToken).ConfigureAwait(false))
            {
                sizes[path] = new FileInfo(path).Length;
            }
        }

        var bytes = sizes.Values.Sum();
        LogCacheDownloaded(sizes.Count, bytes);
        return sizes;
    }

    private async Task UploadCacheAsync(uint appId, string work, Dictionary<string, long> downloaded, CancellationToken cancellationToken)
    {
        var root = Path.Combine(work, "cache");
        if (!Directory.Exists(root))
        {
            return;
        }

        var uploaded = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(p => !p.EndsWith(".tmp", StringComparison.Ordinal)))
        {
            // Cache files are append-only or write-once: a changed size means new content.
            if (downloaded.TryGetValue(path, out var size) && size == new FileInfo(path).Length)
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
            await data.UploadAsync(path, StorageKeys.Cache(appId) + relative, StorageKeys.JsonLines, cancellationToken).ConfigureAwait(false);
            uploaded++;
        }

        LogCacheUploaded(uploaded);
    }

    private static string LocalPath(string work, string relative)
    {
        var root = Path.GetFullPath(Path.Combine(work, "cache"));
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Cache key escapes the cache folder: {relative}");
        }

        return path;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: themes already computed, publishing only")]
    private partial void LogThemesExist(string requestId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game}: no themes ({Reason}); publishing the chart only")]
    private partial void LogChartOnly(string game, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game}: {ToEmbed} reviews to embed, worst-case estimate US$ {Usd}")]
    private partial void LogPlan(string game, int toEmbed, decimal usd);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cache: {Files} files ({Bytes} bytes) downloaded")]
    private partial void LogCacheDownloaded(int files, long bytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cache not saved ({Type}: {Reason}); the next run pays again for what is missing")]
    private partial void LogCacheNotSaved(string type, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cache: {Files} new or grown files uploaded")]
    private partial void LogCacheUploaded(int files);
}
