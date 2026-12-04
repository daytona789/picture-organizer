using PictureOrganizer.Core.Faces;
using Xunit;

namespace PictureOrganizer.Core.Tests;

public sealed class FaceClustererTests
{
    private static float[] Unit(float x, float y) => Normalize([x, y]);

    private static float[] Normalize(float[] v)
    {
        var norm = Math.Sqrt(v.Sum(value => (double)value * value));
        return [.. v.Select(value => (float)(value / norm))];
    }

    [Fact]
    public void Empty_input_yields_empty_result()
    {
        Assert.Empty(FaceClusterer.Cluster([]));
    }

    [Fact]
    public void Identical_embeddings_share_a_cluster()
    {
        var a = Unit(1, 0);
        var b = Unit(1, 0);

        var clusters = FaceClusterer.Cluster([a, b]);

        Assert.Equal(clusters[0], clusters[1]);
    }

    [Fact]
    public void Orthogonal_embeddings_stay_separate_above_default_threshold()
    {
        var clusters = FaceClusterer.Cluster([Unit(1, 0), Unit(0, 1)]);

        Assert.NotEqual(clusters[0], clusters[1]);
    }

    [Fact]
    public void Moderate_threshold_merges_close_vectors_into_one_cluster()
    {
        // Pairwise cosines ≈ 0.71–0.92; all above 0.5.
        var clusters = FaceClusterer.Cluster(
            [Unit(1, 0), Unit(0.9239f, 0.3827f), Unit(0.7071f, 0.7071f)],
            threshold: 0.5);

        Assert.All(clusters, id => Assert.Equal(clusters[0], id));
    }

    [Fact]
    public void Transitive_chaining_merges_indirect_pairs()
    {
        // a≈b (30°) and b≈c (60°) both clear the 0.45 threshold; a vs c (90°) is far
        // below it. Union-find chaining must still merge all three into one cluster.
        var a = Unit(1, 0);
        var b = Normalize([0.8660f, 0.5f]);
        var c = Unit(0, 1);

        var similarityAB = FaceClusterer.Cosine(a, b);
        var similarityBC = FaceClusterer.Cosine(b, c);
        var similarityAC = FaceClusterer.Cosine(a, c);
        Assert.True(similarityAB > 0.85, similarityAB.ToString());
        Assert.True(similarityBC is > 0.49 and < 0.55, similarityBC.ToString());
        Assert.True(similarityAC < 0.05);

        var clusters = FaceClusterer.Cluster([a, b, c], threshold: 0.45);

        Assert.Equal([clusters[0], clusters[0], clusters[0]], clusters);
    }

    [Fact]
    public void Cluster_ids_are_dense_and_ordered_by_first_appearance()
    {
        var alone = Unit(1, 0);
        var pairA = Unit(0, 1);
        var pairB = Unit(0, 1);

        var clusters = FaceClusterer.Cluster([pairA, alone, pairB]);

        Assert.Equal([0, 1, 0], clusters);
    }
}
