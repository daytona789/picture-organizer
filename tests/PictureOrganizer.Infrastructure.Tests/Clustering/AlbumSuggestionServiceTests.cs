using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Clustering;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Clustering;

public sealed class AlbumSuggestionServiceTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly DateTimeEventClusterer _clusterer = new();
    private readonly AlbumSuggestionService _service;
    private readonly Library _library;

    public AlbumSuggestionServiceTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        _libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _service = new AlbumSuggestionService(_database, _clusterer);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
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
            // Best effort cleanup.
        }
    }

    [Fact]
    public async Task Empty_database_returns_no_suggestions()
    {
        var suggestions = await _service.GenerateSuggestionsAsync();
        Assert.Empty(suggestions);
    }

    [Fact]
    public async Task Temporal_clustering_produces_suggestions()
    {
        var baseDate = new DateTimeOffset(2024, 6, 15, 10, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 6; i++)
        {
            await AddItemAsync($"photo_{i}.jpg", baseDate.AddHours(i));
        }

        var suggestions = await _service.GenerateSuggestionsAsync(minPhotosPerEvent: 5);

        Assert.NotEmpty(suggestions);
        var trip = suggestions.FirstOrDefault(s => s.Category == "Outing" || s.Category == "Trip");
        Assert.NotNull(trip);
        Assert.Equal(6, trip.PhotoCount);
        Assert.Contains("June 15, 2024", trip.SuggestedTitle);
    }

    [Fact]
    public async Task Best_of_year_suggestions_generated_for_favorites_and_high_ratings()
    {
        var year2023 = new DateTimeOffset(2023, 5, 1, 12, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 5; i++)
        {
            await AddItemAsync($"fav_{i}.jpg", year2023.AddDays(i * 10), isFavorite: true, rating: 5);
        }

        var suggestions = await _service.GenerateSuggestionsAsync(minPhotosPerEvent: 5);

        var bestOf = suggestions.FirstOrDefault(s => s.Category == "Best Of" && s.SuggestedTitle == "Best of 2023");
        Assert.NotNull(bestOf);
        Assert.Equal(5, bestOf.PhotoCount);
        Assert.NotNull(bestOf.SmartCriteria);
        Assert.Equal(4, bestOf.SmartCriteria.MinRating);
        Assert.Equal(2023, bestOf.SmartCriteria.FromDateUtc?.Year);
    }

    [Fact]
    public async Task People_suggestions_generated_when_faces_tagged_to_person()
    {
        var personRepo = new SqlitePersonRepository(_database);
        var alice = await personRepo.CreateAsync("Alice");

        var baseDate = new DateTimeOffset(2024, 3, 1, 12, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 5; i++)
        {
            var item = await AddItemAsync($"alice_{i}.jpg", baseDate.AddDays(i));
            var faceId = await InsertFaceAsync(item.Id);
            await personRepo.AssignFaceAsync(alice.Id, faceId);
        }

        var suggestions = await _service.GenerateSuggestionsAsync(minPhotosPerEvent: 5);

        var aliceSuggestion = suggestions.FirstOrDefault(s => s.Category == "People" && s.SuggestedTitle == "Photos with Alice");
        Assert.NotNull(aliceSuggestion);
        Assert.Equal(5, aliceSuggestion.PhotoCount);
        Assert.NotNull(aliceSuggestion.SmartCriteria);
        Assert.Equal(alice.Id, aliceSuggestion.SmartCriteria.PersonId);
        Assert.Equal("Alice", aliceSuggestion.SmartCriteria.PersonName);
    }

    private async Task<MediaItem> AddItemAsync(
        string fileName,
        DateTimeOffset timestamp,
        bool isFavorite = false,
        int? rating = null)
    {
        var item = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(Path.Combine(_library.RootPath, fileName)),
            DisplayPath: Path.Combine(_library.RootPath, fileName),
            DirectoryPath: _library.RootPath,
            FileName: fileName,
            Extension: Path.GetExtension(fileName),
            FileSizeBytes: 2048,
            LastWriteTimeUtc: timestamp,
            DateAddedUtc: timestamp,
            Status: MediaItemStatus.Present,
            IsFavorite: isFavorite,
            Rating: rating));

        if (isFavorite)
        {
            await _mediaItems.SetFavoriteAsync(item.Id, true);
        }

        if (rating.HasValue)
        {
            await _mediaItems.SetRatingAsync(item.Id, rating.Value);
        }

        return item;
    }

    private async Task<long> InsertFaceAsync(long mediaItemId)
    {
        await using var connection = _database.OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO detected_face (
                media_item_id, x, y, width, height, detection_score,
                source_file_size_bytes, source_last_write_time_utc, detected_at_utc
            ) VALUES (
                $mediaId, 10, 10, 100, 100, 0.95, 100, $now, $now
            );
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$mediaId", mediaItemId);
        cmd.Parameters.AddWithValue("$now", SqliteTime.Write(DateTimeOffset.UtcNow));
        var id = (long)(await cmd.ExecuteScalarAsync())!;

        using var embCmd = connection.CreateCommand();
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

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-clustersug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
