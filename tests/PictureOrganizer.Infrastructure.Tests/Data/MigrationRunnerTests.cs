using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class MigrationRunnerTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly MigrationRunner _runner;

    public MigrationRunnerTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _runner = new MigrationRunner(_database);
    }

    [Fact]
    public void Initialize_applies_pending_migrations_and_records_them()
    {
        _database.Initialize(_runner);

        Assert.Contains(1L, ReadAppliedVersions());
    }

    [Fact]
    public void Initialize_is_idempotent()
    {
        _database.Initialize(_runner);
        var appliedSecondTime = _database.Initialize(_runner);

        Assert.Empty(appliedSecondTime);
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM schema_migration WHERE version = 1;";
        Assert.Equal(1L, (long)command.ExecuteScalar()!);
    }

    [Fact]
    public void Database_uses_the_documented_pragma_profile()
    {
        using var connection = _database.OpenConnection();

        Assert.Equal(1L, (long)Scalar(connection, "PRAGMA foreign_keys;"));
        Assert.Equal("wal", ((string)Scalar(connection, "PRAGMA journal_mode;")).ToLowerInvariant());
        Assert.Equal(1L, (long)Scalar(connection, "PRAGMA synchronous;")); // 1 = NORMAL
        Assert.Equal(5000L, (long)Scalar(connection, "PRAGMA busy_timeout;"));
    }

    [Fact]
    public void Embedded_migrations_are_discovered_from_the_shared_migrations_folder()
    {
        var migrations = _runner.LoadEmbeddedMigrations().OrderBy(m => m.Version).ToList();

        Assert.Equal(21, migrations.Count);
        Assert.Equal(1L, migrations[0].Version);
        Assert.Contains("CREATE TABLE library", migrations[0].Sql);
        Assert.Contains("CREATE TABLE media_item", migrations[0].Sql);
        Assert.Equal(2L, migrations[1].Version);
        Assert.Contains("CREATE TABLE scan_generation", migrations[1].Sql);
        Assert.Equal(3L, migrations[2].Version);
        Assert.Contains("CREATE TABLE background_job", migrations[2].Sql);
        Assert.Equal(4L, migrations[3].Version);
        Assert.Contains("CREATE TABLE media_metadata", migrations[3].Sql);
        Assert.Contains("CREATE TABLE thumbnail", migrations[3].Sql);
        Assert.Equal(5L, migrations[4].Version);
        Assert.Contains("background_job_new", migrations[4].Sql);
        Assert.Equal(6L, migrations[5].Version);
        Assert.Contains("CREATE TABLE tag", migrations[5].Sql);
        Assert.Contains("CREATE TABLE album", migrations[5].Sql);
        Assert.Contains("ADD COLUMN favorite", migrations[5].Sql);
        Assert.Equal(7L, migrations[6].Version);
        Assert.Contains("CREATE VIRTUAL TABLE media_fts USING fts5", migrations[6].Sql);
        Assert.Contains("AFTER INSERT ON media_item", migrations[6].Sql);
        Assert.Equal(8L, migrations[7].Version);
        Assert.Contains("CREATE TABLE content_hash", migrations[7].Sql);
        Assert.Contains("idx_media_item_size", migrations[7].Sql);
        Assert.Equal(9L, migrations[8].Version);
        Assert.Contains("CREATE TABLE perceptual_hash", migrations[8].Sql);
        Assert.Contains("ON DELETE CASCADE", migrations[8].Sql);
        Assert.Equal(10L, migrations[9].Version);
        Assert.Contains("CREATE TABLE image_embedding", migrations[9].Sql);
        Assert.Contains("vector", migrations[9].Sql);
        Assert.Equal(11L, migrations[10].Version);
        Assert.Contains("CREATE TABLE vision_suggestion", migrations[10].Sql);
        Assert.Contains("ON DELETE CASCADE", migrations[10].Sql);
        Assert.Contains("uq_vision_suggestion_pending_caption", migrations[10].Sql);
        Assert.Equal(12L, migrations[11].Version);
        Assert.Contains("CREATE TABLE detected_face", migrations[11].Sql);
        Assert.Contains("CREATE TABLE face_embedding", migrations[11].Sql);
        Assert.Contains("CREATE TABLE person", migrations[11].Sql);
        Assert.Equal(13L, migrations[12].Version);
        Assert.Contains("CREATE TABLE ocr_result", migrations[12].Sql);
        Assert.Contains("CREATE VIRTUAL TABLE ocr_fts USING fts5", migrations[12].Sql);
        Assert.Equal(14L, migrations[13].Version);
        Assert.Contains("background_job_new", migrations[13].Sql);
        Assert.Contains("'Ocr'", migrations[13].Sql);
        Assert.Equal(15L, migrations[14].Version);
        Assert.Contains("is_smart", migrations[14].Sql);
        Assert.Contains("criteria_json", migrations[14].Sql);
        Assert.Equal(16L, migrations[15].Version);
        Assert.Contains("background_job_new", migrations[15].Sql);
        Assert.Contains("'Vision'", migrations[15].Sql);
        Assert.Equal(17L, migrations[16].Version);
        Assert.Contains("CREATE TABLE media_face_scan", migrations[16].Sql);
        Assert.Equal(18L, migrations[17].Version);
        Assert.Contains("duration_seconds", migrations[17].Sql);
        Assert.Equal(19L, migrations[18].Version);
        Assert.Contains("CREATE TABLE IF NOT EXISTS media_place", migrations[18].Sql);
        Assert.Equal(20L, migrations[19].Version);
        Assert.Contains("capture_date_utc", migrations[19].Sql);
        Assert.Contains("idx_media_item_library_status_date", migrations[19].Sql);
        Assert.Contains("idx_album_item_album_added", migrations[19].Sql);
        Assert.Contains("DROP INDEX IF EXISTS idx_media_item_library_id", migrations[19].Sql);
        Assert.Equal(21L, migrations[20].Version);
        Assert.Contains("CREATE TABLE IF NOT EXISTS file_operation", migrations[20].Sql);
        Assert.Contains("idx_file_operation_occurred", migrations[20].Sql);
    }

    [Fact]
    public async Task Capture_date_is_backfilled_and_kept_in_sync_by_triggers()
    {
        var applied = _database.Initialize(_runner);

        Assert.Contains(20L, applied);

        var libraries = new SqliteLibraryRepository(_database);
        var mediaItems = new SqliteMediaItemRepository(_database);
        var metadata = new SqliteMediaMetadataRepository(_database);
        var library = await libraries.CreateAsync(new Library(
            0, "Sync", @"C:\sync", @"C:\sync", DateTimeOffset.UtcNow));
        var item = await mediaItems.AddAsync(new MediaItem(
            0, library.Id, @"2024\captured.jpg", @"C:\sync\2024\captured.jpg", @"C:\sync\2024",
            "captured.jpg", ".jpg", 100, DateTimeOffset.Now, DateTimeOffset.UtcNow,
            MediaItemStatus.Present));

        // No metadata yet: denormalized column stays NULL and does not break queries.
        Assert.Null(await ReadCaptureDateAsync(item.Id));

        // Trigger keeps the denormalized column current on metadata insert…
        var taken = new DateTimeOffset(2024, 7, 1, 12, 0, 0, TimeSpan.Zero);
        await metadata.UpsertAsync(MakeMetadataRow(item.Id, taken));
        Assert.Equal(SqliteTime.Write(taken), await ReadCaptureDateAsync(item.Id));

        // …and on metadata update (e.g. filename-date recovery).
        var replaced = new DateTimeOffset(2019, 3, 4, 5, 6, 7, TimeSpan.Zero);
        await metadata.UpsertAsync(MakeMetadataRow(item.Id, replaced));
        Assert.Equal(SqliteTime.Write(replaced), await ReadCaptureDateAsync(item.Id));
    }

    private static MediaMetadata MakeMetadataRow(long mediaItemId, DateTimeOffset dateTakenUtc) => new(
        mediaItemId,
        SourceFileSizeBytes: 100,
        SourceLastWriteTimeUtc: DateTimeOffset.UtcNow,
        CameraMake: null,
        CameraModel: null,
        DateTakenUtc: dateTakenUtc,
        WidthPx: 100,
        HeightPx: 100,
        Orientation: 1,
        GpsLatitude: null,
        GpsLongitude: null,
        DurationSeconds: null);

    private async Task<string?> ReadCaptureDateAsync(long mediaItemId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT capture_date_utc FROM media_item WHERE id = $id;";
        command.Parameters.AddWithValue("$id", mediaItemId);
        var result = await command.ExecuteScalarAsync();
        return result as string;
    }
    private static object Scalar(Microsoft.Data.Sqlite.SqliteConnection connection, string text)
    {
        using var command = connection.CreateCommand();
        command.CommandText = text;
        return command.ExecuteScalar()!;
    }

    private HashSet<long> ReadAppliedVersions()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT version FROM schema_migration;";
        using var reader = command.ExecuteReader();

        var versions = new HashSet<long>();
        while (reader.Read())
        {
            versions.Add(reader.GetInt64(0));
        }

        return versions;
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
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }
}
