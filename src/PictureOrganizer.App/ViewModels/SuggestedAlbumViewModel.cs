using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// View model for an automatically suggested event or trip album.
/// </summary>
public sealed partial class SuggestedAlbumViewModel : ObservableObject
{
    public EventCluster Cluster { get; }

    [ObservableProperty]
    private string _title;

    public string DateRangeText { get; }

    public int PhotoCount => Cluster.PhotoCount;

    public string PhotoCountText => $"{PhotoCount} photo{(PhotoCount == 1 ? string.Empty : "s")}";

    public string? CoverThumbnailPath { get; }

    public bool HasCoverThumbnail => !string.IsNullOrWhiteSpace(CoverThumbnailPath);

    public IReadOnlyList<long> MediaItemIds => Cluster.MediaItemIds;

    public string Category => Cluster.Category ?? "Trip";

    public string CategoryBadge => Category switch
    {
        "Trip" => "🏖️ Trip",
        "Outing" => "🗓️ Outing",
        "People" => "👥 People",
        "Best Of" => "⭐ Best Of",
        "Holiday" => "🎄 Holiday",
        "Season" => "☀️ Season",
        _ => "📁 Album"
    };

    public string Subtitle => !string.IsNullOrWhiteSpace(Cluster.Subtitle)
        ? Cluster.Subtitle
        : $"{DateRangeText} • {PhotoCountText}";

    public bool IsSmartEligible => Cluster.SmartCriteria is not null;

    public SmartAlbumCriteria? SmartCriteria => Cluster.SmartCriteria;

    public SuggestedAlbumViewModel(EventCluster cluster, string thumbnailCacheRoot)
    {
        Cluster = cluster ?? throw new ArgumentNullException(nameof(cluster));
        _title = cluster.SuggestedTitle;
        DateRangeText = cluster.StartDateUtc.Date == cluster.EndDateUtc.Date
            ? cluster.StartDateUtc.ToLocalTime().ToString("d")
            : $"{cluster.StartDateUtc.ToLocalTime():d} – {cluster.EndDateUtc.ToLocalTime():d}";

        CoverThumbnailPath = cluster.CoverThumbnailRelativePath is null
            ? null
            : Path.Combine(thumbnailCacheRoot, cluster.CoverThumbnailRelativePath.Replace('/', Path.DirectorySeparatorChar));
    }
}
