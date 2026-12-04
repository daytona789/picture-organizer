namespace PictureOrganizer.Core.Faces;

/// <summary>
/// Groups face embeddings by pairwise cosine similarity using transitive union-find
/// (ADR 0020) — the same chaining semantics as perceptual similarity clustering:
/// a≈b and b≈c merges a, b, c even when a vs c falls below threshold. Pure logic,
/// no dependencies; the production milestone decides persistence and thresholds.
/// </summary>
public static class FaceClusterer
{
    /// <summary>Default cosine threshold: SFace reference value from OpenCV Zoo.</summary>
    public const double DefaultThreshold = 0.363;

    /// <summary>
    /// Clusters embeddings. Returns one cluster id per input (0..K-1, dense); identical
    /// inputs always share an id. Threshold is a minimum cosine similarity.
    /// </summary>
    public static int[] Cluster(IReadOnlyList<float[]> embeddings, double threshold = DefaultThreshold)
    {
        ArgumentNullException.ThrowIfNull(embeddings);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threshold);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(threshold, 1.0);

        var count = embeddings.Count;
        if (count == 0)
        {
            return [];
        }

        var parent = new int[count];
        for (var i = 0; i < count; i++)
        {
            parent[i] = i;
        }

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }

            return x;
        }

        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb)
            {
                parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
            }
        }

        for (var i = 0; i < count; i++)
        {
            for (var j = i + 1; j < count; j++)
            {
                if (Cosine(embeddings[i], embeddings[j]) >= threshold)
                {
                    Union(i, j);
                }
            }
        }

        // Dense-renumber roots so ids are stable and small.
        var rootToId = new Dictionary<int, int>(count);
        var result = new int[count];
        for (var i = 0; i < count; i++)
        {
            var root = Find(i);
            if (!rootToId.TryGetValue(root, out var id))
            {
                id = rootToId.Count;
                rootToId[root] = id;
            }

            result[i] = id;
        }

        return result;
    }

    /// <summary>Computes cosine similarity between two unit vectors.</summary>
    public static double Cosine(float[] a, float[] b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Length != b.Length || a.Length == 0)
        {
            throw new ArgumentException("Embeddings must be non-empty and of equal length.");
        }

        double dot = 0;
        double normA = 0;
        double normB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
            normA += (double)a[i] * a[i];
            normB += (double)b[i] * b[i];
        }

        if (normA == 0 || normB == 0)
        {
            return 0;
        }

        return dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
    }
}
