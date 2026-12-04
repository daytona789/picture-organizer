using Microsoft.Extensions.Logging;
using PictureOrganizer.Infrastructure.Logging;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests;

public sealed class FileLoggerProviderTests : IDisposable
{
    private readonly string _logsDirectory;

    public FileLoggerProviderTests()
    {
        _logsDirectory = Path.Combine(
            Path.GetTempPath(),
            "po-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_logsDirectory);
    }

    [Fact]
    public void Writes_a_line_containing_level_category_message_and_exception()
    {
        using var provider = new FileLoggerProvider(_logsDirectory);
        var logger = provider.CreateLogger("Test.Category");

        logger.LogInformation("Hello {Value}", 42);
        logger.LogError(new InvalidOperationException("boom"), "Failed operation");

        var logFile = Directory.GetFiles(_logsDirectory, "app-*.log").Single();
        var content = File.ReadAllText(logFile);

        Assert.Contains("[Information]", content);
        Assert.Contains("Test.Category", content);
        Assert.Contains("Hello 42", content);
        Assert.Contains("[Error]", content);
        Assert.Contains("boom", content);
    }

    [Fact]
    public void Below_information_is_filtered()
    {
        using var provider = new FileLoggerProvider(_logsDirectory);
        var logger = provider.CreateLogger("Test.Category");

        logger.LogDebug("should not appear");

        Assert.False(Directory.Exists(_logsDirectory) && Directory.GetFiles(_logsDirectory, "app-*.log").Length > 0);
    }

    [Fact]
    public void Writing_after_dispose_is_ignored()
    {
        var provider = new FileLoggerProvider(_logsDirectory);
        var logger = provider.CreateLogger("Test.Category");
        provider.Dispose();

        logger.LogInformation("ignored");

        Assert.Empty(Directory.GetFiles(_logsDirectory, "app-*.log"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_logsDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }
}
