namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Level-3 AI contract (docs/local-ai.md): an optional local face pipeline that detects
/// faces in a picture and produces one embedding vector per face for grouping. Never a
/// mandatory dependency: implementations fail soft when the model pack is absent or a
/// decode fails — result objects, never exceptions across the seam. Everything runs on
/// device; originals are opened read-only and nothing leaves the machine.
/// </summary>
public interface IFaceAnalyzer
{
    /// <summary>Pack/model facts right now; cheap, safe to call repeatedly.</summary>
    FaceModelInfo Describe();

    /// <summary>
    /// Detects faces in one picture and embeds each as a unit-length vector suitable
    /// for cosine comparison (see FaceClusterer). Returns a result object — never
    /// throws for unavailable/broken-pack/undecodable conditions.
    /// </summary>
    Task<FaceAnalysisResult> AnalyzeAsync(string imagePath, CancellationToken cancellationToken = default);
}

/// <summary>Facts about the local face model pack.</summary>
public sealed record FaceModelInfo(
    bool IsAvailable,

    /// <summary>Expected pack directory on disk.</summary>
    string PackDirectory,

    /// <summary>Short human description when available.</summary>
    string? Detail,

    /// <summary>Why the pack is unavailable; null when available.</summary>
    string? UnavailableReason)
{
    public static FaceModelInfo Missing(string packDirectory, string reason) =>
        new(false, packDirectory, null, reason);
}

/// <summary>One detected face: box in image pixels plus its unit-length embedding.</summary>
public sealed record DetectedFace(
    int X,
    int Y,
    int Width,
    int Height,
    float DetectionScore,
    float[] Embedding);

/// <summary>One analysis attempt, or a plain-language error.</summary>
public sealed record FaceAnalysisResult(
    bool Success,
    IReadOnlyList<DetectedFace> Faces,

    /// <summary>Wall-clock round trip in milliseconds; 0 when nothing ran.</summary>
    double LatencyMs,
    string? Error,
    bool IsCanceled = false)
{
    public static FaceAnalysisResult Ok(IReadOnlyList<DetectedFace> faces, double latencyMs) =>
        new(true, faces, latencyMs, null);

    public static FaceAnalysisResult Fail(string error) => new(false, [], 0, error);

    public static FaceAnalysisResult Canceled() => new(false, [], 0, "Operation canceled.", IsCanceled: true);
}
