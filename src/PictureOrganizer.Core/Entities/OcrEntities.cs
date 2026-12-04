namespace PictureOrganizer.Core.Entities;

/// <summary>Represents a 2D bounding box in pixel coordinates.</summary>
public sealed record OcrBox(int X, int Y, int Width, int Height);

/// <summary>A single word detected with its text, confidence score, and bounding box.</summary>
public sealed record OcrWord(string Text, float Confidence, OcrBox Box);

/// <summary>A recognized line of text consisting of one or more words.</summary>
public sealed record OcrLine(string Text, float Confidence, IReadOnlyList<OcrWord> Words, OcrBox Box);

/// <summary>The outcome of an OCR extraction pass over an image.</summary>
public sealed record OcrResult(
    bool Success,
    IReadOnlyList<OcrLine> Lines,
    string FullText,
    long LatencyMs,
    string? Error)
{
    public static OcrResult Ok(IReadOnlyList<OcrLine> lines, long latencyMs)
    {
        var fullText = string.Join(System.Environment.NewLine, lines.Select(line => line.Text));
        return new OcrResult(true, lines, fullText, latencyMs, null);
    }

    public static OcrResult Fail(string error) =>
        new(false, [], string.Empty, 0, error);
}

/// <summary>Model pack availability facts reported by IOcrExtractor.Describe().</summary>
public sealed record OcrModelInfo(
    bool IsAvailable,
    string ModelDirectory,
    string? Description,
    string? UnavailableReason)
{
    public static OcrModelInfo Missing(string directory, string reason) =>
        new(false, directory, null, reason);
}
