using PictureOrganizer.Infrastructure.FileSystem;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests;

public sealed class ApplicationPathsTests
{
    [Theory]
    [InlineData(true, "Development")]
    [InlineData(false, null)]
    public void RootDirectory_follows_the_build_profile(bool isDevelopmentBuild, string? developmentFolder)
    {
        var paths = new ApplicationPaths(@"C:\fake-localappdata", isDevelopmentBuild);

        var expected = developmentFolder is null
            ? Path.Combine(@"C:\fake-localappdata", "PictureOrganizer")
            : Path.Combine(@"C:\fake-localappdata", "PictureOrganizer", developmentFolder);

        Assert.Equal(expected, paths.RootDirectory);
    }

    [Fact]
    public void Well_known_subdirectories_live_below_the_root()
    {
        var paths = new ApplicationPaths(@"C:\fake-localappdata", isDevelopmentBuild: true);

        Assert.Equal(Path.Combine(paths.RootDirectory, "data"), paths.DataDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "cache"), paths.CacheDirectory);
        Assert.Equal(Path.Combine(paths.CacheDirectory, "thumbnails"), paths.ThumbnailCacheDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "logs"), paths.LogsDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "models"), paths.ModelsDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "backups"), paths.BackupsDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "exports"), paths.ExportsDirectory);
    }

    [Fact]
    public void Development_and_production_roots_never_collide()
    {
        var dev = new ApplicationPaths(@"C:\fake-localappdata", isDevelopmentBuild: true).RootDirectory;
        var prod = new ApplicationPaths(@"C:\fake-localappdata", isDevelopmentBuild: false).RootDirectory;

        Assert.NotEqual(dev, prod);
        Assert.StartsWith(prod + Path.DirectorySeparatorChar, dev);
    }
}
