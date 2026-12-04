using PictureOrganizer.Core.Media;
using Xunit;

namespace PictureOrganizer.Core.Tests.Media;

public sealed class FilenameDateParserTests
{
    [Theory]
    [InlineData("IMG_20220815_143022.jpg", 2022, 8, 15, 14, 30, 22)]
    [InlineData("IMG_20220815_143022_1.jpg", 2022, 8, 15, 14, 30, 22)]
    [InlineData("IMG_20220815_143022(1).jpg", 2022, 8, 15, 14, 30, 22)]
    [InlineData("VID_20210520_091530.mp4", 2021, 5, 20, 9, 15, 30)]
    [InlineData("20200101_000000.png", 2020, 1, 1, 0, 0, 0)]
    [InlineData("PXL_20230501_152345678.jpg", 2023, 5, 1, 15, 23, 45)]
    [InlineData("PXL_20230501_152345678.PORTRAIT.jpg", 2023, 5, 1, 15, 23, 45)]
    [InlineData("PXL_20230501_152345678.NIGHT.jpg", 2023, 5, 1, 15, 23, 45)]
    [InlineData("MVIMG_20221231_235959.jpg", 2022, 12, 31, 23, 59, 59)]
    public void Parses_compact_camera_and_pixel_formats(
        string fileName, int year, int month, int day, int hour, int min, int sec)
    {
        var result = FilenameDateParser.TryParse(fileName);
        Assert.NotNull(result);
        Assert.Equal(new DateTimeOffset(year, month, day, hour, min, sec, TimeSpan.Zero), result.Value);
    }

    [Theory]
    [InlineData("Screenshot_2022-08-15-14-30-22.png", 2022, 8, 15, 14, 30, 22)]
    [InlineData("Screenshot_2022-08-15-14-30-22-123_org.telegram.messenger.png", 2022, 8, 15, 14, 30, 22)]
    [InlineData("Screenshot_20220815-143022.png", 2022, 8, 15, 14, 30, 22)]
    [InlineData("Screenshot_20220815_143022.png", 2022, 8, 15, 14, 30, 22)]
    [InlineData("2022-08-15 14.30.22.jpg", 2022, 8, 15, 14, 30, 22)]
    [InlineData("2022-08-15_14-30-22.jpg", 2022, 8, 15, 14, 30, 22)]
    [InlineData("2022-08-15-14-30-22.jpg", 2022, 8, 15, 14, 30, 22)]
    public void Parses_delimited_and_screenshot_formats(
        string fileName, int year, int month, int day, int hour, int min, int sec)
    {
        var result = FilenameDateParser.TryParse(fileName);
        Assert.NotNull(result);
        Assert.Equal(new DateTimeOffset(year, month, day, hour, min, sec, TimeSpan.Zero), result.Value);
    }

    [Theory]
    [InlineData("WP_20220815_14_30_22_Pro.jpg", 2022, 8, 15, 14, 30, 22)]
    [InlineData("WP_20210310_08_12_05_Selfie.jpg", 2021, 3, 10, 8, 12, 5)]
    public void Parses_underscore_time_formats(
        string fileName, int year, int month, int day, int hour, int min, int sec)
    {
        var result = FilenameDateParser.TryParse(fileName);
        Assert.NotNull(result);
        Assert.Equal(new DateTimeOffset(year, month, day, hour, min, sec, TimeSpan.Zero), result.Value);
    }

    [Theory]
    [InlineData("Screen Shot 2022-08-15 at 14.30.22.png", 2022, 8, 15, 14, 30, 22)]
    [InlineData("Screen Shot 2022-08-15 at 2.30.22 PM.png", 2022, 8, 15, 14, 30, 22)]
    [InlineData("Screen Shot 2022-08-15 at 11.15.00 AM.png", 2022, 8, 15, 11, 15, 0)]
    [InlineData("Screen Shot 2022-08-15 at 12.05.30 PM.png", 2022, 8, 15, 12, 5, 30)]
    [InlineData("Screen Shot 2022-08-15 at 12.05.30 AM.png", 2022, 8, 15, 0, 5, 30)]
    public void Parses_apple_and_snipping_tool_screenshot_formats(
        string fileName, int year, int month, int day, int hour, int min, int sec)
    {
        var result = FilenameDateParser.TryParse(fileName);
        Assert.NotNull(result);
        Assert.Equal(new DateTimeOffset(year, month, day, hour, min, sec, TimeSpan.Zero), result.Value);
    }

    [Theory]
    [InlineData("IMG-20220815-WA0001.jpg", 2022, 8, 15)]
    [InlineData("VID-20210412-WA0023.mp4", 2021, 4, 12)]
    [InlineData("2022-08-15.jpg", 2022, 8, 15)]
    [InlineData("Photo_2022-08-15.jpg", 2022, 8, 15)]
    [InlineData("20220815.jpg", 2022, 8, 15)]
    [InlineData("Trip_20220815.jpg", 2022, 8, 15)]
    public void Parses_whatsapp_and_date_only_formats(
        string fileName, int year, int month, int day)
    {
        var result = FilenameDateParser.TryParse(fileName);
        Assert.NotNull(result);
        Assert.Equal(new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero), result.Value);
    }

    [Theory]
    [InlineData(@"C:\Users\John\Pictures\2024\IMG_20220815_143022.jpg", 2022, 8, 15, 14, 30, 22)]
    [InlineData(@"/home/user/downloads/takeout/Screenshot_2022-08-15-14-30-22.png", 2022, 8, 15, 14, 30, 22)]
    public void Strips_directory_paths_cleanly(
        string fullPath, int year, int month, int day, int hour, int min, int sec)
    {
        var result = FilenameDateParser.TryParse(fullPath);
        Assert.NotNull(result);
        Assert.Equal(new DateTimeOffset(year, month, day, hour, min, sec, TimeSpan.Zero), result.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("DSC_1234.jpg")]
    [InlineData("IMG_0001.JPG")]
    [InlineData("banner_1920x1080.png")]
    [InlineData("icon-32x32.png")]
    [InlineData("image.jpg")]
    [InlineData("IMG_20220230_120000.jpg")] // February 30 is invalid
    [InlineData("IMG_20221301_120000.jpg")] // Month 13 is invalid
    [InlineData("IMG_18500101_120000.jpg")] // Year 1850 is before MinYear 1970
    [InlineData("IMG_20990101_120000.jpg")] // Far future year
    public void Rejects_non_dates_and_invalid_dates(string? fileName)
    {
        var result = FilenameDateParser.TryParse(fileName);
        Assert.Null(result);
    }
}
