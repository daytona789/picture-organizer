using System.Globalization;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Infrastructure.Clustering;

/// <summary>
/// Temporal photo clustering engine: identifies outings, events, and trips by analyzing
/// gaps between consecutive photo timestamps.
/// </summary>
public sealed class DateTimeEventClusterer : IEventClusterer
{
    private static readonly TimeSpan DefaultMaxGap = TimeSpan.FromHours(24);

    public IReadOnlyList<EventCluster> Cluster(
        IReadOnlyList<MediaItem> items,
        IReadOnlyDictionary<long, string?>? thumbnailRelativePaths = null,
        TimeSpan? maxGapBetweenPhotos = null,
        int minPhotosPerEvent = 5)
    {
        ArgumentNullException.ThrowIfNull(items);

        var enriched = items.Select(item => new AlbumClusteringItem(
            Item: item,
            DateTakenUtc: null,
            ThumbnailRelativePath: thumbnailRelativePaths is not null && thumbnailRelativePaths.TryGetValue(item.Id, out var thumb) ? thumb : null)).ToList();

        return ClusterEnriched(enriched, maxGapBetweenPhotos, minPhotosPerEvent);
    }

    public IReadOnlyList<EventCluster> ClusterEnriched(
        IReadOnlyList<AlbumClusteringItem> items,
        TimeSpan? maxGapBetweenPhotos = null,
        int minPhotosPerEvent = 5)
    {
        ArgumentNullException.ThrowIfNull(items);

        var gap = maxGapBetweenPhotos ?? DefaultMaxGap;
        var minPhotos = Math.Max(1, minPhotosPerEvent);

        var ordered = items
            .Where(i => i.Item.Status == MediaItemStatus.Present)
            .OrderBy(i => i.EffectiveTimestampUtc)
            .ToList();

        if (ordered.Count == 0)
        {
            return [];
        }

        var clusters = new List<EventCluster>();
        var currentGroup = new List<AlbumClusteringItem> { ordered[0] };

        for (var i = 1; i < ordered.Count; i++)
        {
            var current = ordered[i];
            var previous = ordered[i - 1];

            if (current.EffectiveTimestampUtc - previous.EffectiveTimestampUtc <= gap)
            {
                currentGroup.Add(current);
            }
            else
            {
                if (currentGroup.Count >= minPhotos)
                {
                    clusters.Add(BuildCluster(currentGroup));
                }

                currentGroup = [current];
            }
        }

        if (currentGroup.Count >= minPhotos)
        {
            clusters.Add(BuildCluster(currentGroup));
        }

        // Return clusters newest first so recent events/trips appear first
        return clusters.OrderByDescending(c => c.StartDateUtc).ToList();
    }

    private static EventCluster BuildCluster(List<AlbumClusteringItem> group)
    {
        var startUtc = group[0].EffectiveTimestampUtc;
        var endUtc = group[^1].EffectiveTimestampUtc;

        var (title, category, subtitle) = SemanticTitleGenerator.Generate(group, startUtc, endUtc);

        // Pick hero cover: (1) favorite, (2) highest rating >= 4, (3) detected people/faces, (4) middle photo
        var coverItem = group.FirstOrDefault(i => i.Item.IsFavorite)
            ?? group.OrderByDescending(i => i.Item.Rating ?? 0).FirstOrDefault(i => (i.Item.Rating ?? 0) >= 4)
            ?? group.FirstOrDefault(i => i.PeopleNames is { Count: > 0 })
            ?? group[group.Count / 2];

        return new EventCluster(
            SuggestedTitle: title,
            StartDateUtc: startUtc,
            EndDateUtc: endUtc,
            PhotoCount: group.Count,
            MediaItemIds: group.Select(i => i.Item.Id).ToList(),
            CoverMediaItemId: coverItem.Item.Id,
            CoverThumbnailRelativePath: coverItem.ThumbnailRelativePath,
            Category: category,
            Subtitle: subtitle);
    }

    public static string FormatDateRangeTitle(DateTimeOffset start, DateTimeOffset end)
    {
        if (start.Date == end.Date)
        {
            return start.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
        }

        if (start.Year == end.Year && start.Month == end.Month)
        {
            return $"{start.ToString("MMMM d", CultureInfo.InvariantCulture)}–{end.Day}, {end.Year}";
        }

        if (start.Year == end.Year)
        {
            return $"{start.ToString("MMM d", CultureInfo.InvariantCulture)} – {end.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
        }

        return $"{start.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)} – {end.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
    }
}
