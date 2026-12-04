using System.IO;
using ImageMagick;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Thumbnails;

/// <summary>
/// Renders JPEG derivatives with Magick.NET for images, and delegates to ShellVideoThumbnailGenerator
/// for video formats (ADR 0042). Auto-orients (bakes EXIF rotation), strips
/// all metadata from the derivative (originals keep theirs untouched), and preserves
/// aspect ratio within the long-edge budget.
/// </summary>
public sealed class MagickThumbnailGenerator(IThumbnailGenerator? videoThumbnailGenerator = null) : IThumbnailGenerator
{
    private const int JpegQuality = 85;
    private readonly IThumbnailGenerator? _videoThumbnailGenerator = videoThumbnailGenerator ?? (OperatingSystem.IsWindows() ? new ShellVideoThumbnailGenerator() : null);

    public async Task<GeneratedThumbnail?> GenerateAsync(
        string sourcePath,
        string destinationPath,
        int maxEdgePixels,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEdgePixels, 1);

        var ext = Path.GetExtension(sourcePath);
        if (MediaFormats.IsVideo(ext) && _videoThumbnailGenerator is not null)
        {
            return await _videoThumbnailGenerator.GenerateAsync(sourcePath, destinationPath, maxEdgePixels, cancellationToken);
        }

        using var image = new MagickImage();
        try
        {
            await image.ReadAsync(sourcePath, cancellationToken);
        }
        catch (MagickException)
        {
            return null; // Undecodable/corrupt: caller records a warning, run continues.
        }

        image.AutoOrient();
        var sourceWidth = checked((int)image.Width); // Display-oriented source size...
        var sourceHeight = checked((int)image.Height);
        image.Strip(); // Drop EXIF etc. AFTER orienting so rotation stays baked in.
        var edge = checked((uint)maxEdgePixels);
        image.Resize(new MagickGeometry(edge, edge)
        {
            Greater = true, // Never upscale small sources ('>' geometry flag).
        });
        image.Quality = JpegQuality;

        var destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        await image.WriteAsync(destinationPath, MagickFormat.Jpeg, cancellationToken);
        return new GeneratedThumbnail(
            checked((int)image.Width),
            checked((int)image.Height),
            sourceWidth,
            sourceHeight);
    }

    public async Task<GeneratedThumbnail?> GenerateCropAsync(
        string sourcePath,
        string destinationPath,
        int x,
        int y,
        int width,
        int height,
        int maxEdgePixels,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEdgePixels, 1);

        var ext = Path.GetExtension(sourcePath);
        if (MediaFormats.IsVideo(ext) && _videoThumbnailGenerator is not null)
        {
            return await _videoThumbnailGenerator.GenerateCropAsync(sourcePath, destinationPath, x, y, width, height, maxEdgePixels, cancellationToken);
        }

        using var image = new MagickImage();
        try
        {
            await image.ReadAsync(sourcePath, cancellationToken);
        }
        catch (MagickException)
        {
            return null;
        }

        image.AutoOrient();
        image.Strip();

        var marginX = (int)(width * 0.25);
        var marginY = (int)(height * 0.25);
        var cropX = Math.Max(0, x - marginX);
        var cropY = Math.Max(0, y - marginY);
        var cropW = Math.Min((int)image.Width - cropX, width + (2 * marginX));
        var cropH = Math.Min((int)image.Height - cropY, height + (2 * marginY));

        if (cropW <= 0 || cropH <= 0)
        {
            return null;
        }

        image.Crop(new MagickGeometry(cropX, cropY, checked((uint)cropW), checked((uint)cropH)));
        image.ResetPage();
        var edge = checked((uint)maxEdgePixels);
        image.Resize(new MagickGeometry(edge, edge));
        image.Quality = JpegQuality;

        var destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        await image.WriteAsync(destinationPath, MagickFormat.Jpeg, cancellationToken);
        return new GeneratedThumbnail(
            checked((int)image.Width),
            checked((int)image.Height),
            cropW,
            cropH);
    }
}
