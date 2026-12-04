using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteBackgroundJobRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteBackgroundJobRepository _repository;
    private readonly Library _library;
    private readonly long _generationId;

    public SqliteBackgroundJobRepositoryTests()
    {
        var database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        database.Initialize();
        var libraries = new SqliteLibraryRepository(database);
        _library = libraries.CreateAsync(MakeLibrary()).GetAwaiter().GetResult();
        _repository = new SqliteBackgroundJobRepository(database);

        // One real generation row so job links satisfy the foreign key.
        var persisted = new SqliteScanGenerationRepository(database)
            .AddAsync(MakeGeneration(_library.Id)).GetAwaiter().GetResult();
        _generationId = persisted.Id;
    }

    private static ScanGeneration MakeGeneration(long libraryId) => new(
        Id: 0,
        LibraryId: libraryId,
        StartedAtUtc: DateTimeOffset.UtcNow,
        FinishedAtUtc: DateTimeOffset.UtcNow,
        Outcome: ScanOutcome.Completed,
        FilesSeen: 1,
        FilesAdded: 1,
        FilesUpdated: 0,
        FilesUnchanged: 0,
        FilesMarkedMissing: 0,
        WarningCount: 0);

    [Fact]
    public async Task Add_assigns_an_id_and_the_row_roundtrips()
    {
        var queuedAt = Start();
        var job = await _repository.AddAsync(new BackgroundJob(
            Id: 0,
            LibraryId: _library.Id,
            Kind: BackgroundJobKind.Scan,
            Status: BackgroundJobStatus.Queued,
            QueuedAtUtc: queuedAt,
            StartedAtUtc: null,
            FinishedAtUtc: null,
            FilesProcessed: 0,
            FilesTotal: 0,
            ScanGenerationId: null,
            LastError: null));

        Assert.True(job.Id > 0);

        var loaded = await _repository.FindByIdAsync(job.Id);
        Assert.NotNull(loaded);
        Assert.Equal(BackgroundJobKind.Scan, loaded.Kind);
        Assert.Equal(BackgroundJobStatus.Queued, loaded.Status);
        Assert.Equal(_library.Id, loaded.LibraryId);
        Assert.Null(loaded.StartedAtUtc);
        Assert.Null(loaded.FinishedAtUtc);
        Assert.Null(loaded.ScanGenerationId);
        Assert.Null(loaded.LastError);
        Assert.Equal(queuedAt.ToUniversalTime(), loaded.QueuedAtUtc);
    }

    [Fact]
    public async Task Add_supports_ocr_job_kind()
    {
        var job = await _repository.AddAsync(new BackgroundJob(
            Id: 0,
            LibraryId: _library.Id,
            Kind: BackgroundJobKind.Ocr,
            Status: BackgroundJobStatus.Queued,
            QueuedAtUtc: DateTimeOffset.UtcNow,
            StartedAtUtc: null,
            FinishedAtUtc: null,
            FilesProcessed: 0,
            FilesTotal: 0,
            ScanGenerationId: null,
            LastError: null));

        Assert.True(job.Id > 0);

        var loaded = await _repository.FindByIdAsync(job.Id);
        Assert.NotNull(loaded);
        Assert.Equal(BackgroundJobKind.Ocr, loaded.Kind);
        Assert.Equal(BackgroundJobStatus.Queued, loaded.Status);
    }

    [Fact]
    public async Task Add_assigns_an_id_and_roundtrips_vision_job()
    {
        var job = await _repository.AddAsync(new BackgroundJob(
            Id: 0,
            LibraryId: _library.Id,
            Kind: BackgroundJobKind.Vision,
            Status: BackgroundJobStatus.Queued,
            QueuedAtUtc: DateTimeOffset.UtcNow,
            StartedAtUtc: null,
            FinishedAtUtc: null,
            FilesProcessed: 0,
            FilesTotal: 0,
            ScanGenerationId: null,
            LastError: null));

        Assert.True(job.Id > 0);

        var loaded = await _repository.FindByIdAsync(job.Id);
        Assert.NotNull(loaded);
        Assert.Equal(BackgroundJobKind.Vision, loaded.Kind);
        Assert.Equal(BackgroundJobStatus.Queued, loaded.Status);
    }

    [Fact]
    public async Task State_transitions_persist_exactly()
    {
        var startedAt = DateTimeOffset.UtcNow.AddSeconds(-5);
        var finishedAt = DateTimeOffset.UtcNow;
        var job = await QueueScanAsync();

        await _repository.MarkStartedAsync(job.Id, startedAt);
        await _repository.SetProgressAsync(job.Id, 40, 100);
        var running = await _repository.FindByIdAsync(job.Id);
        Assert.Equal(BackgroundJobStatus.Running, running?.Status);
        Assert.Equal(startedAt.ToUniversalTime(), running?.StartedAtUtc);
        Assert.Equal(40, running?.FilesProcessed);
        Assert.Equal(100, running?.FilesTotal);

        await _repository.MarkFinishedAsync(
            job.Id, BackgroundJobStatus.Completed, finishedAt, scanGenerationId: _generationId);

        var completed = await _repository.FindByIdAsync(job.Id);
        Assert.Equal(BackgroundJobStatus.Completed, completed?.Status);
        Assert.Equal(finishedAt.ToUniversalTime(), completed?.FinishedAtUtc);
        Assert.Equal(_generationId, completed?.ScanGenerationId);
    }

    [Fact]
    public async Task Failure_keeps_progress_and_records_the_error()
    {
        var job = await QueueScanAsync();
        await _repository.MarkStartedAsync(job.Id, DateTimeOffset.UtcNow);
        await _repository.SetProgressAsync(job.Id, 7, 50);

        await _repository.MarkFinishedAsync(
            job.Id, BackgroundJobStatus.Failed, DateTimeOffset.UtcNow, lastError: "root vanished");

        var failed = await _repository.FindByIdAsync(job.Id);
        Assert.Equal(BackgroundJobStatus.Failed, failed?.Status);
        Assert.Equal("root vanished", failed?.LastError);
        Assert.Equal(7, failed?.FilesProcessed); // Progress survives for diagnostics.
    }

    [Fact]
    public async Task MarkFinished_requires_a_terminal_status()
    {
        var job = await QueueScanAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _repository.MarkFinishedAsync(job.Id, BackgroundJobStatus.Queued, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Status_queries_partition_the_queue()
    {
        var first = await QueueScanAsync();
        var second = await QueueScanAsync();

        var queued = await _repository.GetByStatusAsync(BackgroundJobStatus.Queued);
        Assert.Equal([first.Id, second.Id], queued.Select(job => job.Id)); // Oldest queued first.

        await _repository.MarkStartedAsync(second.Id, DateTimeOffset.UtcNow);
        Assert.Empty(await _repository.GetByStatusAsync(BackgroundJobStatus.Cancelled));
        var stillQueued = await _repository.GetByStatusAsync(BackgroundJobStatus.Queued);
        Assert.Equal([first.Id], stillQueued.Select(job => job.Id));
    }

    [Fact]
    public async Task GetRecent_orders_newest_first_and_limits()
    {
        foreach (var minute in Enumerable.Range(0, 5))
        {
            await _repository.AddAsync(QueuedScan(_library.Id, Start().AddMinutes(minute)));
        }

        var recent = await _repository.GetRecentAsync(limit: 3);

        Assert.Equal(3, recent.Count);
        Assert.True(recent[0].QueuedAtUtc >= recent[^1].QueuedAtUtc);
    }

    [Fact]
    public async Task RequeueAsync_resets_status_and_clears_timestamps_and_error()
    {
        var job = await QueueScanAsync();
        await _repository.MarkStartedAsync(job.Id, DateTimeOffset.UtcNow);
        await _repository.SetProgressAsync(job.Id, 50, 100);
        await _repository.MarkFinishedAsync(job.Id, BackgroundJobStatus.Failed, DateTimeOffset.UtcNow, lastError: "Interrupted by shutdown");

        await _repository.RequeueAsync(job.Id);

        var requeued = await _repository.FindByIdAsync(job.Id);
        Assert.NotNull(requeued);
        Assert.Equal(BackgroundJobStatus.Queued, requeued.Status);
        Assert.Null(requeued.StartedAtUtc);
        Assert.Null(requeued.FinishedAtUtc);
        Assert.Null(requeued.LastError);
        // Preserves progress checkpoint
        Assert.Equal(50, requeued.FilesProcessed);
        Assert.Equal(100, requeued.FilesTotal);
    }

    private async Task<BackgroundJob> QueueScanAsync() =>
        await _repository.AddAsync(QueuedScan(_library.Id, Start()));

    private static BackgroundJob QueuedScan(long libraryId, DateTimeOffset queuedAt) => new(
        Id: 0,
        LibraryId: libraryId,
        Kind: BackgroundJobKind.Scan,
        Status: BackgroundJobStatus.Queued,
        QueuedAtUtc: queuedAt,
        StartedAtUtc: null,
        FinishedAtUtc: null,
        FilesProcessed: 0,
        FilesTotal: 0,
        ScanGenerationId: null,
        LastError: null);

    private static DateTimeOffset Start() => new(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);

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
