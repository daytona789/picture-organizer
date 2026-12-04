using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Extracts printed and scene text from photos using an offline OCR engine.
/// Original files are read-only and never modified.
/// </summary>
public interface IOcrExtractor
{
    /// <summary>Reports model pack presence and engine availability without running inference.</summary>
    OcrModelInfo Describe();

    /// <summary>
    /// Performs text detection and recognition on an image.
    /// Returns a failed result with an explanation when the model is unavailable or image cannot be decoded.
    /// </summary>
    Task<OcrResult> ExtractTextAsync(string imagePath, CancellationToken cancellationToken = default);
}
