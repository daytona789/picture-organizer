namespace PictureOrganizer.Core.Entities;

/// <summary>
/// Filter criteria defining the rules of a Smart / Dynamic Saved Album.
/// Evaluated on-the-fly at query time without altering static album items or original files.
/// </summary>
public sealed record SmartAlbumCriteria
{
    public bool FavoritesOnly { get; init; }

    public int? MinRating { get; init; }

    public long? TagId { get; init; }

    public string? TagName { get; init; }

    public long? PersonId { get; init; }

    public string? PersonName { get; init; }

    public string? TextQuery { get; init; }

    public DateTimeOffset? FromDateUtc { get; init; }

    public DateTimeOffset? ToDateUtc { get; init; }

    public long? LibraryId { get; init; }

    /// <summary>Returns a concise human-readable summary of the active rules.</summary>
    public string ToSummaryText()
    {
        var parts = new List<string>();

        if (FavoritesOnly)
        {
            parts.Add("Favorites");
        }

        if (MinRating.HasValue)
        {
            parts.Add($"Rating {MinRating.Value}★+");
        }

        if (!string.IsNullOrWhiteSpace(TagName))
        {
            parts.Add($"Tag: {TagName}");
        }

        if (!string.IsNullOrWhiteSpace(PersonName))
        {
            parts.Add($"Person: {PersonName}");
        }

        if (!string.IsNullOrWhiteSpace(TextQuery))
        {
            parts.Add($"Matching \"{TextQuery}\"");
        }

        if (FromDateUtc.HasValue && ToDateUtc.HasValue)
        {
            parts.Add($"{FromDateUtc.Value:yyyy-MM-dd} to {ToDateUtc.Value:yyyy-MM-dd}");
        }
        else if (FromDateUtc.HasValue)
        {
            parts.Add($"From {FromDateUtc.Value:yyyy-MM-dd}");
        }
        else if (ToDateUtc.HasValue)
        {
            parts.Add($"Until {ToDateUtc.Value:yyyy-MM-dd}");
        }

        return parts.Count > 0 ? string.Join(" • ", parts) : "All photos";
    }
}
