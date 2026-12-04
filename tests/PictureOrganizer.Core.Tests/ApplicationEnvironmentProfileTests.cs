using PictureOrganizer.Core.Environment;
using Xunit;

namespace PictureOrganizer.Core.Tests;

public sealed class ApplicationEnvironmentProfileTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Root_directory_is_below_local_app_data(bool isDevelopmentBuild)
    {
        var root = ApplicationEnvironmentProfile.GetRootDirectory(@"C:\fake-localappdata", isDevelopmentBuild);

        Assert.StartsWith(@"C:\fake-localappdata", root);
        Assert.Contains(ApplicationEnvironmentProfile.ProductFolderName, root);
    }

    [Fact]
    public void Development_builds_use_a_separate_development_folder()
    {
        var dev = ApplicationEnvironmentProfile.GetRootDirectory(@"C:\lad", isDevelopmentBuild: true);
        var prod = ApplicationEnvironmentProfile.GetRootDirectory(@"C:\lad", isDevelopmentBuild: false);

        Assert.Equal(
            Path.Combine(@"C:\lad", ApplicationEnvironmentProfile.ProductFolderName, ApplicationEnvironmentProfile.DevelopmentFolderName),
            dev);
        Assert.Equal(Path.Combine(@"C:\lad", ApplicationEnvironmentProfile.ProductFolderName), prod);
        Assert.NotEqual(dev, prod);
    }

    [Fact]
    public void Subdirectory_composition_is_stable()
    {
        var data = ApplicationEnvironmentProfile.GetDataDirectory(@"C:\root");
        var cache = ApplicationEnvironmentProfile.GetCacheDirectory(@"C:\root");
        var thumbnails = ApplicationEnvironmentProfile.GetThumbnailCacheDirectory(cache);

        Assert.Equal(Path.Combine(@"C:\root", "data"), data);
        Assert.Equal(Path.Combine(@"C:\root", "cache"), cache);
        Assert.Equal(Path.Combine(cache, "thumbnails"), thumbnails);
    }

    [Fact]
    public void Empty_local_app_data_is_rejected()
    {
        Assert.Throws<ArgumentException>(
            () => ApplicationEnvironmentProfile.GetRootDirectory(" ", isDevelopmentBuild: true));
    }
}
