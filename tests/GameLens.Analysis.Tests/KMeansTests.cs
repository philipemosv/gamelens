namespace GameLens.Analysis.Tests;

public class KMeansTests
{
    /// <summary>Three tight groups far apart, in 4 dimensions.</summary>
    private static List<float[]> Blobs()
    {
        var random = new Random(1);
        float[][] centres = [[1, 0, 0, 0], [0, 1, 0, 0], [0, 0, 1, 0]];
        return [.. Enumerable.Range(0, 90).Select(i =>
            centres[i % 3].Select(v => v + (float)((random.NextDouble() - 0.5) * 0.1)).ToArray())];
    }

    [Fact]
    public void Cluster_SeparatesDistinctGroups()
    {
        var points = Blobs();

        var result = KMeans.Cluster(points, k: 3, seed: 42);

        for (var i = 3; i < points.Count; i++)
        {
            Assert.Equal(result.Assignments[i % 3], result.Assignments[i]);
        }

        Assert.Equal(3, result.Assignments.Distinct().Count());
    }

    [Fact]
    public void Cluster_SameSeed_SameResult()
    {
        var points = Blobs();

        Assert.Equal(KMeans.Cluster(points, 5, seed: 9).Assignments, KMeans.Cluster(points, 5, seed: 9).Assignments);
    }

    [Fact]
    public void Cluster_FewerPointsThanClusters_Fails()
    {
        Assert.Throws<ArgumentException>(() => KMeans.Cluster([[1f], [2f]], k: 3, seed: 1));
    }
}
