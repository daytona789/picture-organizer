using System.IO;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Maintenance;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Maintenance;

public sealed class FileOperationJournalServiceTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 11, 13, 9, 30, 0, TimeSpan.Zero);

    private readonly string _tempRoot = CreateTempDirectory();
    private readonly TestPaths _paths;
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteFileOperationRepository _repository;
    private readonly FileOperationJournalService _service;

    public FileOperationJournalServiceTests()
    {
        _paths = new TestPaths(_tempRoot);
        _database = new SqliteCatalogDatabase(_paths.CatalogDatabasePath);
        _database.Initialize();
        _repository = new SqliteFileOperationRepository(_database);
        _service = new FileOperationJournalService(_database, _paths);
    }

    [Fact]
    public async Task CountAsync_reflects_inserted_rows()
    {
        Assert.Equal(0, await _service.CountAsync());

        await _repository.AddAsync(Operation(1, FileOperationOutcome.Copied, @"C:\photos\one.jpg", @"D:\out\one.jpg"));
        await _repository.AddAsync(Operation(2, FileOperationOutcome.ConflictCopied, @"C:\photos\two.jpg", @"D:\out\two_1.jpg"));

        Assert.Equal(2, await _service.CountAsync());
    }

    [Fact]
    public async Task ExportCsvAsync_writes_every_row_oldest_first_with_escaped_fields()
    {
        await _repository.AddAsync(Operation(1, FileOperationOutcome.Copied, @"C:\photos\a,1.jpg", @"D:\out\a,1.jpg"));
        await _repository.AddAsync(Operation(2, FileOperationOutcome.ConflictCopied, @"C:\photos\quote""d.jpg", @"D:\out\quote""d_1.jpg"));
        await _repository.AddAsync(Operation(3, FileOperationOutcome.Failed, @"C:\photos\fail.jpg", null, "boom, \"detail\""));

        var result = await _service.ExportCsvAsync();

        Assert.True(result.Succeeded, result.Error);
        Assert.NotNull(result.FilePath);
        Assert.Equal(3, result.ItemCount);
        Assert.Equal(_paths.ExportsDirectory, Path.GetDirectoryName(result.FilePath));

        var lines = await File.ReadAllLinesAsync(result.FilePath);
        Assert.Equal(4, lines.Length);
        Assert.Equal(
            "id,occurred_at_utc,outcome,source_path,destination_path,file_size_bytes,media_item_id,error",
            lines[0]);

        // Rows keep insertion order, and commas/quotes/newlines never break the columns.
        Assert.StartsWith("1,", lines[1]);
        Assert.Contains("\"C:\\photos\\a,1.jpg\"", lines[1]);
        Assert.StartsWith("2,", lines[2]);
        Assert.Contains("\"C:\\photos\\quote\"\"d.jpg\"", lines[2]);
        Assert.StartsWith("3,", lines[3]);
        Assert.Contains("\"boom, \"\"detail\"\"\"", lines[3]);
        Assert.Contains(",,30,,", lines[3]); // no destination and no media link, size 30
    }

    [Fact]
    public async Task ExportCsvAsync_never_truncates_an_existing_destination()
    {
        var customPath = Path.Combine(_tempRoot, "existing-journal.csv");
        const string sentinel = "do-not-touch";
        await File.WriteAllTextAsync(customPath, sentinel);

        var result = await _service.ExportCsvAsync(customPath);

        Assert.False(result.Succeeded);
        Assert.Contains("already exists", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sentinel, await File.ReadAllTextAsync(customPath));
    }

    [Fact]
    public async Task ExportCsvAsync_creates_a_new_custom_destination_and_its_parent()
    {
        var customPath = Path.Combine(_tempRoot, "archive", "2026", "journal.csv");

        var result = await _service.ExportCsvAsync(customPath);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Path.GetFullPath(customPath), result.FilePath);
        Assert.True(File.Exists(customPath));
    }

    [Fact]
    public async Task ClearAsync_removes_every_row_and_reports_the_count()
    {
        await _repository.AddAsync(Operation(1, FileOperationOutcome.Copied, @"C:\photos\one.jpg", @"D:\out\one.jpg"));
        await _repository.AddAsync(Operation(2, FileOperationOutcome.Failed, @"C:\photos\two.jpg", null, "locked"));
        await _repository.AddAsync(Operation(3, FileOperationOutcome.Copied, @"C:\photos\three.jpg", @"D:\out\three.jpg"));

        var removed = await _service.ClearAsync();

        Assert.Equal(3, removed);
        Assert.Equal(0, await _service.CountAsync());
        Assert.Empty(await _repository.GetRecentAsync());
        Assert.Equal(0, await _service.ClearAsync());
    }

    [Fact]
    public async Task VerifyAsync_classifies_existing_changed_missing_unreadable_and_not_copied_rows()
    {
        var outDir = Path.Combine(_tempRoot, "verified");
        Directory.CreateDirectory(outDir);

        var matchingPath = Path.Combine(outDir, "match.jpg");
        await File.WriteAllBytesAsync(matchingPath, new byte[10]); // Operation(1) records 10 * 1 = 10 bytes

        var differingPath = Path.Combine(outDir, "differ.jpg");
        await File.WriteAllBytesAsync(differingPath, new byte[25]); // Operation(2) records 10 * 2 = 20 bytes

        var missingPath = Path.Combine(outDir, "missing.jpg");

        await _repository.AddAsync(Operation(1, FileOperationOutcome.Copied, @"C:\photos\1.jpg", matchingPath));
        await _repository.AddAsync(Operation(2, FileOperationOutcome.Copied, @"C:\photos\2.jpg", differingPath));
        await _repository.AddAsync(Operation(3, FileOperationOutcome.Copied, @"C:\photos\3.jpg", missingPath));
        await _repository.AddAsync(Operation(4, FileOperationOutcome.Failed, @"C:\photos\4.jpg", null, "disk full"));
        await _repository.AddAsync(Operation(5, FileOperationOutcome.Copied, @"C:\photos\5.jpg", "bad\0path"));

        // The caller decides the order; the Organize page passes its newest-first page.
        var result = await _service.VerifyAsync([5, 4, 3, 2, 1]);

        Assert.Equal(5, result.Checked);
        Assert.Equal(1, result.SizeMatches);
        Assert.Equal(1, result.SizeDiffers);
        Assert.Equal(1, result.Missing);
        Assert.Equal(1, result.NotCopied);
        Assert.Equal(1, result.Unreadable);

        // Newest-first ordering (id 5 down to 1).
        Assert.Equal(5, result.Rows[0].OperationId);
        Assert.Equal(JournalVerificationStatus.Unreadable, result.Rows[0].Status);
        Assert.Null(result.Rows[0].CurrentSizeBytes);

        Assert.Equal(4, result.Rows[1].OperationId);
        Assert.Equal(JournalVerificationStatus.NotCopied, result.Rows[1].Status);

        Assert.Equal(3, result.Rows[2].OperationId);
        Assert.Equal(JournalVerificationStatus.Missing, result.Rows[2].Status);

        Assert.Equal(2, result.Rows[3].OperationId);
        Assert.Equal(JournalVerificationStatus.SizeDiffers, result.Rows[3].Status);
        Assert.Equal(25, result.Rows[3].CurrentSizeBytes);

        Assert.Equal(1, result.Rows[4].OperationId);
        Assert.Equal(JournalVerificationStatus.SizeMatches, result.Rows[4].Status);
        Assert.Equal(10, result.Rows[4].CurrentSizeBytes);
    }

    [Fact]
    public async Task VerifyAsync_checks_only_the_requested_rows_and_ignores_unknown_ids()
    {
        Assert.Equal(JournalVerificationResult.Empty, await _service.VerifyAsync([]));

        await _repository.AddAsync(Operation(1, FileOperationOutcome.Copied, @"C:\photos\1.jpg", @"D:\out\1.jpg"));
        await _repository.AddAsync(Operation(2, FileOperationOutcome.Copied, @"C:\photos\2.jpg", @"D:\out\2.jpg"));
        await _repository.AddAsync(Operation(3, FileOperationOutcome.Copied, @"C:\photos\3.jpg", @"D:\out\3.jpg"));

        var result = await _service.VerifyAsync([2, 99, 2]);

        // Id 3 was never asked about, id 99 does not exist, and the duplicate id 2 counts once.
        var row = Assert.Single(result.Rows);
        Assert.Equal(2, row.OperationId);
        Assert.Equal(1, result.Checked);
    }

    [Fact]
    public async Task VerifyAsync_reports_a_file_still_at_the_recorded_size()
    {
        var destination = Path.Combine(_tempRoot, "out", "present.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, new byte[10]); // id 1 records 10 bytes
        await _repository.AddAsync(Operation(1, FileOperationOutcome.Copied, @"C:\photos\a.jpg", destination));

        var result = await _service.VerifyAsync([1]);

        var row = Assert.Single(result.Rows);
        Assert.Equal(JournalVerificationStatus.SizeMatches, row.Status);
        Assert.Equal(10, row.CurrentSizeBytes);
        Assert.Equal(1, result.Checked);
        Assert.Equal(1, result.SizeMatches);
        Assert.Equal(1, await _service.CountAsync()); // Verification never touches the journal.
    }

    [Fact]
    public async Task VerifyAsync_on_an_empty_journal_reports_nothing()
    {
        var result = await _service.VerifyAsync([1, 2]);

        Assert.Equal(0, result.Checked);
        Assert.Empty(result.Rows);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best effort
        }
    }

    private static FileOperation Operation(
        long id,
        FileOperationOutcome outcome,
        string sourcePath,
        string? destinationPath,
        string? error = null) => new(
            id,
            BaseTime.AddMinutes(id),
            outcome,
            sourcePath,
            destinationPath,
            FileSizeBytes: 10 * id,
            MediaItemId: null,
            Error: error);

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-journal-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class TestPaths : IApplicationPaths
    {
        public TestPaths(string root)
        {
            RootDirectory = root;
            DataDirectory = Path.Combine(root, "data");
            CacheDirectory = Path.Combine(root, "cache");
            ThumbnailCacheDirectory = Path.Combine(CacheDirectory, "thumbnails");
            LogsDirectory = Path.Combine(root, "logs");
            ModelsDirectory = Path.Combine(root, "models");
            BackupsDirectory = Path.Combine(root, "backups");
            ExportsDirectory = Path.Combine(root, "exports");
            CatalogDatabasePath = Path.Combine(DataDirectory, "catalog.db");

            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(BackupsDirectory);
            Directory.CreateDirectory(ExportsDirectory);
        }

        public string RootDirectory { get; }
        public string DataDirectory { get; }
        public string CacheDirectory { get; }
        public string ThumbnailCacheDirectory { get; }
        public string LogsDirectory { get; }
        public string ModelsDirectory { get; }
        public string BackupsDirectory { get; }
        public string ExportsDirectory { get; }
        public string CatalogDatabasePath { get; }
    }
}
