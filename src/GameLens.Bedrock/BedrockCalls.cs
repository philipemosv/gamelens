using Amazon.BedrockRuntime.Model;

namespace GameLens.Bedrock;

/// <summary>Shared by the Bedrock embedding clients.</summary>
internal static class BedrockCalls
{
    /// <summary>
    /// Extra pauses after the SDK's own retries give up on throttling. Account quotas are per minute
    /// and can be far below the documented ones, so a long pause beats failing the whole run.
    /// </summary>
    public static readonly TimeSpan[] DefaultThrottlePauses = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120)];

    public static async Task<T> WithThrottlePausesAsync<T>(Func<Task<T>> call, IReadOnlyList<TimeSpan> pauses, CancellationToken cancellationToken)
    {
        for (var pause = 0; ; pause++)
        {
            try
            {
                return await call().ConfigureAwait(false);
            }
            catch (ThrottlingException) when (pause < pauses.Count)
            {
                await Task.Delay(pauses[pause], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static float[] Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var x in vector)
        {
            sum += (double)x * x;
        }

        if (sum == 0)
        {
            throw new InvalidDataException("The model returned a zero vector.");
        }

        var norm = Math.Sqrt(sum);
        return [.. vector.Select(x => (float)(x / norm))];
    }
}
