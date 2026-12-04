namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Level-2 AI contract (docs/local-ai.md): a local ONNX embedding model projecting
/// images and text into one shared vector space, enabling natural-language photo search.
/// Implementations must load lazily, degrade gracefully when no model is installed
/// (never throw for "model missing"), and read image files strictly read-only.
/// </summary>
public interface IImageTextEmbedder
{
    /// <summary>What is installed right now; safe to call repeatedly.</summary>
    EmbeddingModelInfo Describe();

    /// <summary>Embeds one image file (any processable format). Read-only access.</summary>
    Task<ImageTextEmbeddingResult> EmbedImageAsync(string imagePath, CancellationToken cancellationToken = default);

    /// <summary>Embeds one text query in the same space as images.</summary>
    Task<ImageTextEmbeddingResult> EmbedTextAsync(string text, CancellationToken cancellationToken = default);
}

/// <summary>Facts about the locally installed embedding model pack.</summary>
public sealed record EmbeddingModelInfo(
    bool IsAvailable,

    /// <summary>Expected model directory; shown in diagnostics even when missing.</summary>
    string ModelDirectory,

    /// <summary>Human-readable model identity when available (e.g. "CLIP ViT-B/32").</summary>
    string? Description,

    /// <summary>Embedding dimensionality when known/loaded; null otherwise.</summary>
    int? Dimensions,

    /// <summary>Why the model is unavailable; null when available.</summary>
    string? UnavailableReason)
{
    public static EmbeddingModelInfo Missing(string modelDirectory, string reason) =>
        new(false, modelDirectory, null, null, reason);
}

/// <summary>One embedding attempt: a vector or a plain-language error, never both.</summary>
public sealed record ImageTextEmbeddingResult(EmbeddingVector? Vector, string? Error)
{
    public bool Success => Vector is not null && Error is null;

    public static ImageTextEmbeddingResult Ok(EmbeddingVector vector) => new(vector, null);

    public static ImageTextEmbeddingResult Fail(string error) => new(null, error);
}

/// <summary>An embedding: fixed-length float vector in the model's shared space.</summary>
public sealed record EmbeddingVector(float[] Values)
{
    /// <summary>Cosine similarity in [-1, 1]; vectors are normalized on the fly.</summary>
    public double CosineSimilarity(EmbeddingVector other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (other.Values.Length != Values.Length)
        {
            throw new ArgumentException("Embedding dimensions differ.", nameof(other));
        }

        double dot = 0, left = 0, right = 0;
        for (var i = 0; i < Values.Length; i++)
        {
            dot += (double)Values[i] * other.Values[i];
            left += (double)Values[i] * Values[i];
            right += (double)other.Values[i] * other.Values[i];
        }

        if (left == 0 || right == 0)
        {
            return 0;
        }

        return dot / (Math.Sqrt(left) * Math.Sqrt(right));
    }
}
