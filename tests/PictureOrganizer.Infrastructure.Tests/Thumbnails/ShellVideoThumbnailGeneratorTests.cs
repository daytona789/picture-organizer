using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Infrastructure.Thumbnails;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Thumbnails;

public sealed class ShellVideoThumbnailGeneratorTests
{
    [Fact]
    public async Task GenerateAsync_with_empty_or_whitespace_path_throws()
    {
        var generator = new ShellVideoThumbnailGenerator();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            generator.GenerateAsync("", "C:\\thumb.jpg", 256));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            generator.GenerateAsync("C:\\video.mp4", "", 256));
    }

    [Fact]
    public async Task GenerateAsync_with_zero_or_negative_edge_throws()
    {
        var generator = new ShellVideoThumbnailGenerator();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            generator.GenerateAsync("C:\\video.mp4", "C:\\thumb.jpg", 0));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            generator.GenerateAsync("C:\\video.mp4", "C:\\thumb.jpg", -10));
    }

    [Fact]
    public async Task GenerateAsync_with_non_existent_file_returns_null()
    {
        var generator = new ShellVideoThumbnailGenerator();

        var result = await generator.GenerateAsync(
            "C:\\non_existent_path_xyz_12345\\video.mp4",
            "C:\\temp\\thumb.jpg",
            256);

        Assert.Null(result);
    }

    [Fact]
    public async Task MagickThumbnailGenerator_delegates_to_custom_video_generator_for_videos()
    {
        var fakeVideoGen = new FakeVideoThumbnailGenerator();
        var generator = new MagickThumbnailGenerator(fakeVideoGen);

        var result = await generator.GenerateAsync("C:\\folder\\sample.mp4", "C:\\folder\\sample_thumb.jpg", 256);

        Assert.NotNull(result);
        Assert.Equal(1, fakeVideoGen.GenerateCallCount);
        Assert.Equal(256, result.WidthPx);
        Assert.Equal(144, result.HeightPx);
    }

    [Fact]
    public async Task MagickThumbnailGenerator_delegates_crop_to_custom_video_generator_for_videos()
    {
        var fakeVideoGen = new FakeVideoThumbnailGenerator();
        var generator = new MagickThumbnailGenerator(fakeVideoGen);

        var result = await generator.GenerateCropAsync("C:\\folder\\sample.mov", "C:\\folder\\sample_crop.jpg", 10, 10, 100, 100, 200);

        Assert.NotNull(result);
        Assert.Equal(1, fakeVideoGen.CropCallCount);
    }

    private sealed class FakeVideoThumbnailGenerator : IThumbnailGenerator
    {
        public int GenerateCallCount { get; private set; }
        public int CropCallCount { get; private set; }

        public Task<GeneratedThumbnail?> GenerateAsync(
            string sourcePath,
            string destinationPath,
            int maxEdgePixels,
            CancellationToken cancellationToken = default)
        {
            GenerateCallCount++;
            return Task.FromResult<GeneratedThumbnail?>(new GeneratedThumbnail(maxEdgePixels, 144, 1920, 1080));
        }

        public Task<GeneratedThumbnail?> GenerateCropAsync(
            string sourcePath,
            string destinationPath,
            int x,
            int y,
            int width,
            int height,
            int maxEdgePixels,
            CancellationToken cancellationToken = default)
        {
            CropCallCount++;
            return Task.FromResult<GeneratedThumbnail?>(new GeneratedThumbnail(maxEdgePixels, maxEdgePixels, width, height));
        }
    }
}
