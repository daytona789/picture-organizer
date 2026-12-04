using System.IO;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteSearchQueryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteMediaMetadataRepository _metadata;
    private readonly SqliteThumbnailRepository _thumbnails;
    private readonly SqliteTagRepository _tags;
    private readonly SqliteAlbumRepository _albums;
    private readonly SqliteSearchQuery _query;

    public SqliteSearchQueryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _metadata = new SqliteMediaMetadataRepository(_database);
        _thumbnails = new SqliteThumbnailRepository(_database);
        _tags = new SqliteTagRepository(_database);
        _albums = new SqliteAlbumRepository(_database);
        _query = new SqliteSearchQuery(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task File_name_terms_match_case_insensitively_and_require_all_tokens()
    {
        var sunset = await AddImageAsync("Sunset-Beach.jpg", directory: "vacation");
        await AddImageAsync("sunset.jpg", directory: "home");
        await AddImageAsync("beach.jpg", directory: "home");

        var page = await SearchAsync("SUNSET beach");

        var ids = page.Entries.Select(entry => entry.MediaItemId).ToArray();
        Assert.Equal([sunset.Id], ids); // Both terms required; matching is case-insensitive.
        Assert.Equal(1, page.TotalCount);
    }

    [Fact]
    public async Task Folder_names_are_searchable()
    {
        var inFolder = await AddImageAsync("pic.jpg", directory: "Japan2024");
        await AddImageAsync("other.jpg", directory: "Germany");

        var page = await SearchAsync("japan");

        Assert.Equal([inFolder.Id], page.Entries.Select(entry => entry.MediaItemId).ToArray());
    }

    [Fact]
    public async Task Empty_query_with_no_filters_returns_whole_library_deterministically()
    {
        var first = await AddImageAsync("a.jpg");
        var second = await AddImageAsync("b.jpg");
        await _metadata.UpsertAsync(MakeMetadata(second.Id, dateTaken: new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero)));
        await _metadata.UpsertAsync(MakeMetadata(first.Id, dateTaken: new DateTimeOffset(2023, 2, 1, 0, 0, 0, TimeSpan.Zero)));

        var page = await SearchAsync(string.Empty);

        // Same ordering contract as the gallery: dated newest first.
        Assert.Equal([second.Id, first.Id], page.Entries.Select(entry => entry.MediaItemId).ToArray());
        Assert.Equal(2, page.TotalCount);
    }

    [Fact]
    public async Task Favorite_and_rating_filters_combine()
    {
        var favoriteRated = await AddImageAsync("keep.jpg");            // favorite + 5★
        var favoriteUnrated = await AddImageAsync("fav-unrated.jpg");   // favorite only
        var ratedPlain = await AddImageAsync("rated.jpg");              // 3★ only

        await _mediaItems.SetFavoriteAsync(favoriteRated.Id, true);
        await _mediaItems.SetRatingAsync(favoriteRated.Id, 5);
        await _mediaItems.SetFavoriteAsync(favoriteUnrated.Id, true);
        await _mediaItems.SetRatingAsync(ratedPlain.Id, 3);

        // Deterministic ordering still applies: undated rows fall back to id descending.
        var favorites = await SearchAsync("", favoritesOnly: true);
        Assert.Equal([favoriteUnrated.Id, favoriteRated.Id], favorites.Entries.Select(entry => entry.MediaItemId).ToArray());

        var bothFilters = await SearchAsync("", favoritesOnly: true, minRating: 2);
        Assert.Equal([favoriteRated.Id], bothFilters.Entries.Select(entry => entry.MediaItemId).ToArray());

        var ratingOnly = await SearchAsync("", minRating: 3);
        Assert.Equal([ratedPlain.Id, favoriteRated.Id], ratingOnly.Entries.Select(entry => entry.MediaItemId).ToArray());

        var unratedBelowFloor = await SearchAsync("", minRating: 6);
        Assert.Empty(unratedBelowFloor.Entries);
    }

    [Fact]
    public async Task Tag_filter_selects_only_tagged_items()
    {
        var tagged = await AddImageAsync("tagged.jpg");
        var untagged = await AddImageAsync("untagged.jpg");
        var tag = await _tags.CreateAsync("Keepers");
        await _tags.AssignToMediaItemAsync(tagged.Id, tag.Id);

        var page = await SearchAsync("", tagId: tag.Id);

        Assert.Equal([tagged.Id], page.Entries.Select(entry => entry.MediaItemId).ToArray());
    }

    [Fact]
    public async Task Missing_items_and_non_image_files_never_match()
    {
        await AddImageAsync("findme.jpg", status: MediaItemStatus.Missing);
        await AddImageAsync("findme.txt");

        var page = await SearchAsync("findme");

        Assert.Empty(page.Entries);
        Assert.Equal(0, page.TotalCount);
    }

    [Fact]
    public async Task Paging_walks_matches_exactly_once()
    {
        for (var i = 1; i <= 5; i++)
        {
            await AddImageAsync($"trip-{i:00}.jpg", directory: "batchA");
        }

        var seen = new List<long>();
        var offset = 0;
        while (true)
        {
            var page = await SearchAsync("batchA", offset: offset, limit: 2);
            Assert.Equal(5, page.TotalCount);
            seen.AddRange(page.Entries.Select(entry => entry.MediaItemId));
            if (!page.HasMore)
            {
                break;
            }

            offset += page.Entries.Count;
        }

        Assert.Equal(5, seen.Distinct().Count());
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("OR AND NOT (")]
    [InlineData("a\"b OR c)")]
    [InlineData("--; DROP TABLE media_item")]
    [InlineData("   \t  ")]
    [InlineData("*** ###")]
    public async Task Hostile_or_meaningless_input_never_throws(string query)
    {
        await AddImageAsync("safe.jpg");

        var exception = await Record.ExceptionAsync(() => SearchAsync(query));

        Assert.Null(exception);
    }

    [Fact]
    public async Task Quoted_punctuation_is_stripped_but_words_still_match()
    {
        var item = await AddImageAsync("report-final.pdf.jpg");

        var page = await SearchAsync("\"report\" final! (pdf)");

        Assert.Equal([item.Id], page.Entries.Select(entry => entry.MediaItemId).ToArray());
    }

    [Fact]
    public async Task Index_follows_inserts_deletes_and_updates_via_triggers()
    {
        var renamed = await AddImageAsync("oldname.jpg");

        // UPDATE keeps the index current (repositories never rename files, but the
        // trigger must stay correct for path normalization changes).
        await _mediaItems.RecordObservationAsync(renamed.Id, 42, DateTimeOffset.UtcNow, MediaItemStatus.Present);
        Assert.Single((await SearchAsync("oldname")).Entries);

        var doomed = await AddImageAsync("doomed.jpg");
        await DeleteMediaItemAsync(doomed.Id);

        Assert.Empty((await SearchAsync("doomed")).Entries);
        Assert.Single((await SearchAsync("oldname")).Entries);
    }

    private async Task DeleteMediaItemAsync(long id)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM media_item WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync();
    }

    private Task<GalleryPageResult> SearchAsync(
        string query,
        bool favoritesOnly = false,
        int? minRating = null,
        long? tagId = null,
        int offset = 0,
        int limit = 10) =>
        _query.SearchAsync(new SearchRequest(_library.Id, query, favoritesOnly, minRating, tagId, offset, limit));

    private async Task<MediaItem> AddImageAsync(
        string fileName,
        string directory = "",
        MediaItemStatus status = MediaItemStatus.Present)
    {
        var fullPath = Path.Combine(_library.RootPath, directory, fileName);
        var item = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(fullPath),
            DisplayPath: fullPath,
            DirectoryPath: CatalogPaths.Normalize(Path.GetDirectoryName(fullPath)!),
            FileName: fileName,
            Extension: Path.GetExtension(fileName),
            FileSizeBytes: 100,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: status));
        return item;
    }

    private static MediaMetadata MakeMetadata(long mediaItemId, DateTimeOffset? dateTaken) => new(
        MediaItemId: mediaItemId,
        SourceFileSizeBytes: 100,
        SourceLastWriteTimeUtc: DateTimeOffset.UtcNow,
        CameraMake: null,
        CameraModel: null,
        DateTakenUtc: dateTaken,
        WidthPx: 800,
        HeightPx: 600,
        Orientation: 1,
        GpsLatitude: null,
        GpsLongitude: null);

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup on Windows file locking.
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
