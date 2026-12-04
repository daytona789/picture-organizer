using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqlitePersonRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly MediaItem _firstItem;
    private readonly MediaItem _secondItem;
    private readonly SqlitePersonRepository _repository;

    public SqlitePersonRepositoryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        var mediaItems = new SqliteMediaItemRepository(_database);
        _repository = new SqlitePersonRepository(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();

        _firstItem = AddItemAsync(mediaItems, "a.jpg").GetAwaiter().GetResult();
        _secondItem = AddItemAsync(mediaItems, "b.jpg").GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Summaries_list_counts_and_case_insensitive_ordering()
    {
        var alice = await _repository.CreateAsync("Alice");
        var bob = await _repository.CreateAsync("bob");

        var face1 = await InsertFaceAsync(_firstItem.Id, 10, 10, 100, 100, 0.95f);
        var face2 = await InsertFaceAsync(_firstItem.Id, 150, 10, 100, 100, 0.90f);
        var face3 = await InsertFaceAsync(_secondItem.Id, 20, 20, 100, 100, 0.85f);

        await _repository.AssignFaceAsync(alice.Id, face1);
        await _repository.AssignFaceAsync(alice.Id, face3);
        await _repository.AssignFaceAsync(bob.Id, face2);

        var summaries = await _repository.GetAllSummariesAsync();

        Assert.Equal(["Alice", "bob"], summaries.Select(p => p.Name));
        var aliceSummary = summaries.Single(p => p.Name == "Alice");
        Assert.Equal(2, aliceSummary.FaceCount);
        Assert.Equal(2, aliceSummary.PhotoCount);
        Assert.Equal(_firstItem.Id, aliceSummary.CoverMediaItemId);

        var bobSummary = summaries.Single(p => p.Name == "bob");
        Assert.Equal(1, bobSummary.FaceCount);
        Assert.Equal(1, bobSummary.PhotoCount);
    }

    [Fact]
    public async Task Create_rename_delete_person_and_duplicate_name_handling()
    {
        var person = await _repository.CreateAsync("Charlie");
        Assert.Equal("Charlie", person.Name);

        await Assert.ThrowsAsync<DuplicateEntityException>(() => _repository.CreateAsync("charlie"));

        await _repository.RenameAsync(person.Id, "Charles");
        var updated = await _repository.FindByIdAsync(person.Id);
        Assert.NotNull(updated);
        Assert.Equal("Charles", updated.Name);

        await _repository.DeleteAsync(person.Id);
        Assert.Null(await _repository.FindByIdAsync(person.Id));
    }

    [Fact]
    public async Task Assign_unassign_and_merge_persons()
    {
        var p1 = await _repository.CreateAsync("Person 1");
        var p2 = await _repository.CreateAsync("Person 2");

        var face1 = await InsertFaceAsync(_firstItem.Id, 10, 10, 80, 80, 0.9f);
        var face2 = await InsertFaceAsync(_secondItem.Id, 20, 20, 80, 80, 0.85f);

        await _repository.AssignFaceAsync(p1.Id, face1);
        await _repository.AssignFaceAsync(p2.Id, face2);

        // Reassigning face1 to p2 works (replaces assignment).
        await _repository.AssignFaceAsync(p2.Id, face1);
        var p2Summary = (await _repository.GetAllSummariesAsync()).Single(p => p.Id == p2.Id);
        Assert.Equal(2, p2Summary.FaceCount);

        // Unassign face2.
        await _repository.UnassignFaceAsync(face2);
        p2Summary = (await _repository.GetAllSummariesAsync()).Single(p => p.Id == p2.Id);
        Assert.Equal(1, p2Summary.FaceCount);

        // Merge p1 into p2.
        await _repository.AssignFaceAsync(p1.Id, face2);
        await _repository.MergePersonsAsync(p1.Id, p2.Id);

        var all = await _repository.GetAllSummariesAsync();
        Assert.Single(all);
        Assert.Equal(p2.Id, all[0].Id);
        Assert.Equal(2, all[0].FaceCount);
    }

    [Fact]
    public async Task GetFacesForMediaItemAsync_returns_faces_and_assigned_person()
    {
        var person = await _repository.CreateAsync("Diana");
        var faceId = await InsertFaceAsync(_firstItem.Id, 30, 40, 90, 90, 0.92f);
        await _repository.AssignFaceAsync(person.Id, faceId);

        var faces = await _repository.GetFacesForMediaItemAsync(_firstItem.Id);
        Assert.Single(faces);
        Assert.Equal(faceId, faces[0].Id);
        Assert.Equal(30, faces[0].X);
        Assert.Equal(40, faces[0].Y);
        Assert.Equal(person.Id, faces[0].PersonId);
        Assert.Equal("Diana", faces[0].PersonName);
    }

    [Fact]
    public async Task Deleting_media_item_cascades_detected_faces()
    {
        var person = await _repository.CreateAsync("Eve");
        var faceId = await InsertFaceAsync(_firstItem.Id, 10, 10, 50, 50, 0.88f);
        await _repository.AssignFaceAsync(person.Id, faceId);

        await using (var conn = _database.OpenConnection())
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM media_item WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", _firstItem.Id);
            await cmd.ExecuteNonQueryAsync();
        }

        var faces = await _repository.GetFacesForMediaItemAsync(_firstItem.Id);
        Assert.Empty(faces);

        var eveSummary = (await _repository.GetAllSummariesAsync()).Single(p => p.Id == person.Id);
        Assert.Equal(0, eveSummary.FaceCount);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private async Task<long> InsertFaceAsync(long mediaItemId, int x, int y, int w, int h, float score)
    {
        await using var conn = _database.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO detected_face (
                media_item_id, x, y, width, height, detection_score,
                source_file_size_bytes, source_last_write_time_utc, detected_at_utc
            ) VALUES (
                $mediaId, $x, $y, $w, $h, $score, 100, $now, $now
            );
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$mediaId", mediaItemId);
        cmd.Parameters.AddWithValue("$x", x);
        cmd.Parameters.AddWithValue("$y", y);
        cmd.Parameters.AddWithValue("$w", w);
        cmd.Parameters.AddWithValue("$h", h);
        cmd.Parameters.AddWithValue("$score", score);
        cmd.Parameters.AddWithValue("$now", SqliteTime.Write(DateTimeOffset.UtcNow));

        var id = (long)(await cmd.ExecuteScalarAsync())!;

        using var embCmd = conn.CreateCommand();
        embCmd.CommandText = """
            INSERT INTO face_embedding (face_id, algo_version, vector, embedded_at_utc)
            VALUES ($faceId, 'sface-128-v1', $vec, $now);
            """;
        embCmd.Parameters.AddWithValue("$faceId", id);
        var dummyVec = new float[128];
        dummyVec[0] = 1f;
        embCmd.Parameters.AddWithValue("$vec", EmbeddingCodec.ToBlob(dummyVec));
        embCmd.Parameters.AddWithValue("$now", SqliteTime.Write(DateTimeOffset.UtcNow));
        await embCmd.ExecuteNonQueryAsync();

        return id;
    }

    private static async Task<MediaItem> AddItemAsync(SqliteMediaItemRepository mediaItems, string fileName)
    {
        return await mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: 1,
            NormalizedPath: CatalogPaths.Normalize(@"C:\photos\" + fileName),
            DisplayPath: @"C:\photos\" + fileName,
            DirectoryPath: @"C:\photos",
            FileName: fileName,
            Extension: ".jpg",
            FileSizeBytes: 100,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-person-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
