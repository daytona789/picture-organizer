using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteScanGenerationRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteScanGenerationRepository _repository;
    private readonly Library _library;

    public SqliteScanGenerationRepositoryTests()
    {
        var database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        database.Initialize();
        _libraries = new SqliteLibraryRepository(database);
        _repository = new SqliteScanGenerationRepository(database);
        _library = _libraries.CreateAsync(MakeLibrary()).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Add_assigns_an_id_and_the_row_roundtrips()
    {
        var generation = await _repository.AddAsync(new ScanGeneration(
            Id: 0,
            LibraryId: _library.Id,
            StartedAtUtc: Start(),
            FinishedAtUtc: DateTimeOffset.UtcNow,
            Outcome: ScanOutcome.Completed,
            FilesSeen: 10,
            FilesAdded: 4,
            FilesUpdated: 2,
            FilesUnchanged: 3,
            FilesMarkedMissing: 1,
            WarningCount: 5));

        var latest = await _repository.GetLatestForLibraryAsync(_library.Id);
        Assert.NotNull(latest);
        Assert.Equal(generation.Id, latest.Id);
        Assert.Equal(ScanOutcome.Completed, latest.Outcome);
        Assert.Equal(10, latest.FilesSeen);
        Assert.Equal(4, latest.FilesAdded);
        Assert.Equal(2, latest.FilesUpdated);
        Assert.Equal(3, latest.FilesUnchanged);
        Assert.Equal(1, latest.FilesMarkedMissing);
        Assert.Equal(5, latest.WarningCount);
        Assert.NotNull(latest.FinishedAtUtc);
        Assert.Equal(generation.StartedAtUtc.ToUniversalTime(), latest.StartedAtUtc);
    }

    [Fact]
    public async Task Latest_returns_the_newest_generation()
    {
        await _repository.AddAsync(MakeGeneration(ScanOutcome.Completed, startedOffsetMinutes: -30));
        await Task.Delay(20); // Distinct timestamps.
        var newer = await _repository.AddAsync(MakeGeneration(ScanOutcome.Failed, startedOffsetMinutes: 0));

        var latest = await _repository.GetLatestForLibraryAsync(_library.Id);

        Assert.NotNull(latest);
        Assert.Equal(newer.Id, latest.Id);
    }

    [Fact]
    public async Task Latest_is_null_for_a_never_scanned_library()
    {
        Assert.Null(await _repository.GetLatestForLibraryAsync(_library.Id));
    }

    [Fact]
    public async Task Unknown_library_is_rejected_by_foreign_key()
    {
        var orphan = MakeGeneration(ScanOutcome.Completed, 0) with { LibraryId = long.MaxValue };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.AddAsync(orphan));
    }

    private static DateTimeOffset Start() => new(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);

    private ScanGeneration MakeGeneration(ScanOutcome outcome, double startedOffsetMinutes) => new(
        Id: 0,
        LibraryId: _library.Id,
        StartedAtUtc: DateTimeOffset.UtcNow.AddMinutes(startedOffsetMinutes),
        FinishedAtUtc: outcome == ScanOutcome.Failed ? DateTimeOffset.UtcNow : null,
        Outcome: outcome,
        FilesSeen: 1,
        FilesAdded: 0,
        FilesUpdated: 0,
        FilesUnchanged: 1,
        FilesMarkedMissing: 0,
        WarningCount: 0);

    private static Library MakeLibrary() => new(
        Id: 0,
        Name: "Test",
        RootPath: @"C:\photos",
        NormalizedRootPath: @"C:\photos",
        CreatedAtUtc: DateTimeOffset.UtcNow);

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
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }
}
