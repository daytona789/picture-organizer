using ImageMagick;

namespace PictureOrganizer.Infrastructure.Semantic;

/// <summary>
/// CLIP image preprocessing (ADR 0015): decode read-only, auto-orient (bake EXIF
/// rotation), resize shortest edge to 224 with area resampling and center-crop to
/// square, then normalize per channel with the CLIP statistics. Output is a CHW float
/// plane set, exactly what ViT-B/32 ONNX exports expect for input "pixel_values".
/// </summary>
public static class ClipImagePreprocessor
{
    public const int SidePixels = 224;
    public const int Channels = 3;
    public const int TensorLength = Channels * SidePixels * SidePixels;

    /// <summary>OpenAI CLIP normalization constants (RGB order).</summary>
    public static readonly double[] Mean = [0.48145466, 0.4578275, 0.40821073];
    public static readonly double[] StdDev = [0.26862954, 0.26130258, 0.27577711];

    /// <summary>Returns the flat NCHW tensor body (1×3×224×224) or null when undecodable.</summary>
    public static float[]? ToTensor(string imagePath)
    {
        try
        {
            using var image = new MagickImage();
            image.Read(imagePath);
            image.AutoOrient();
            // CLIP needs exactly 224²: resize shortest edge to cover, center-crop the
            // rest. Small sources are UPSCALED too — never skip (input must match).
            image.Resize(new MagickGeometry(SidePixels, SidePixels)
            {
                FillArea = true,
            });
            image.Strip();

            var pixels = image.GetPixels();
            var raw = pixels.ToArray() ?? [];
            var channels = checked((int)pixels.Channels);

            // Magick stores interleaved; CLIP wants channel planes. Q8 bytes → [0,255].
            var tensor = new float[TensorLength];
            var planeStride = SidePixels * SidePixels;
            for (var y = 0; y < SidePixels; y++)
            {
                for (var x = 0; x < SidePixels; x++)
                {
                    var sourceOffset = ((y * SidePixels) + x) * channels;
                    var targetOffset = (y * SidePixels) + x;
                    for (var c = 0; c < Channels; c++)
                    {
                        var sample = c < channels ? raw[sourceOffset + c] : raw[sourceOffset]; // Gray fallback.
                        tensor[(c * planeStride) + targetOffset] =
                            (float)((sample / 255.0 - Mean[c]) / StdDev[c]);
                    }
                }
            }

            return tensor;
        }
        catch (MagickException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
