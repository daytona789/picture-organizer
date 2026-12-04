using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Clustering;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Clustering;

public sealed class DateTimeEventClustererTests
{
    private readonly DateTimeEventClusterer _clusterer = new();

    private static MediaItem MakeItem(long id, DateTimeOffset date, bool favorite = false, int? rating = null) => new(
        Id: id,
        LibraryId: 1,
        NormalizedPath: $"photo_{id}.jpg",
        DisplayPath: $@"C:\Photos\photo_{id}.jpg",
        DirectoryPath: @"C:\Photos",
        FileName: $"photo_{id}.jpg",
        Extension: ".jpg",
        FileSizeBytes: 1024,
        LastWriteTimeUtc: date,
        DateAddedUtc: date,
        Status: MediaItemStatus.Present,
        IsFavorite: favorite,
        Rating: rating);

    [Fact]
    public void Empty_input_returns_no_clusters()
    {
        var clusters = _clusterer.Cluster([]);
        Assert.Empty(clusters);
    }

    [Fact]
    public void Photos_within_gap_grouped_into_single_cluster()
    {
        var baseDate = new DateTimeOffset(2024, 7, 10, 10, 0, 0, TimeSpan.Zero);
        var items = new List<MediaItem>
        {
            MakeItem(1, baseDate),
            MakeItem(2, baseDate.AddHours(2)),
            MakeItem(3, baseDate.AddHours(5)),
            MakeItem(4, baseDate.AddHours(12)),
            MakeItem(5, baseDate.AddHours(18)),
        };

        var clusters = _clusterer.Cluster(items, minPhotosPerEvent: 5);

        Assert.Single(clusters);
        Assert.Equal(5, clusters[0].PhotoCount);
        Assert.Equal(items.Select(i => i.Id), clusters[0].MediaItemIds);
    }

    [Fact]
    public void Gap_exceeding_threshold_separates_clusters()
    {
        var event1Start = new DateTimeOffset(2024, 5, 1, 10, 0, 0, TimeSpan.Zero);
        var event2Start = new DateTimeOffset(2024, 5, 10, 10, 0, 0, TimeSpan.Zero);

        var items = new List<MediaItem>
        {
            // Event 1 (5 items)
            MakeItem(1, event1Start),
            MakeItem(2, event1Start.AddHours(2)),
            MakeItem(3, event1Start.AddHours(4)),
            MakeItem(4, event1Start.AddHours(6)),
            MakeItem(5, event1Start.AddHours(8)),

            // Event 2 (5 items)
            MakeItem(6, event2Start),
            MakeItem(7, event2Start.AddHours(1)),
            MakeItem(8, event2Start.AddHours(2)),
            MakeItem(9, event2Start.AddHours(3)),
            MakeItem(10, event2Start.AddHours(4)),
        };

        var clusters = _clusterer.Cluster(items, maxGapBetweenPhotos: TimeSpan.FromHours(24), minPhotosPerEvent: 5);

        Assert.Equal(2, clusters.Count);
        // Newest first: Event 2 then Event 1
        Assert.NotNull(clusters[0].CoverMediaItemId);
        Assert.Equal(5, clusters[0].PhotoCount);
        Assert.Equal(5, clusters[1].PhotoCount);
    }

    [Fact]
    public void Small_groups_below_minimum_are_filtered_out()
    {
        var baseDate = new DateTimeOffset(2024, 7, 10, 10, 0, 0, TimeSpan.Zero);
        var items = new List<MediaItem>
        {
            MakeItem(1, baseDate),
            MakeItem(2, baseDate.AddHours(1)),
            MakeItem(3, baseDate.AddHours(2)), // only 3 items
        };

        var clusters = _clusterer.Cluster(items, minPhotosPerEvent: 5);
        Assert.Empty(clusters);
    }

    [Fact]
    public void Cover_photo_prioritizes_favorites_then_ratings()
    {
        var baseDate = new DateTimeOffset(2024, 8, 1, 10, 0, 0, TimeSpan.Zero);
        var items = new List<MediaItem>
        {
            MakeItem(1, baseDate),
            MakeItem(2, baseDate.AddHours(1), rating: 3),
            MakeItem(3, baseDate.AddHours(2), favorite: true),
            MakeItem(4, baseDate.AddHours(3), rating: 5),
            MakeItem(5, baseDate.AddHours(4)),
        };

        var clusters = _clusterer.Cluster(items, minPhotosPerEvent: 5);

        Assert.Single(clusters);
        // Item 3 is favorite, so it should be the cover item
        Assert.Equal(3, clusters[0].CoverMediaItemId);
    }

    [Fact]
    public void Format_date_range_title_handles_single_and_multi_day()
    {
        var sameDayStart = new DateTimeOffset(2024, 8, 15, 9, 0, 0, TimeSpan.Zero);
        var sameDayEnd = new DateTimeOffset(2024, 8, 15, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal("August 15, 2024", DateTimeEventClusterer.FormatDateRangeTitle(sameDayStart, sameDayEnd));

        var sameMonthStart = new DateTimeOffset(2024, 7, 12, 10, 0, 0, TimeSpan.Zero);
        var sameMonthEnd = new DateTimeOffset(2024, 7, 16, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal("July 12–16, 2024", DateTimeEventClusterer.FormatDateRangeTitle(sameMonthStart, sameMonthEnd));
    }

    [Fact]
    public void ClusterEnriched_prioritizes_DateTakenUtc_over_LastWriteTimeUtc()
    {
        // File mtimes are all in 2025 (e.g. copied files), but EXIF dates are in 2023
        var fileMtime = new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var exifDate = new DateTimeOffset(2023, 6, 15, 10, 0, 0, TimeSpan.Zero);

        var items = new List<AlbumClusteringItem>
        {
            new(MakeItem(1, fileMtime), DateTakenUtc: exifDate),
            new(MakeItem(2, fileMtime), DateTakenUtc: exifDate.AddHours(1)),
            new(MakeItem(3, fileMtime), DateTakenUtc: exifDate.AddHours(2)),
            new(MakeItem(4, fileMtime), DateTakenUtc: exifDate.AddHours(3)),
            new(MakeItem(5, fileMtime), DateTakenUtc: exifDate.AddHours(4)),
        };

        var clusters = _clusterer.ClusterEnriched(items, minPhotosPerEvent: 5);

        Assert.Single(clusters);
        Assert.Contains("June 15, 2023", clusters[0].SuggestedTitle);
        Assert.Equal(exifDate, clusters[0].StartDateUtc);
    }

    [Fact]
    public void ClusterEnriched_generates_holiday_titles()
    {
        var christmas = new DateTimeOffset(2024, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var items = new List<AlbumClusteringItem>
        {
            new(MakeItem(1, christmas)),
            new(MakeItem(2, christmas.AddHours(1))),
            new(MakeItem(3, christmas.AddHours(2))),
            new(MakeItem(4, christmas.AddHours(3))),
            new(MakeItem(5, christmas.AddHours(4))),
        };

        var clusters = _clusterer.ClusterEnriched(items, minPhotosPerEvent: 5);

        Assert.Single(clusters);
        Assert.Equal("Christmas 2024", clusters[0].SuggestedTitle);
        Assert.Equal("Holiday", clusters[0].Category);
    }

    [Fact]
    public void ClusterEnriched_generates_vision_theme_titles()
    {
        var summerDate = new DateTimeOffset(2024, 7, 20, 10, 0, 0, TimeSpan.Zero);
        var beachTags = new List<string> { "beach", "ocean", "sand", "sunny" };

        var items = new List<AlbumClusteringItem>
        {
            new(MakeItem(1, summerDate), VisionTags: beachTags),
            new(MakeItem(2, summerDate.AddHours(1)), VisionTags: beachTags),
            new(MakeItem(3, summerDate.AddHours(2)), VisionTags: beachTags),
            new(MakeItem(4, summerDate.AddHours(3)), VisionTags: beachTags),
            new(MakeItem(5, summerDate.AddHours(4)), VisionTags: beachTags),
        };

        var clusters = _clusterer.ClusterEnriched(items, minPhotosPerEvent: 5);

        Assert.Single(clusters);
        Assert.Contains("Beach Trip", clusters[0].SuggestedTitle);
    }

    [Fact]
    public void ClusterEnriched_generates_folder_name_titles()
    {
        var date = new DateTimeOffset(2024, 5, 10, 10, 0, 0, TimeSpan.Zero);

        var items = new List<AlbumClusteringItem>
        {
            new(MakeItem(1, date), FolderName: "Trip to Rome"),
            new(MakeItem(2, date.AddHours(1)), FolderName: "Trip to Rome"),
            new(MakeItem(3, date.AddHours(2)), FolderName: "Trip to Rome"),
            new(MakeItem(4, date.AddHours(3)), FolderName: "Trip to Rome"),
            new(MakeItem(5, date.AddHours(4)), FolderName: "Trip to Rome"),
        };

        var clusters = _clusterer.ClusterEnriched(items, minPhotosPerEvent: 5);

        Assert.Single(clusters);
        Assert.Contains("Trip to Rome", clusters[0].SuggestedTitle);
    }

    [Fact]
    public void ClusterEnriched_generates_people_titles()
    {
        var date = new DateTimeOffset(2024, 9, 5, 10, 0, 0, TimeSpan.Zero);
        var people = new List<string> { "Emma" };

        var items = new List<AlbumClusteringItem>
        {
            new(MakeItem(1, date), PeopleNames: people),
            new(MakeItem(2, date.AddHours(1)), PeopleNames: people),
            new(MakeItem(3, date.AddHours(2)), PeopleNames: people),
            new(MakeItem(4, date.AddHours(3)), PeopleNames: people),
            new(MakeItem(5, date.AddHours(4)), PeopleNames: people),
        };

        var clusters = _clusterer.ClusterEnriched(items, minPhotosPerEvent: 5);

        Assert.Single(clusters);
        Assert.Contains("Emma", clusters[0].SuggestedTitle);
        Assert.Equal("People", clusters[0].Category);
    }
}
