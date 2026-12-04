using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.FileSystem;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.FileSystem;

public sealed class SqliteFileOrganizerServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteMediaMetadataRepository _metadataRepo;
    private readonly SqliteAlbumRepository _albums;
    private readonly SqliteFileOperationRepository _fileOperations;
    private readonly SqliteFileOrganizerService _organizer;

    public SqliteFileOrganizerServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "po-organizer-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);

        var dbPath = Path.Combine(_tempRoot, "catalog.db");
        _database = new SqliteCatalogDatabase(dbPath);
        _database.Initialize();

        _libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _metadataRepo = new SqliteMediaMetadataRepository(_database);
        _albums = new SqliteAlbumRepository(_database);
        _fileOperations = new SqliteFileOperationRepository(_database);

        _organizer = new SqliteFileOrganizerService(
            _database,
            _albums,
            NullLogger<SqliteFileOrganizerService>.Instance,
            _fileOperations);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup on Windows.
        }
    }

    [Fact]
    public async Task CreatePlan_formats_YearSlashYearMonth_and_prefixes_correctly()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source")).FullName;
        var destDir = Path.Combine(_tempRoot, "dest");

        var lib = await _libraries.CreateAsync(new Library(0, "SourceLib", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));

        var testFile = Path.Combine(sourceDir, "vacation.jpg");
        await File.WriteAllBytesAsync(testFile, [1, 2, 3, 4]);

        var item = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: lib.Id,
            NormalizedPath: CatalogPaths.Normalize(testFile),
            DisplayPath: testFile,
            DirectoryPath: sourceDir,
            FileName: "vacation.jpg",
            Extension: ".jpg",
            FileSizeBytes: 4,
            LastWriteTimeUtc: new DateTimeOffset(2023, 5, 12, 10, 0, 0, TimeSpan.Zero),
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));

        await _metadataRepo.UpsertAsync(new MediaMetadata(
            MediaItemId: item.Id,
            SourceFileSizeBytes: 4,
            SourceLastWriteTimeUtc: item.LastWriteTimeUtc,
            CameraMake: "Canon",
            CameraModel: "EOS R5",
            DateTakenUtc: new DateTimeOffset(2024, 7, 20, 14, 30, 0, TimeSpan.Zero),
            WidthPx: 1920,
            HeightPx: 1080,
            Orientation: 1,
            GpsLatitude: null,
            GpsLongitude: null));

        var request = new OrganizeRequest(
            DestinationRoot: destDir,
            Structure: OrganizeFolderStructure.YearSlashYearMonth,
            Naming: OrganizeFileNameFormat.DatePrefixed,
            LibraryId: lib.Id);

        var plan = await _organizer.CreatePlanAsync(request);

        Assert.Equal(1, plan.TotalFiles);
        Assert.Equal(4, plan.TotalBytes);
        Assert.Equal(0, plan.IdenticalFiles);
        Assert.Equal(0, plan.Conflicts);

        var itemPlan = Assert.Single(plan.SampleItems);
        Assert.Equal(testFile, itemPlan.SourcePath);
        Assert.False(itemPlan.DestinationExists);
        Assert.False(itemPlan.IsIdentical);
        Assert.Contains(Path.Combine("2024", "2024-07", "2024-07-20_vacation.jpg"), itemPlan.DestinationPath);
    }

    [Fact]
    public async Task CreatePlan_handles_duplicate_content_and_name_conflicts()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source2")).FullName;
        var destDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "dest2")).FullName;

        var lib = await _libraries.CreateAsync(new Library(0, "SourceLib2", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));

        var testFile = Path.Combine(sourceDir, "img.jpg");
        await File.WriteAllBytesAsync(testFile, [10, 20, 30]);

        var item = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: lib.Id,
            NormalizedPath: CatalogPaths.Normalize(testFile),
            DisplayPath: testFile,
            DirectoryPath: sourceDir,
            FileName: "img.jpg",
            Extension: ".jpg",
            FileSizeBytes: 3,
            LastWriteTimeUtc: new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.Zero),
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));

        // Scenario A: Identical file already exists at target
        var targetSubfolder = Directory.CreateDirectory(Path.Combine(destDir, "2024", "2024-01")).FullName;
        var existingTargetFile = Path.Combine(targetSubfolder, "img.jpg");
        await File.WriteAllBytesAsync(existingTargetFile, [10, 20, 30]); // same size

        var planA = await _organizer.CreatePlanAsync(new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.YearSlashYearMonth,
            OrganizeFileNameFormat.Original,
            LibraryId: lib.Id));

        Assert.Equal(1, planA.TotalFiles);
        Assert.Equal(1, planA.IdenticalFiles);
        Assert.True(planA.SampleItems[0].IsIdentical);

        // Scenario B: Different file exists at target with different size -> name conflict resolved with _1
        await File.WriteAllBytesAsync(existingTargetFile, [10, 20, 30, 40, 50]); // different size

        var planB = await _organizer.CreatePlanAsync(new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.YearSlashYearMonth,
            OrganizeFileNameFormat.Original,
            LibraryId: lib.Id));

        Assert.Equal(1, planB.TotalFiles);
        Assert.Equal(0, planB.IdenticalFiles);
        Assert.Equal(1, planB.Conflicts);
        Assert.EndsWith("img_1.jpg", planB.SampleItems[0].DestinationPath);
    }

    [Fact]
    public async Task CreatePlan_treats_same_size_different_content_as_conflict()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source-same-size")).FullName;
        var destDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "dest-same-size")).FullName;

        var lib = await _libraries.CreateAsync(new Library(0, "SameSizeLib", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));
        var testFile = await SeedPresentFileAsync(sourceDir, lib.Id, "twin.jpg", [1, 2, 3, 4]);

        // Same byte count as the source, but a different photograph.
        var targetFolder = Directory.CreateDirectory(Path.Combine(destDir, "2024", "2024-03")).FullName;
        var existingTarget = Path.Combine(targetFolder, "twin.jpg");
        var existingBytes = new byte[] { 4, 3, 2, 1 };
        await File.WriteAllBytesAsync(existingTarget, existingBytes);

        var plan = await _organizer.CreatePlanAsync(new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.YearSlashYearMonth,
            OrganizeFileNameFormat.Original,
            LibraryId: lib.Id));

        Assert.Equal(1, plan.TotalFiles);
        Assert.Equal(0, plan.IdenticalFiles);
        Assert.Equal(1, plan.Conflicts);
        Assert.False(plan.SampleItems[0].IsIdentical);
        Assert.EndsWith("twin_1.jpg", plan.SampleItems[0].DestinationPath);

        // Planning never touches either file.
        Assert.Equal(existingBytes, await File.ReadAllBytesAsync(existingTarget));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(testFile));
    }

    [Fact]
    public async Task ExecuteAsync_keeps_existing_file_and_copies_same_size_different_content_under_suffixed_name()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source-same-size-exec")).FullName;
        var destDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "dest-same-size-exec")).FullName;

        var lib = await _libraries.CreateAsync(new Library(0, "SameSizeExecLib", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));
        var testFile = await SeedPresentFileAsync(sourceDir, lib.Id, "twin.jpg", [1, 2, 3, 4]);

        var targetFolder = Directory.CreateDirectory(Path.Combine(destDir, "2024", "2024-03")).FullName;
        var existingTarget = Path.Combine(targetFolder, "twin.jpg");
        var existingBytes = new byte[] { 4, 3, 2, 1 };
        await File.WriteAllBytesAsync(existingTarget, existingBytes);

        var result = await _organizer.ExecuteAsync(new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.YearSlashYearMonth,
            OrganizeFileNameFormat.Original,
            LibraryId: lib.Id));

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.FilesCopied);
        Assert.Equal(0, result.FilesSkipped);
        Assert.Equal(1, result.ConflictsResolved);

        // The pre-existing same-size file is preserved byte-for-byte; the new photo lands beside it.
        Assert.Equal(existingBytes, await File.ReadAllBytesAsync(existingTarget));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(Path.Combine(targetFolder, "twin_1.jpg")));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(testFile));
    }

    [Fact]
    public async Task ExecuteAsync_journals_copies_and_does_not_journal_identical_skips()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source-journal")).FullName;
        var destDir = Path.Combine(_tempRoot, "dest-journal");

        var lib = await _libraries.CreateAsync(new Library(0, "JournalLib", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));
        var sourcePath = await SeedPresentFileAsync(sourceDir, lib.Id, "journal.jpg", [9, 8, 7]);

        var request = new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.Flat,
            OrganizeFileNameFormat.Original,
            LibraryId: lib.Id);

        var first = await _organizer.ExecuteAsync(request);

        Assert.True(first.Succeeded);
        Assert.Equal(1, first.FilesCopied);

        var row = Assert.Single(await _fileOperations.GetRecentAsync());
        Assert.Equal(FileOperationOutcome.Copied, row.Outcome);
        Assert.Equal(sourcePath, row.SourcePath);
        Assert.Equal(Path.Combine(destDir, "journal.jpg"), row.DestinationPath);
        Assert.Equal(3, row.FileSizeBytes);
        Assert.NotNull(row.MediaItemId);
        Assert.Null(row.Error);

        // The second run finds a byte-identical copy and skips it; skips are not journaled,
        // so the append-only table does not grow on every re-run (ADR 0049).
        var second = await _organizer.ExecuteAsync(request);

        Assert.True(second.Succeeded);
        Assert.Equal(0, second.FilesCopied);
        Assert.Equal(1, second.FilesSkipped);
        Assert.Single(await _fileOperations.GetRecentAsync());
    }

    [Fact]
    public async Task ExecuteAsync_journals_a_renamed_conflict_with_the_final_destination()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source-journal-conflict")).FullName;
        var destDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "dest-journal-conflict")).FullName;

        var lib = await _libraries.CreateAsync(new Library(0, "JournalConflictLib", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));
        await SeedPresentFileAsync(sourceDir, lib.Id, "twin.jpg", [1, 2, 3, 4]);

        var targetFolder = Directory.CreateDirectory(Path.Combine(destDir, "2024", "2024-03")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(targetFolder, "twin.jpg"), [4, 3, 2, 1]);

        var result = await _organizer.ExecuteAsync(new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.YearSlashYearMonth,
            OrganizeFileNameFormat.Original,
            LibraryId: lib.Id));

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.ConflictsResolved);

        var row = Assert.Single(await _fileOperations.GetRecentAsync());
        Assert.Equal(FileOperationOutcome.ConflictCopied, row.Outcome);
        Assert.Equal(Path.Combine(targetFolder, "twin_1.jpg"), row.DestinationPath);
    }

    [Fact]
    public async Task ExecuteAsync_journals_a_failed_copy_without_touching_the_original()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source-journal-failure")).FullName;
        var destDir = Path.Combine(_tempRoot, "dest-journal-failure");

        var lib = await _libraries.CreateAsync(new Library(0, "JournalFailureLib", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));
        var sourcePath = await SeedPresentFileAsync(sourceDir, lib.Id, "blocked.jpg", [5, 5, 5]);

        var request = new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.Flat,
            OrganizeFileNameFormat.Original,
            LibraryId: lib.Id);

        using (new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await _organizer.ExecuteAsync(request);

            Assert.False(result.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
        }

        var row = Assert.Single(await _fileOperations.GetRecentAsync());
        Assert.Equal(FileOperationOutcome.Failed, row.Outcome);
        Assert.Equal(sourcePath, row.SourcePath);
        Assert.False(string.IsNullOrWhiteSpace(row.Error));
        Assert.Equal([5, 5, 5], await File.ReadAllBytesAsync(sourcePath));
    }

    [Fact]
    public async Task ExecuteAsync_succeeds_when_the_journal_is_unavailable()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source-journal-down")).FullName;
        var destDir = Path.Combine(_tempRoot, "dest-journal-down");

        var lib = await _libraries.CreateAsync(new Library(0, "JournalDownLib", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));
        await SeedPresentFileAsync(sourceDir, lib.Id, "nojournal.jpg", [7, 7]);

        var organizer = new SqliteFileOrganizerService(
            _database,
            _albums,
            NullLogger<SqliteFileOrganizerService>.Instance,
            new ThrowingFileOperationRepository());

        var result = await organizer.ExecuteAsync(new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.Flat,
            OrganizeFileNameFormat.Original,
            LibraryId: lib.Id));

        // An auditing outage must never turn a completed copy into a failure.
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.FilesCopied);
        Assert.True(File.Exists(Path.Combine(destDir, "nojournal.jpg")));
    }

    private sealed class ThrowingFileOperationRepository : IFileOperationRepository
    {
        public Task<FileOperation> AddAsync(FileOperation operation, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("journal unavailable");

        public Task<IReadOnlyList<FileOperation>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FileOperation>>([]);

        public Task<FileOperationPage> GetPageAsync(
            int offset,
            int limit,
            FileOperationOutcome? outcome = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(FileOperationPage.Empty);
    }

    private async Task<string> SeedPresentFileAsync(string sourceDir, long libraryId, string fileName, byte[] bytes)
    {
        var path = Path.Combine(sourceDir, fileName);
        await File.WriteAllBytesAsync(path, bytes);

        await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: libraryId,
            NormalizedPath: CatalogPaths.Normalize(path),
            DisplayPath: path,
            DirectoryPath: sourceDir,
            FileName: fileName,
            Extension: Path.GetExtension(fileName),
            FileSizeBytes: bytes.Length,
            LastWriteTimeUtc: new DateTimeOffset(2024, 3, 9, 8, 0, 0, TimeSpan.Zero),
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));

        return path;
    }

    [Fact]
    public async Task ExecuteAsync_safely_copies_and_preserves_timestamps_without_modifying_original()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source3")).FullName;
        var destDir = Path.Combine(_tempRoot, "dest3");

        var lib = await _libraries.CreateAsync(new Library(0, "SourceLib3", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));

        var testFile = Path.Combine(sourceDir, "original.jpg");
        var originalBytes = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        await File.WriteAllBytesAsync(testFile, originalBytes);

        var originalWriteTime = new DateTime(2022, 8, 15, 14, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(testFile, originalWriteTime);

        var item = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: lib.Id,
            NormalizedPath: CatalogPaths.Normalize(testFile),
            DisplayPath: testFile,
            DirectoryPath: sourceDir,
            FileName: "original.jpg",
            Extension: ".jpg",
            FileSizeBytes: originalBytes.Length,
            LastWriteTimeUtc: originalWriteTime,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));

        var progressItems = new CollectingProgress<OrganizeProgress>();

        var request = new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.YearSlashMonth,
            OrganizeFileNameFormat.DateTimePrefixed,
            LibraryId: lib.Id);

        var result = await _organizer.ExecuteAsync(request, progressItems, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.FilesCopied);
        Assert.Equal(originalBytes.Length, result.BytesCopied);
        Assert.Equal(0, result.FilesSkipped);

        // Verify original file is untouched and exists
        Assert.True(File.Exists(testFile));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(testFile));

        // Verify copied file in destination
        var targetFile = Path.Combine(destDir, "2022", "08", "20220815_140000_original.jpg");
        Assert.True(File.Exists(targetFile));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(targetFile));
        Assert.Equal(originalWriteTime, File.GetLastWriteTimeUtc(targetFile));
    }

    [Fact]
    public async Task ExecuteAsync_respects_cancellation()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source4")).FullName;
        var destDir = Path.Combine(_tempRoot, "dest4");

        var lib = await _libraries.CreateAsync(new Library(0, "SourceLib4", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));

        var testFile = Path.Combine(sourceDir, "cancel.jpg");
        await File.WriteAllBytesAsync(testFile, [1, 2, 3]);

        await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: lib.Id,
            NormalizedPath: CatalogPaths.Normalize(testFile),
            DisplayPath: testFile,
            DirectoryPath: sourceDir,
            FileName: "cancel.jpg",
            Extension: ".jpg",
            FileSizeBytes: 3,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Cancel immediately

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _organizer.ExecuteAsync(new OrganizeRequest(destDir, OrganizeFolderStructure.Flat, OrganizeFileNameFormat.Original, LibraryId: lib.Id), cancellationToken: cts.Token));
    }

    [Fact]
    public async Task CreatePlan_filters_by_album_and_smart_album()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source5")).FullName;
        var destDir = Path.Combine(_tempRoot, "dest5");

        var lib = await _libraries.CreateAsync(new Library(0, "SourceLib5", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));

        var file1 = Path.Combine(sourceDir, "favorite.jpg");
        var file2 = Path.Combine(sourceDir, "other.jpg");
        await File.WriteAllBytesAsync(file1, [1, 1]);
        await File.WriteAllBytesAsync(file2, [2, 2]);

        var item1 = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: lib.Id,
            NormalizedPath: CatalogPaths.Normalize(file1),
            DisplayPath: file1,
            DirectoryPath: sourceDir,
            FileName: "favorite.jpg",
            Extension: ".jpg",
            FileSizeBytes: 2,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present,
            IsFavorite: true));
        await _mediaItems.SetFavoriteAsync(item1.Id, true);

        var item2 = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: lib.Id,
            NormalizedPath: CatalogPaths.Normalize(file2),
            DisplayPath: file2,
            DirectoryPath: sourceDir,
            FileName: "other.jpg",
            Extension: ".jpg",
            FileSizeBytes: 2,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present,
            IsFavorite: false));

        // Create standard album with only item1
        var stdAlbum = await _albums.CreateAsync("Manual Album");
        await _albums.AddItemAsync(stdAlbum.Id, item1.Id);

        var planStd = await _organizer.CreatePlanAsync(new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.YearOnly,
            OrganizeFileNameFormat.Original,
            AlbumId: stdAlbum.Id));

        Assert.Equal(1, planStd.TotalFiles);
        Assert.Equal(file1, planStd.SampleItems[0].SourcePath);

        // Create smart album filtering favorites only
        var smartAlbum = await _albums.CreateSmartAlbumAsync(
            "Favorites Smart Album",
            new SmartAlbumCriteria { FavoritesOnly = true });

        var planSmart = await _organizer.CreatePlanAsync(new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.YearOnly,
            OrganizeFileNameFormat.Original,
            AlbumId: smartAlbum.Id));

        Assert.Equal(1, planSmart.TotalFiles);
        Assert.Equal(file1, planSmart.SampleItems[0].SourcePath);
    }

    [Fact]
    public async Task CreatePlan_with_AlbumOrSourceName_structures_into_album_named_folder()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "source6")).FullName;
        var destDir = Path.Combine(_tempRoot, "dest6");

        var lib = await _libraries.CreateAsync(new Library(0, "SourceLib6", sourceDir, CatalogPaths.Normalize(sourceDir), DateTimeOffset.UtcNow));

        var testFile = Path.Combine(sourceDir, "paris_photo.jpg");
        await File.WriteAllBytesAsync(testFile, [1, 2, 3]);

        var item = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: lib.Id,
            NormalizedPath: CatalogPaths.Normalize(testFile),
            DisplayPath: testFile,
            DirectoryPath: sourceDir,
            FileName: "paris_photo.jpg",
            Extension: ".jpg",
            FileSizeBytes: 3,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));

        var album = await _albums.CreateAsync("Trip to Paris");
        await _albums.AddItemAsync(album.Id, item.Id);

        var request = new OrganizeRequest(
            destDir,
            OrganizeFolderStructure.AlbumOrSourceName,
            OrganizeFileNameFormat.Original,
            AlbumId: album.Id,
            CustomFolderName: "Trip to Paris");

        var plan = await _organizer.CreatePlanAsync(request);

        Assert.Equal(1, plan.TotalFiles);
        var planItem = Assert.Single(plan.SampleItems);
        Assert.Equal(Path.Combine(destDir, "Trip to Paris", "paris_photo.jpg"), planItem.DestinationPath);
    }
}
