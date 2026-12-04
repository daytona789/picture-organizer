using PictureOrganizer.Infrastructure.FileSystem;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests;

public sealed class DirectoryInitializerTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();

    [Fact]
    public void EnsureDirectories_creates_all_well_known_directories()
    {
        var paths = new ApplicationPaths(_tempRoot, isDevelopmentBuild: true);

        DirectoryInitializer.EnsureDirectories(paths);

        Assert.True(Directory.Exists(paths.RootDirectory));
        Assert.True(Directory.Exists(paths.DataDirectory));
        Assert.True(Directory.Exists(paths.CacheDirectory));
        Assert.True(Directory.Exists(paths.ThumbnailCacheDirectory));
        Assert.True(Directory.Exists(paths.LogsDirectory));
        Assert.True(Directory.Exists(paths.ModelsDirectory));
        Assert.True(Directory.Exists(paths.BackupsDirectory));
        Assert.True(Directory.Exists(paths.ExportsDirectory));
    }

    [Fact]
    public void EnsureDirectories_is_idempotent()
    {
        var paths = new ApplicationPaths(_tempRoot, isDevelopmentBuild: true);

        DirectoryInitializer.EnsureDirectories(paths);
        DirectoryInitializer.EnsureDirectories(paths);

        Assert.True(Directory.Exists(paths.ExportsDirectory));
    }

    [Fact]
    public void EnsureDirectories_returns_the_list_of_ensured_directories()
    {
        var paths = new ApplicationPaths(_tempRoot, isDevelopmentBuild: false);

        var ensured = DirectoryInitializer.EnsureDirectories(paths);

        Assert.Equal(8, ensured.Count);
        Assert.Contains(paths.DataDirectory, ensured);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup; a locked temp directory must not fail the test run.
        }
    }
}
