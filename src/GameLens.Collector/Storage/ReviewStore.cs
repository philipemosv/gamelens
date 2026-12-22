using System.Text.Json;

using GameLens.Core.Reviews;
using GameLens.Core.Steam;

namespace GameLens.Collector.Storage;

/// <summary>
/// File layout for one game:
/// <code>
/// {root}/{appId}/raw/{yyyy-MM}.jsonl   one review per line
/// {root}/{appId}/manifest.json         status per month
/// {root}/{appId}/monthly.json          chart series
/// </code>
/// Every file is written to a ".tmp" file first and then renamed. A rename is atomic, so a final
/// file is either complete or absent, never half written.
/// </summary>
internal sealed class ReviewStore
{
    private readonly string _gameDirectory;
    private readonly string _rawDirectory;

    public ReviewStore(string rootDirectory, SteamAppId appId)
    {
        _gameDirectory = Path.Combine(rootDirectory, appId.ToString());
        _rawDirectory = Path.Combine(_gameDirectory, "raw");
    }

    /// <summary>Creates the folders for a full collection (the series-only mode does not need raw/).</summary>
    public void EnsureRawDirectory() => Directory.CreateDirectory(_rawDirectory);

    private void EnsureGameDirectory() => Directory.CreateDirectory(_gameDirectory);

    public string ManifestPath => Path.Combine(_gameDirectory, "manifest.json");
    public string MonthlyPath => Path.Combine(_gameDirectory, "monthly.json");

    public string PartitionPath(string monthKey) => Path.Combine(_rawDirectory, $"{monthKey}.jsonl");

    public bool HasPartition(string monthKey) => File.Exists(PartitionPath(monthKey));

    public PartitionWriter OpenPartition(string monthKey) => new(PartitionPath(monthKey));

    public CollectionManifest? LoadManifest()
    {
        if (!File.Exists(ManifestPath))
        {
            return null;
        }

        using var stream = File.OpenRead(ManifestPath);
        return JsonSerializer.Deserialize(stream, CollectorJson.Context.CollectionManifest);
    }

    public Task SaveManifestAsync(CollectionManifest manifest, CancellationToken cancellationToken) =>
        WriteAtomicallyAsync(ManifestPath, stream =>
            JsonSerializer.SerializeAsync(stream, manifest, CollectorJson.Context.CollectionManifest, cancellationToken));

    /// <summary>
    /// The only writer of monthly.json, used by both the full collection and the series-only mode.
    /// </summary>
    public Task SaveMonthlyAsync(MonthlySeries series, CancellationToken cancellationToken) =>
        WriteAtomicallyAsync(MonthlyPath, stream =>
            JsonSerializer.SerializeAsync(stream, series, CollectorJson.Context.MonthlySeries, cancellationToken));

    /// <summary>A manifest means a full collection exists: that mode owns this game's series.</summary>
    public bool HasFullCollection => File.Exists(ManifestPath);

    private async Task WriteAtomicallyAsync(string path, Func<Stream, Task> write)
    {
        EnsureGameDirectory();
        var temp = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temp))
            {
                await write(stream).ConfigureAwait(false);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            // Only left behind if the write was cancelled or failed.
            File.Delete(temp);
        }
    }
}

/// <summary>
/// Streams one month's reviews to "{month}.jsonl.tmp". <see cref="CompleteAsync"/> renames it to
/// the final name; disposing without completing deletes the temporary file.
/// </summary>
internal sealed class PartitionWriter : IAsyncDisposable
{
    private static readonly byte[] NewLine = "\n"u8.ToArray();

    private readonly string _finalPath;
    private readonly string _tempPath;
    private readonly FileStream _stream;
    private bool _completed;

    public PartitionWriter(string finalPath)
    {
        _finalPath = finalPath;
        _tempPath = finalPath + ".tmp";
        _stream = File.Create(_tempPath);
    }

    public async Task WriteAsync(Review review, CancellationToken cancellationToken)
    {
        await JsonSerializer.SerializeAsync(_stream, review, CollectorJson.Context.Review, cancellationToken).ConfigureAwait(false);
        await _stream.WriteAsync(NewLine, cancellationToken).ConfigureAwait(false);
    }

    public async Task CompleteAsync()
    {
        await _stream.FlushAsync().ConfigureAwait(false);
        await _stream.DisposeAsync().ConfigureAwait(false);
        File.Move(_tempPath, _finalPath, overwrite: true);
        _completed = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (_completed)
        {
            return;
        }

        await _stream.DisposeAsync().ConfigureAwait(false);
        File.Delete(_tempPath);
    }
}
