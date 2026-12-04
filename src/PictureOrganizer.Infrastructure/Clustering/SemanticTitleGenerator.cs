using System.Globalization;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Infrastructure.Clustering;

/// <summary>
/// Synthesizes intelligent, descriptive titles and categories for photo clusters
/// using calendar holidays, local AI vision tags, recognized people, and folder names.
/// </summary>
public static class SemanticTitleGenerator
{
    private static readonly HashSet<string> GenericFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dcim", "camera", "pictures", "photos", "downloads", "export", "exports",
        "temp", "tmp", "new folder", "images", "saved", "desktop", "root"
    };

    private static readonly (string Theme, string TitlePrefix, string[] Keywords)[] ThemeKeywords =
    [
        ("Beach", "Beach Trip", ["beach", "ocean", "sea", "sand", "coast", "shore", "seashore", "coastal"]),
        ("Ski", "Ski & Snow Trip", ["snow", "ski", "skiing", "snowboard", "snowboarding", "winter", "ice"]),
        ("Nature", "Hiking & Nature Outing", ["mountain", "mountains", "hiking", "hike", "trail", "forest", "woods", "nature", "summit"]),
        ("Birthday", "Birthday Celebration", ["birthday", "cake", "birthday cake", "balloons", "candle", "candles"]),
        ("Wedding", "Wedding Day", ["wedding", "bride", "groom", "ceremony", "wedding dress"]),
        ("Concert", "Concert & Music Event", ["concert", "stage", "festival", "live music", "band", "performance"]),
        ("Museum", "Museum & Art Visit", ["museum", "art", "gallery", "exhibit", "exhibition", "sculpture", "painting"]),
        ("Zoo", "Zoo & Wildlife Visit", ["zoo", "aquarium", "animals", "wildlife", "safari"]),
        ("Camping", "Camping Trip", ["camping", "campfire", "tent", "campsite"]),
        ("Dining", "Dining & Food Outing", ["food", "restaurant", "dining", "meal", "dinner", "lunch", "cuisine", "dessert"]),
        ("Graduation", "Graduation Day", ["graduation", "diploma", "cap and gown", "commencement"]),
        ("Pets", "Time with Pets", ["dog", "dogs", "cat", "cats", "pet", "pets", "puppy", "kitten"]),
        ("Lake", "Lake & Boating Outing", ["lake", "boat", "boating", "kayak", "canoe"]),
        ("ThemePark", "Theme Park Visit", ["amusement park", "theme park", "roller coaster"]),
    ];

    /// <summary>
    /// Generates a semantic title, category, and subtitle for a cluster of photos.
    /// </summary>
    public static (string Title, string Category, string Subtitle) Generate(
        IReadOnlyList<AlbumClusteringItem> clusterItems,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc)
    {
        ArgumentNullException.ThrowIfNull(clusterItems);

        var startLocal = startUtc.ToLocalTime();
        var endLocal = endUtc.ToLocalTime();
        var dateRangeText = DateTimeEventClusterer.FormatDateRangeTitle(startLocal, endLocal);
        var durationDays = Math.Max(1, (endLocal.Date - startLocal.Date).Days + 1);
        var isMultiDay = durationDays >= 2;
        var monthYearText = startLocal.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        // 1. Calendar Holiday check
        var holiday = CheckHoliday(startLocal, endLocal);
        if (holiday is not null)
        {
            var subtitle = $"{dateRangeText} • {clusterItems.Count} photos";
            return (holiday, "Holiday", subtitle);
        }

        // 2. Folder name heuristic (if >= 50% photos are in a descriptive folder)
        var folderName = DetectDominantFolder(clusterItems);
        if (!string.IsNullOrWhiteSpace(folderName))
        {
            var category = isMultiDay ? "Trip" : "Outing";
            var subtitle = $"{dateRangeText} • {clusterItems.Count} photos";
            var title = isMultiDay && !folderName.Contains("trip", StringComparison.OrdinalIgnoreCase)
                ? $"{folderName} · {monthYearText}"
                : folderName;
            return (title, category, subtitle);
        }

        // 3. AI Vision scene tags check
        var detectedTheme = DetectDominantTheme(clusterItems);
        if (detectedTheme is not null)
        {
            var category = isMultiDay ? "Trip" : "Outing";
            var themeTitle = isMultiDay
                ? $"{detectedTheme.Value.Prefix} · {monthYearText}"
                : $"{detectedTheme.Value.Prefix} · {startLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
            var subtitle = $"{dateRangeText} • {clusterItems.Count} photos";
            return (themeTitle, category, subtitle);
        }

        // 4. Dominant People check
        var peopleText = DetectDominantPeople(clusterItems);
        if (!string.IsNullOrWhiteSpace(peopleText))
        {
            var category = "People";
            var title = isMultiDay
                ? $"Trip with {peopleText} · {monthYearText}"
                : $"Time with {peopleText} · {startLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
            var subtitle = $"{dateRangeText} • {clusterItems.Count} photos";
            return (title, category, subtitle);
        }

        // 5. Default temporal title
        if (isMultiDay)
        {
            return (
                dateRangeText,
                "Trip",
                $"{durationDays} days • {clusterItems.Count} photos");
        }

        return (
            dateRangeText,
            "Outing",
            $"{clusterItems.Count} photos");
    }

    private static string? CheckHoliday(DateTimeOffset start, DateTimeOffset end)
    {
        // Christmas: Dec 24, 25, 26
        if (start.Month == 12 && start.Day >= 23 && end.Month == 12 && end.Day <= 27)
        {
            return $"Christmas {start.Year}";
        }

        // New Year's: Dec 31 – Jan 2
        if ((start.Month == 12 && start.Day >= 30) || (start.Month == 1 && start.Day <= 2))
        {
            var year = start.Month == 12 ? end.Year : start.Year;
            return $"New Year's Celebration {year}";
        }

        // Halloween: Oct 30 – Nov 1
        if ((start.Month == 10 && start.Day >= 30) || (start.Month == 11 && start.Day <= 1))
        {
            return $"Halloween {start.Year}";
        }

        // 4th of July (Independence Day)
        if (start.Month == 7 && start.Day == 4 && end.Day == 4)
        {
            return $"4th of July {start.Year}";
        }

        return null;
    }

    private static (string Theme, string Prefix)? DetectDominantTheme(IReadOnlyList<AlbumClusteringItem> items)
    {
        var tagFrequencies = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            if (item.VisionTags is null)
            {
                continue;
            }

            var seenInItem = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in item.VisionTags)
            {
                if (seenInItem.Add(tag))
                {
                    tagFrequencies[tag] = tagFrequencies.GetValueOrDefault(tag) + 1;
                }
            }
        }

        if (tagFrequencies.Count == 0)
        {
            return null;
        }

        var threshold = Math.Max(2, (int)Math.Ceiling(items.Count * 0.25));

        (string Theme, string Prefix)? bestMatch = null;
        var maxScore = 0;

        foreach (var (theme, prefix, keywords) in ThemeKeywords)
        {
            var score = 0;
            foreach (var kw in keywords)
            {
                if (tagFrequencies.TryGetValue(kw, out var count))
                {
                    score += count;
                }
            }

            if (score >= threshold && score > maxScore)
            {
                maxScore = score;
                bestMatch = (theme, prefix);
            }
        }

        return bestMatch;
    }

    private static string? DetectDominantFolder(IReadOnlyList<AlbumClusteringItem> items)
    {
        var folderCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            var folder = item.FolderName;
            if (string.IsNullOrWhiteSpace(folder))
            {
                if (!string.IsNullOrWhiteSpace(item.Item.DirectoryPath))
                {
                    folder = Path.GetFileName(item.Item.DirectoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }

            if (string.IsNullOrWhiteSpace(folder) || GenericFolderNames.Contains(folder))
            {
                continue;
            }

            // Skip purely numeric folders like "2024" or "100CANON"
            if (int.TryParse(folder, out _) || (folder.Length == 8 && long.TryParse(folder, out _)))
            {
                continue;
            }

            folderCounts[folder] = folderCounts.GetValueOrDefault(folder) + 1;
        }

        if (folderCounts.Count == 0)
        {
            return null;
        }

        var (topFolder, count) = folderCounts.OrderByDescending(kv => kv.Value).First();
        var requiredRatio = items.Count >= 10 ? 0.40 : 0.50;

        return (double)count / items.Count >= requiredRatio ? topFolder : null;
    }

    private static string? DetectDominantPeople(IReadOnlyList<AlbumClusteringItem> items)
    {
        var personCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            if (item.PeopleNames is null)
            {
                continue;
            }

            var seenInItem = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var person in item.PeopleNames)
            {
                if (!string.IsNullOrWhiteSpace(person) && seenInItem.Add(person))
                {
                    personCounts[person] = personCounts.GetValueOrDefault(person) + 1;
                }
            }
        }

        if (personCounts.Count == 0)
        {
            return null;
        }

        var threshold = Math.Max(2, (int)Math.Ceiling(items.Count * 0.35));
        var frequentPeople = personCounts
            .Where(kv => kv.Value >= threshold)
            .OrderByDescending(kv => kv.Value)
            .Take(2)
            .Select(kv => kv.Key)
            .ToList();

        return frequentPeople.Count switch
        {
            1 => frequentPeople[0],
            2 => $"{frequentPeople[0]} & {frequentPeople[1]}",
            _ => null
        };
    }
}
