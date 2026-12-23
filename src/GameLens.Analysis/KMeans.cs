namespace GameLens.Analysis;

public sealed record Clustering(int[] Assignments, float[][] Centroids, double Inertia);

/// <summary>
/// k-means with k-means++ seeding. Deterministic for a given seed and input order: several
/// restarts, the one with the lowest inertia (sum of squared distances) wins. On normalized
/// vectors, Euclidean distance ranks neighbours the same way as cosine similarity.
/// </summary>
public static class KMeans
{
    public static Clustering Cluster(IReadOnlyList<float[]> points, int k, int seed, int restarts = 5, int maxIterations = 100)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(k, 1);
        if (points.Count < k)
        {
            throw new ArgumentException($"Need at least {k} points, got {points.Count}.", nameof(points));
        }

        Clustering? best = null;
        for (var r = 0; r < restarts; r++)
        {
            var result = Run(points, k, new Random(seed + r), maxIterations);
            if (best is null || result.Inertia < best.Inertia)
            {
                best = result;
            }
        }

        return best!;
    }

#pragma warning disable CA5394 // Not security: seeded Random gives reproducible clusters.
    private static Clustering Run(IReadOnlyList<float[]> points, int k, Random random, int maxIterations)
    {
        var centroids = SeedPlusPlus(points, k, random);
        var assignments = new int[points.Count];
        Array.Fill(assignments, -1);

        for (var iteration = 0; iteration < maxIterations; iteration++)
        {
            var changed = false;
            for (var i = 0; i < points.Count; i++)
            {
                var nearest = Nearest(points[i], centroids);
                if (nearest != assignments[i])
                {
                    assignments[i] = nearest;
                    changed = true;
                }
            }

            if (!changed)
            {
                break;
            }

            centroids = Recompute(points, assignments, k, centroids);
        }

        var inertia = 0d;
        for (var i = 0; i < points.Count; i++)
        {
            inertia += SquaredDistance(points[i], centroids[assignments[i]]);
        }

        return new Clustering(assignments, centroids, inertia);
    }

    /// <summary>Each next centroid is picked with probability proportional to its squared distance from the nearest one.</summary>
    private static float[][] SeedPlusPlus(IReadOnlyList<float[]> points, int k, Random random)
    {
        var centroids = new List<float[]> { (float[])points[random.Next(points.Count)].Clone() };
        var distances = new double[points.Count];
        while (centroids.Count < k)
        {
            var total = 0d;
            for (var i = 0; i < points.Count; i++)
            {
                distances[i] = centroids.Min(c => SquaredDistance(points[i], c));
                total += distances[i];
            }

            var target = random.NextDouble() * total;
            var chosen = points.Count - 1;
            for (var i = 0; i < points.Count; i++)
            {
                target -= distances[i];
                if (target <= 0)
                {
                    chosen = i;
                    break;
                }
            }

            centroids.Add((float[])points[chosen].Clone());
        }

        return [.. centroids];
    }
#pragma warning restore CA5394

    private static float[][] Recompute(IReadOnlyList<float[]> points, int[] assignments, int k, float[][] previous)
    {
        var dimensions = points[0].Length;
        var sums = new double[k][];
        var counts = new int[k];
        for (var c = 0; c < k; c++)
        {
            sums[c] = new double[dimensions];
        }

        for (var i = 0; i < points.Count; i++)
        {
            var c = assignments[i];
            counts[c]++;
            for (var d = 0; d < dimensions; d++)
            {
                sums[c][d] += points[i][d];
            }
        }

        var centroids = new float[k][];
        for (var c = 0; c < k; c++)
        {
            if (counts[c] == 0)
            {
                // Empty cluster: move it to the point farthest from its current centroid.
                var farthest = Enumerable.Range(0, points.Count)
                    .MaxBy(i => SquaredDistance(points[i], previous[assignments[i]]));
                centroids[c] = (float[])points[farthest].Clone();
                continue;
            }

            centroids[c] = [.. sums[c].Select(s => (float)(s / counts[c]))];
        }

        return centroids;
    }

    internal static int Nearest(float[] point, float[][] centroids)
    {
        var best = 0;
        var bestDistance = double.MaxValue;
        for (var c = 0; c < centroids.Length; c++)
        {
            var distance = SquaredDistance(point, centroids[c]);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = c;
            }
        }

        return best;
    }

    internal static double SquaredDistance(float[] a, float[] b)
    {
        var sum = 0d;
        for (var d = 0; d < a.Length; d++)
        {
            var diff = (double)a[d] - b[d];
            sum += diff * diff;
        }

        return sum;
    }
}
