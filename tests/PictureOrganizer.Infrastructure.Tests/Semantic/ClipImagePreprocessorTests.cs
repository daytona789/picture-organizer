using System.IO;
using ImageMagick;
using PictureOrganizer.Infrastructure.Semantic;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Semantic;

/// <summary>CLIP image preprocessing: geometry, channel layout, normalization math.</summary>
public sealed class ClipImagePreprocessorTests
{
    [Fact]
    public void Constant_image_normalizes_to_known_plane_means()
    {
        var path = WriteConstantImage(640, 480, 128);

        var tensor = ClipImagePreprocessor.ToTensor(path);

        Assert.NotNull(tensor);
        Assert.Equal(ClipImagePreprocessor.TensorLength, tensor.Length);

        var planeStride = ClipImagePreprocessor.SidePixels * ClipImagePreprocessor.SidePixels;
        for (var c = 0; c < ClipImagePreprocessor.Channels; c++)
        {
            var expected = (128 / 255.0 - ClipImagePreprocessor.Mean[c]) / ClipImagePreprocessor.StdDev[c];
            var planeMean = 0.0;
            for (var i = 0; i < planeStride; i++)
            {
                planeMean += tensor[(c * planeStride) + i];
            }

            planeMean /= planeStride;
            Assert.Equal(expected, planeMean, 4); // Area resampling keeps a constant constant.
        }
    }

    [Fact]
    public void Channel_planes_differ_for_colored_input()
    {
        // Pure red source: R plane near its normalized value, G/B planes far below.
        var path = WriteConstantImage(64, 64, red: 200, green: 0, blue: 0);
        var tensor = ClipImagePreprocessor.ToTensor(path)!;

        var center = (110 * ClipImagePreprocessor.SidePixels) + 110;
        Assert.NotEqual(tensor[center], tensor[ClipImagePreprocessor.SidePixels * ClipImagePreprocessor.SidePixels + center]);
    }

    [Fact]
    public void Undecodable_file_returns_null_not_exception()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-preproc-" + Guid.NewGuid().ToString("N") + ".jpg");
        File.WriteAllText(path, "definitely not an image");
        try
        {
            Assert.Null(ClipImagePreprocessor.ToTensor(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_file_returns_null()
    {
        Assert.Null(ClipImagePreprocessor.ToTensor(@"C:\nonexistent\" + Guid.NewGuid().ToString("N") + ".jpg"));
    }

    private static string WriteConstantImage(uint width, uint height, byte level)
    {
        return WriteConstantImage(width, height, level, level, level);
    }

    private static string WriteConstantImage(uint width, uint height, byte red, byte green, byte blue)
    {
        using var image = new MagickImage(new MagickColor(red, green, blue), width, height);
        var path = Path.Combine(
            Path.GetTempPath(),
            "po-preproc-" + Guid.NewGuid().ToString("N") + ".jpg");
        image.Write(path, MagickFormat.Jpeg);
        return path;
    }
}
