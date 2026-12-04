using System.IO;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Core.Places;
using PictureOrganizer.Core.Scanning;

namespace PictureOrganizer.Infrastructure.Jobs;

/// <summary>
/// One pass over a library's images: extract metadata, render Grid + Preview
/// thumbnails, persist both. Items whose recorded source stamps still match are skipped,
/// so interrupted runs resume cheaply and reruns are near no-ops. Per-file problems
/// become warnings; the run only fails when the cache directory itself is unusable.
/// Enriches metadata, GPS, favorites, albums, and people from companion sidecars (e.g. Google Photos Takeout).
/// </summary>
public sealed partial class MediaProcessingService(
    IMediaItemRepository mediaItems,
    IMediaMetadataRepository metadataRepository,
    IThumbnailRepository thumbnailRepository,
    IMetadataReader metadataReader,
    IThumbnailGenerator thumbnailGenerator,
    IApplicationPaths paths,
    ILogger<MediaProcessingService> logger,
    IGooglePhotosSidecarReader? sidecarReader = null,
    IAlbumRepository? albumRepository = null,
    IPersonRepository? personRepository = null,
    ITagRepository? tagRepository = null,
    ILibraryRepository? libraryRepository = null,
    IMediaPlaceRepository? placeRepository = null,
    IOfflineReverseGeocoder? geocoder = null) : IMediaProcessingService
{
    /// <summary>Bump when the rendering algorithm changes so new files supersede old ones.</summary>
    private const int AlgorithmVersion = 1;

    /// <summary>Progress reporting interval; with DOP up to 8, a per-item report costs a
    /// dispatcher post plus a queued DB update per file. Throttle like the scanner (ADR 0046).</summary>
    private const int ProgressInterval = 128;

    private static readonly ThumbnailVariant[] Variants = [ThumbnailVariant.Grid, ThumbnailVariant.Preview];

    /// <summary>
    /// Bounded degree of parallelism for CPU/disk-intensive EXIF reading and thumbnail rendering.
    /// Catalog writes remain serialized through a per-run semaphore so SQLite never experiences lock contention.
    /// </summary>
    public int MaxDegreeOfParallelism { get; init; } = Math.Clamp(Environment.ProcessorCount, 2, 8);

    public async Task<MediaProcessingResult> ProcessLibraryAsync(
        long libraryId,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? pauseWait = null)
    {
        IReadOnlyList<MediaItem> allItems;
        try
        {
            allItems = await mediaItems.GetAllForLibraryAsync(libraryId, cancellationToken);
        }
        catch (Exception ex)
        {
            LogLibraryLoadFailed(logger, libraryId, ex);
            return MediaProcessingResult.Failed("The catalog could not be read.");
        }

        IReadOnlyDictionary<long, (long SizeBytes, DateTimeOffset LastWriteTimeUtc)> metadataStamps;
        IReadOnlyDictionary<(long MediaItemId, ThumbnailVariant Variant), (long SizeBytes, DateTimeOffset LastWriteTimeUtc)> thumbnailStamps;
        try
        {
            metadataStamps = await metadataRepository.GetFileStampsForLibraryAsync(libraryId, cancellationToken);
            thumbnailStamps = await thumbnailRepository.GetFileStampsForLibraryAsync(libraryId, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to load pre-existing metadata and thumbnail stamps in batch for library {LibraryId}, falling back to empty cache.", libraryId);
            metadataStamps = new Dictionary<long, (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>();
            thumbnailStamps = new Dictionary<(long MediaItemId, ThumbnailVariant Variant), (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>();
        }

        List<MediaItem> pending = [];
        int upToDate = 0;
        foreach (var item in allItems)
        {
            if (item.Status == MediaItemStatus.Present && ImageFormats.IsProcessable(item.Extension))
            {
                var isMetaCurrent = metadataStamps.TryGetValue(item.Id, out var metaStamp)
                    && metaStamp.SizeBytes == item.FileSizeBytes
                    && metaStamp.LastWriteTimeUtc == item.LastWriteTimeUtc;

                var isGridCurrent = thumbnailStamps.TryGetValue((item.Id, ThumbnailVariant.Grid), out var gridStamp)
                    && gridStamp.SizeBytes == item.FileSizeBytes
                    && gridStamp.LastWriteTimeUtc == item.LastWriteTimeUtc;

                var isPreviewCurrent = thumbnailStamps.TryGetValue((item.Id, ThumbnailVariant.Preview), out var prevStamp)
                    && prevStamp.SizeBytes == item.FileSizeBytes
                    && prevStamp.LastWriteTimeUtc == item.LastWriteTimeUtc;

                if (isMetaCurrent && isGridCurrent && isPreviewCurrent)
                {
                    upToDate++;
                }
                else
                {
                    pending.Add(item);
                }
            }
        }

        int processed = 0;
        int warnings = 0;

        try
        {
            Directory.CreateDirectory(paths.ThumbnailCacheDirectory);
        }
        catch (Exception ex)
        {
            LogCacheUnavailable(logger, paths.ThumbnailCacheDirectory, ex);
            return MediaProcessingResult.Failed($"The thumbnail cache directory is unavailable: {paths.ThumbnailCacheDirectory}");
        }

        using var context = new ProcessingContext { ThumbnailStamps = thumbnailStamps };
        if (libraryRepository is not null)
        {
            try
            {
                var lib = await libraryRepository.FindByIdAsync(libraryId, cancellationToken);
                context.LibraryRootPath = lib?.RootPath;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not load library root path for library {LibraryId}", libraryId);
            }
        }

        if (albumRepository is not null)
        {
            try
            {
                var albums = await albumRepository.GetAllSummariesAsync(cancellationToken);
                foreach (var a in albums)
                {
                    context.AlbumCache[a.Name] = a.Id;
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not pre-load album summaries");
            }
        }

        if (tagRepository is not null)
        {
            try
            {
                var tags = await tagRepository.GetAllAsync(cancellationToken);
                foreach (var t in tags)
                {
                    context.TagCache[t.Name] = t.Id;
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not pre-load tags");
            }
        }

        if (personRepository is not null)
        {
            try
            {
                var persons = await personRepository.GetAllSummariesAsync(cancellationToken);
                foreach (var p in persons)
                {
                    context.PersonCache.Add(p.Name);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not pre-load person summaries");
            }
        }

        var total = upToDate + pending.Count;
        var completedCount = upToDate;
        if (upToDate > 0 && progress is not null)
        {
            progress.Report(new ScanProgress(upToDate, total, $"Resuming: {upToDate:N0} already current, {pending.Count:N0} remaining"));
        }
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, MaxDegreeOfParallelism),
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(pending, parallelOptions, async (item, token) =>
        {
            token.ThrowIfCancellationRequested();

            if (pauseWait is not null)
            {
                await pauseWait(token);
            }

            var (itemSucceeded, itemWarnings) = await ProcessItemAsync(item, context, token);
            if (itemSucceeded)
            {
                Interlocked.Increment(ref processed);
            }

            if (itemWarnings > 0)
            {
                Interlocked.Add(ref warnings, itemWarnings);
            }

            var currentDone = Interlocked.Increment(ref completedCount);
            if (progress is not null && (currentDone % ProgressInterval == 0 || currentDone == total))
            {
                progress.Report(new ScanProgress(
                    currentDone,
                    total,
                    item.DisplayPath));
            }
        });

        LogRunFinished(logger, libraryId, processed, upToDate, warnings);
        return new MediaProcessingResult(
            Succeeded: true,
            ProcessedCount: processed,
            UpToDateCount: upToDate,
            WarningCount: warnings,
            FailureReason: null);
    }

    private async Task<(bool Succeeded, int Warnings)> ProcessItemAsync(
        MediaItem item,
        ProcessingContext context,
        CancellationToken cancellationToken)
    {
        // One consolidated warning per item with any failure, regardless of how many
        // steps failed — keeps run reports predictable.
        var hadFailure = false;
        ImageFacts? facts = null;
        try
        {
            facts = await metadataReader.ReadAsync(item.NormalizedPath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            hadFailure = true;
            LogMetadataFailed(logger, item.NormalizedPath, ex);
            facts = null;
        }

        DateTimeOffset? dateTaken = facts?.DateTakenUtc;
        double? latitude = facts?.GpsLatitude;
        double? longitude = facts?.GpsLongitude;
        GooglePhotosMediaMetadata? sidecar = null;
        string? albumTitle = null;

        if (sidecarReader is not null)
        {
            try
            {
                var sidecarPath = sidecarReader.TryFindSidecarPath(item.NormalizedPath);
                if (!string.IsNullOrEmpty(sidecarPath))
                {
                    sidecar = sidecarReader.ReadSidecar(sidecarPath);
                    if (sidecar is not null)
                    {
                        if (dateTaken is null && sidecar.PhotoTakenTimeUtc.HasValue)
                        {
                            dateTaken = sidecar.PhotoTakenTimeUtc.Value;
                        }

                        if (latitude is null && sidecar.GpsLatitude.HasValue)
                        {
                            latitude = sidecar.GpsLatitude;
                            longitude = sidecar.GpsLongitude;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Error processing sidecar for {Path}", item.NormalizedPath);
            }

            if (albumRepository is not null && !string.IsNullOrEmpty(item.DirectoryPath))
            {
                try
                {
                    var albumMeta = sidecarReader.ReadAlbumMetadata(item.DirectoryPath);
                    albumTitle = albumMeta?.Title;
                    if (string.IsNullOrWhiteSpace(albumTitle))
                    {
                        albumTitle = FolderAlbumResolver.ResolveAlbumTitle(item.DirectoryPath, context.LibraryRootPath);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Error processing album metadata for {Path}", item.DirectoryPath);
                }
            }
        }

        if (dateTaken is null)
        {
            dateTaken = FilenameDateParser.TryParse(item.FileName);
        }

        // Dimensions come from whichever variant renders first; they describe the same pixels.
        GeneratedThumbnail? anyRender = null;
        var renderedVariants = new List<(ThumbnailVariant Variant, GeneratedThumbnail Rendered)>(Variants.Length);

        foreach (var variant in Variants)
        {
            bool isCurrent;
            if (context.ThumbnailStamps.TryGetValue((item.Id, variant), out var existingStamp))
            {
                isCurrent = existingStamp.SizeBytes == item.FileSizeBytes && existingStamp.LastWriteTimeUtc == item.LastWriteTimeUtc;
            }
            else
            {
                await context.CatalogLock.WaitAsync(cancellationToken);
                try
                {
                    isCurrent = await IsThumbnailCurrentAsync(item, variant, cancellationToken);
                }
                finally
                {
                    context.CatalogLock.Release();
                }
            }

            if (isCurrent)
            {
                continue;
            }

            GeneratedThumbnail? rendered = null;
            try
            {
                rendered = await thumbnailGenerator.GenerateAsync(
                    item.NormalizedPath,
                    DestinationPathFor(item, variant),
                    (int)variant,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogRenderFailed(logger, item.NormalizedPath, ex);
                rendered = null;
            }

            if (rendered is null)
            {
                hadFailure = true;
                continue;
            }

            anyRender ??= rendered;
            renderedVariants.Add((variant, rendered));
        }

        await context.CatalogLock.WaitAsync(cancellationToken);
        try
        {
            if (sidecar is not null)
            {
                if (sidecar.IsFavorite)
                {
                    try
                    {
                        await mediaItems.SetFavoriteAsync(item.Id, true, cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        logger.LogDebug(ex, "Could not set favorite from sidecar for item {ItemId}", item.Id);
                    }
                }

                if (sidecar.People.Count > 0)
                {
                    await ProcessSidecarPeopleAsync(item.Id, sidecar.People, context, cancellationToken);
                }
            }

            if (!string.IsNullOrWhiteSpace(albumTitle))
            {
                await ProcessAlbumMembershipAsync(item.Id, albumTitle, context, cancellationToken);
            }

            foreach (var (variant, rendered) in renderedVariants)
            {
                await thumbnailRepository.UpsertAsync(
                    new Thumbnail(
                        item.Id,
                        variant,
                        RelativePathFor(item, variant),
                        "JPEG",
                        rendered.WidthPx,
                        rendered.HeightPx,
                        item.FileSizeBytes,
                        item.LastWriteTimeUtc,
                        DateTimeOffset.UtcNow),
                    cancellationToken);
            }

            if (facts is null && anyRender is null && dateTaken is null)
            {
                // Nothing usable came out of this file.
                return (false, 1);
            }

            var dimensions = anyRender;
            await metadataRepository.UpsertAsync(
                new MediaMetadata(
                    item.Id,
                    item.FileSizeBytes,
                    item.LastWriteTimeUtc,
                    facts?.CameraMake,
                    facts?.CameraModel,
                    dateTaken ?? item.LastWriteTimeUtc,
                    dimensions?.SourceWidthPx,
                    dimensions?.SourceHeightPx,
                    facts?.Orientation ?? 1,
                    latitude,
                    longitude,
                    facts?.DurationSeconds),
                cancellationToken);

            if (latitude.HasValue && longitude.HasValue && placeRepository is not null && geocoder is not null)
            {
                var place = geocoder.FindNearestPlace(latitude.Value, longitude.Value);
                if (place is not null)
                {
                    await placeRepository.UpsertAsync(new MediaPlace(
                        item.Id,
                        place.CountryCode,
                        place.CountryName,
                        place.AdminRegion,
                        place.CityName,
                        latitude.Value,
                        longitude.Value), cancellationToken);
                }
            }
        }
        finally
        {
            context.CatalogLock.Release();
        }

        return (true, hadFailure ? 1 : 0);
    }

    private async Task ProcessSidecarPeopleAsync(
        long mediaItemId,
        IReadOnlyList<string> people,
        ProcessingContext context,
        CancellationToken cancellationToken)
    {
        foreach (var personName in people)
        {
            if (string.IsNullOrWhiteSpace(personName))
            {
                continue;
            }

            var trimmedName = personName.Trim();

            // 1. Ensure person is registered in IPersonRepository if available
            if (personRepository is not null && context.PersonCache.Add(trimmedName))
            {
                try
                {
                    await personRepository.CreateAsync(trimmedName, cancellationToken);
                }
                catch (DuplicateEntityException)
                {
                    // Person already exists in DB
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Failed to register person '{Name}'", trimmedName);
                }
            }

            // 2. Ensure tag exists and assign to media item
            if (tagRepository is not null)
            {
                if (!context.TagCache.TryGetValue(trimmedName, out var tagId))
                {
                    try
                    {
                        var createdTag = await tagRepository.CreateAsync(trimmedName, cancellationToken);
                        tagId = createdTag.Id;
                        context.TagCache[trimmedName] = tagId;
                    }
                    catch (DuplicateEntityException)
                    {
                        var existingTag = await tagRepository.FindByNameAsync(trimmedName, cancellationToken);
                        if (existingTag is not null)
                        {
                            tagId = existingTag.Id;
                            context.TagCache[trimmedName] = tagId;
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogDebug(ex, "Failed to create tag for person '{Name}'", trimmedName);
                    }
                }

                if (tagId > 0)
                {
                    try
                    {
                        await tagRepository.AssignToMediaItemAsync(mediaItemId, tagId, cancellationToken);
                    }
                    catch (DuplicateEntityException)
                    {
                        // Already assigned
                    }
                    catch (Exception ex)
                    {
                        logger.LogDebug(ex, "Failed to assign tag {TagId} to item {ItemId}", tagId, mediaItemId);
                    }
                }
            }
        }
    }

    private async Task ProcessAlbumMembershipAsync(
        long mediaItemId,
        string albumTitle,
        ProcessingContext context,
        CancellationToken cancellationToken)
    {
        if (albumRepository is null || string.IsNullOrWhiteSpace(albumTitle))
        {
            return;
        }

        var trimmedTitle = albumTitle.Trim();
        if (!context.AlbumCache.TryGetValue(trimmedTitle, out var albumId))
        {
            try
            {
                var createdAlbum = await albumRepository.CreateAsync(trimmedTitle, cancellationToken);
                albumId = createdAlbum.Id;
                context.AlbumCache[trimmedTitle] = albumId;
            }
            catch (DuplicateEntityException)
            {
                var existingAlbum = await albumRepository.FindByNameAsync(trimmedTitle, cancellationToken);
                if (existingAlbum is not null)
                {
                    albumId = existingAlbum.Id;
                    context.AlbumCache[trimmedTitle] = albumId;
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Failed to create album '{AlbumTitle}'", trimmedTitle);
            }
        }

        if (albumId > 0)
        {
            try
            {
                await albumRepository.AddItemAsync(albumId, mediaItemId, cancellationToken);
            }
            catch (DuplicateEntityException)
            {
                // Item already in album
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Failed to add item {ItemId} to album {AlbumId}", mediaItemId, albumId);
            }
        }
    }

    private sealed class ProcessingContext : IDisposable
    {
        public SemaphoreSlim CatalogLock { get; } = new(1, 1);
        public string? LibraryRootPath { get; set; }
        public IReadOnlyDictionary<(long MediaItemId, ThumbnailVariant Variant), (long SizeBytes, DateTimeOffset LastWriteTimeUtc)> ThumbnailStamps { get; init; } =
            new Dictionary<(long MediaItemId, ThumbnailVariant Variant), (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>();
        public Dictionary<string, long> AlbumCache { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, long> TagCache { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> PersonCache { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Dispose() => CatalogLock.Dispose();
    }

    private async Task<bool> IsCurrentAsync(MediaItem item, CancellationToken cancellationToken)
    {
        var metadata = await metadataRepository.FindForItemAsync(item.Id, cancellationToken);
        if (!MatchesSource(metadata?.SourceFileSizeBytes, metadata?.SourceLastWriteTimeUtc, item))
        {
            return false;
        }

        foreach (var variant in Variants)
        {
            if (!await IsThumbnailCurrentAsync(item, variant, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<bool> IsThumbnailCurrentAsync(
        MediaItem item,
        ThumbnailVariant variant,
        CancellationToken cancellationToken)
    {
        var existing = await thumbnailRepository.FindForItemAsync(item.Id, variant, cancellationToken);
        return MatchesSource(existing?.SourceFileSizeBytes, existing?.SourceLastWriteTimeUtc, item);
    }

    private static bool MatchesSource(long? sizeBytes, DateTimeOffset? lastWriteTimeUtc, MediaItem item) =>
        sizeBytes == item.FileSizeBytes && lastWriteTimeUtc == item.LastWriteTimeUtc;

    internal static string RelativePathFor(MediaItem item, ThumbnailVariant variant) =>
        $"{item.Id % 100:d2}/{item.Id}-v{AlgorithmVersion}-{variant.ToString().ToLowerInvariant()}.jpg";

    private string DestinationPathFor(MediaItem item, ThumbnailVariant variant) =>
        Path.Combine(paths.ThumbnailCacheDirectory, RelativePathFor(item, variant));

    [LoggerMessage(EventId = 1, Level = LogLevel.Error,
        Message = "Reading catalog items for library {LibraryId} failed.")]
    private static partial void LogLibraryLoadFailed(ILogger logger, long libraryId, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error,
        Message = "Thumbnail cache directory '{Directory}' could not be created.")]
    private static partial void LogCacheUnavailable(ILogger logger, string directory, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning,
        Message = "Metadata extraction failed for '{FilePath}'.")]
    private static partial void LogMetadataFailed(ILogger logger, string filePath, Exception exception);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning,
        Message = "Thumbnail rendering failed for '{FilePath}'.")]
    private static partial void LogRenderFailed(ILogger logger, string filePath, Exception exception);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information,
        Message = "Media processing finished for library {LibraryId}: {Processed} processed, {UpToDate} current, {Warnings} warning(s).")]
    private static partial void LogRunFinished(ILogger logger, long libraryId, int processed, int upToDate, int warnings);
}
