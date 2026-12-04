using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Core.Media;
using Xunit;

namespace PictureOrganizer.Core.Tests.Media;

public sealed class MediaFormatsTests
{
    [Theory]
    [InlineData(".mp4", true)]
    [InlineData(".mov", true)]
    [InlineData(".avi", true)]
    [InlineData(".mkv", true)]
    [InlineData(".webm", true)]
    [InlineData(".m4v", true)]
    [InlineData(".3gp", true)]
    [InlineData(".wmv", true)]
    [InlineData(".MP4", true)]
    [InlineData(".MOV", true)]
    [InlineData(".jpg", false)]
    [InlineData(".png", false)]
    [InlineData(".heic", false)]
    [InlineData(".txt", false)]
    public void IsVideo_identifies_video_extensions_correctly(string extension, bool expected)
    {
        Assert.Equal(expected, MediaFormats.IsVideo(extension));
        Assert.Equal(expected, ImageFormats.IsVideo(extension));
    }

    [Theory]
    [InlineData(".jpg", true)]
    [InlineData(".jpeg", true)]
    [InlineData(".png", true)]
    [InlineData(".webp", true)]
    [InlineData(".heic", true)]
    [InlineData(".heif", true)]
    [InlineData(".avif", true)]
    [InlineData(".JPG", true)]
    [InlineData(".mp4", false)]
    [InlineData(".mov", false)]
    public void IsImage_identifies_image_extensions_correctly(string extension, bool expected)
    {
        Assert.Equal(expected, MediaFormats.IsImage(extension));
        Assert.Equal(expected, ImageFormats.IsImage(extension));
    }

    [Theory]
    [InlineData(".jpg", true)]
    [InlineData(".png", true)]
    [InlineData(".mp4", true)]
    [InlineData(".mov", true)]
    [InlineData(".mkv", true)]
    [InlineData(".json", false)]
    [InlineData(".txt", false)]
    public void IsProcessable_includes_both_images_and_videos(string extension, bool expected)
    {
        Assert.Equal(expected, MediaFormats.IsProcessable(extension));
        Assert.Equal(expected, ImageFormats.IsProcessable(extension));
    }

    [Fact]
    public void GalleryEntry_formats_duration_properly()
    {
        var shortVideo = new GalleryEntry(
            1, 1, "clip.mp4", "C:\\clip.mp4", "C:\\", ".mp4",
            DateTimeOffset.UtcNow, 1920, 1080, 1, null, null, null)
        {
            DurationSeconds = 75.4
        };

        Assert.True(shortVideo.IsVideo);
        Assert.Equal("1:15", shortVideo.DurationFormatted);

        var longVideo = new GalleryEntry(
            2, 1, "movie.mov", "C:\\movie.mov", "C:\\", ".mov",
            DateTimeOffset.UtcNow, 1920, 1080, 1, null, null, null)
        {
            DurationSeconds = 3665.0
        };

        Assert.True(longVideo.IsVideo);
        Assert.Equal("1:01:05", longVideo.DurationFormatted);

        var photo = new GalleryEntry(
            3, 1, "photo.jpg", "C:\\photo.jpg", "C:\\", ".jpg",
            DateTimeOffset.UtcNow, 4000, 3000, 1, null, null, null);

        Assert.False(photo.IsVideo);
        Assert.Null(photo.DurationFormatted);
    }
}
