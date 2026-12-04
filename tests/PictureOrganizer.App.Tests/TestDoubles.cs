using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Core.Scanning;
using System.IO;

namespace PictureOrganizer.App.Tests;

/// <summary>Shared in-memory fakes for ViewModels backed by the persistent job system.</summary>
public sealed class FakeScanJobService : IScanJobService
{
    private long _nextId = 1;

    public List<long> EnqueuedLibraryIds { get; } = [];

    public List<long> EnqueuedThumbnailLibraryIds { get; } = [];

    public List<long> CancelledJobIds { get; } = [];

    public int StartCalls { get; private set; }

    public int StopCalls { get; private set; }

    public bool FailEnqueue { get; set; }

    public event EventHandler<BackgroundJob>? JobUpdated;

    public event EventHandler<ScanProgress>? ScanProgressChanged;

    public Task StartAsync()
    {
        StartCalls++;
        return Task.CompletedTask;
    }

    public Task<BackgroundJob> EnqueueScanAsync(long libraryId)
    {
        if (FailEnqueue)
        {
            throw new InvalidOperationException("queue unavailable");
        }

        EnqueuedLibraryIds.Add(libraryId);
        var job = MakeJob(libraryId, BackgroundJobStatus.Queued, id: _nextId++);
        JobUpdated?.Invoke(this, job);
        return Task.FromResult(job);
    }

    public List<long> EnqueuedOcrLibraryIds { get; } = [];

    public List<long> EnqueuedVisionLibraryIds { get; } = [];

    public Task<BackgroundJob> EnqueueThumbnailGenerationAsync(long libraryId)
    {
        if (FailEnqueue)
        {
            throw new InvalidOperationException("queue unavailable");
        }

        EnqueuedThumbnailLibraryIds.Add(libraryId);
        var job = MakeJob(libraryId, BackgroundJobStatus.Queued, id: _nextId++, kind: BackgroundJobKind.Thumbnails);
        JobUpdated?.Invoke(this, job);
        return Task.FromResult(job);
    }

    public Task<BackgroundJob> EnqueueOcrAsync(long libraryId)
    {
        if (FailEnqueue)
        {
            throw new InvalidOperationException("queue unavailable");
        }

        EnqueuedOcrLibraryIds.Add(libraryId);
        var job = MakeJob(libraryId, BackgroundJobStatus.Queued, id: _nextId++, kind: BackgroundJobKind.Ocr);
        JobUpdated?.Invoke(this, job);
        return Task.FromResult(job);
    }

    public Task<BackgroundJob> EnqueueVisionTaggingAsync(long libraryId)
    {
        if (FailEnqueue)
        {
            throw new InvalidOperationException("queue unavailable");
        }

        EnqueuedVisionLibraryIds.Add(libraryId);
        var job = MakeJob(libraryId, BackgroundJobStatus.Queued, id: _nextId++, kind: BackgroundJobKind.Vision);
        JobUpdated?.Invoke(this, job);
        return Task.FromResult(job);
    }

    public HashSet<long> PausedJobIds { get; } = [];

    public event EventHandler<long>? JobPausedStateChanged;

    public Task CancelAsync(long jobId)
    {
        CancelledJobIds.Add(jobId);
        return Task.CompletedTask;
    }

    public Task PauseAsync(long jobId)
    {
        PausedJobIds.Add(jobId);
        JobPausedStateChanged?.Invoke(this, jobId);
        return Task.CompletedTask;
    }

    public Task ResumeAsync(long jobId)
    {
        PausedJobIds.Remove(jobId);
        JobPausedStateChanged?.Invoke(this, jobId);
        return Task.CompletedTask;
    }

    public bool IsJobPaused(long jobId) => PausedJobIds.Contains(jobId);

    public List<long> RetriedJobIds { get; } = [];

    public List<long> InterruptedJobIdsToResume { get; } = [];

    public Task<BackgroundJob> RetryAsync(long jobId, CancellationToken cancellationToken = default)
    {
        RetriedJobIds.Add(jobId);
        var job = MakeJob(1, BackgroundJobStatus.Queued, jobId);
        JobUpdated?.Invoke(this, job);
        return Task.FromResult(job);
    }

    public async Task<IReadOnlyList<BackgroundJob>> ResumeInterruptedJobsAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<BackgroundJob>();
        foreach (var id in InterruptedJobIdsToResume)
        {
            list.Add(await RetryAsync(id, cancellationToken));
        }
        return list;
    }

    public Task StopAsync()
    {
        StopCalls++;
        return Task.CompletedTask;
    }

    public void RaiseJobUpdated(BackgroundJob job) => JobUpdated?.Invoke(this, job);

    public void RaiseScanProgress(int processed, int total) =>
        ScanProgressChanged?.Invoke(this, new ScanProgress(processed, total, @"C:\anywhere\file.jpg"));

    public void RaiseJobPausedStateChanged(long jobId) =>
        JobPausedStateChanged?.Invoke(this, jobId);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static BackgroundJob MakeJob(
        long libraryId,
        BackgroundJobStatus status,
        long id,
        string? error = null,
        int processed = 0,
        int total = 0,
        BackgroundJobKind kind = BackgroundJobKind.Scan) => new(
        Id: id,
        LibraryId: libraryId,
        Kind: kind,
        Status: status,
        QueuedAtUtc: new DateTimeOffset(2026, 8, 24, 12, 0, 0, TimeSpan.Zero),
        StartedAtUtc: status == BackgroundJobStatus.Queued ? null : DateTimeOffset.UtcNow,
        FinishedAtUtc: status is BackgroundJobStatus.Queued or BackgroundJobStatus.Running ? null : DateTimeOffset.UtcNow,
        FilesProcessed: processed,
        FilesTotal: total,
        ScanGenerationId: null,
        LastError: error);
}

/// <summary>In-memory ILibraryRepository mirroring unique-root semantics.</summary>
public sealed class InMemoryLibraryRepository : ILibraryRepository
{
    private readonly Dictionary<string, Library> _byPath = new(StringComparer.OrdinalIgnoreCase);

    public Task<Library> CreateAsync(Library library, CancellationToken cancellationToken = default)
    {
        if (_byPath.ContainsKey(library.NormalizedRootPath))
        {
            throw new DuplicateEntityException("duplicate");
        }

        var created = library with { Id = _byPath.Count + 1 };
        _byPath[created.NormalizedRootPath] = created;
        return Task.FromResult(created);
    }

    public Task<Library?> FindByIdAsync(long id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_byPath.Values.FirstOrDefault(item => item.Id == id));

    public Task<Library?> FindByNormalizedRootPathAsync(string normalizedRootPath, CancellationToken cancellationToken = default) =>
        Task.FromResult(_byPath.GetValueOrDefault(CatalogPaths.Normalize(normalizedRootPath)));

    public Task<IReadOnlyList<Library>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Library>>([.. _byPath.Values.OrderBy(item => item.Name)]);

    public Task DeleteAsync(long libraryId, CancellationToken cancellationToken = default)
    {
        var key = _byPath.FirstOrDefault(kvp => kvp.Value.Id == libraryId).Key;
        if (key is not null)
        {
            _byPath.Remove(key);
        }

        return Task.CompletedTask;
    }

    public Task UpdateRootPathAsync(long libraryId, string newRootPath, CancellationToken cancellationToken = default)
    {
        var existing = _byPath.Values.FirstOrDefault(item => item.Id == libraryId)
            ?? throw new InvalidOperationException($"Library {libraryId} not found");

        var normalized = CatalogPaths.Normalize(newRootPath);
        if (_byPath.TryGetValue(normalized, out var duplicate) && duplicate.Id != libraryId)
        {
            throw new DuplicateEntityException("duplicate");
        }

        _byPath.Remove(existing.NormalizedRootPath);
        var updated = existing with { RootPath = newRootPath, NormalizedRootPath = normalized };
        _byPath[normalized] = updated;
        return Task.CompletedTask;
    }
}

/// <summary>In-memory IMediaItemRepository.</summary>
public sealed class InMemoryMediaItemRepository : IMediaItemRepository
{
    private readonly Dictionary<long, MediaItem> _items = [];

    private long _nextId = 1;

    /// <summary>Raised after any persisted attribute mutation so cooperating fakes stay consistent.</summary>
    public event Action<MediaItem>? ItemMutated;

    private void Mutated(MediaItem item)
    {
        ItemMutated?.Invoke(item);
    }

    public Task<MediaItem> AddAsync(MediaItem item, CancellationToken cancellationToken = default)
    {
        var created = item with { Id = _nextId++ };
        _items[created.Id] = created;
        return Task.FromResult(created);
    }

    public Task AddRangeAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken = default)
    {
        foreach (var item in items)
        {
            var created = item with { Id = _nextId++ };
            _items[created.Id] = created;
        }

        return Task.CompletedTask;
    }

    public Task<MediaItem?> FindByIdAsync(long id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_items.GetValueOrDefault(id));

    public Task<MediaItem?> FindByNormalizedPathAsync(long libraryId, string normalizedPath, CancellationToken cancellationToken = default)
    {
        var wanted = CatalogPaths.Normalize(normalizedPath);
        return Task.FromResult(_items.Values.FirstOrDefault(
            item => item.LibraryId == libraryId
                && string.Equals(item.NormalizedPath, wanted, StringComparison.OrdinalIgnoreCase)));
    }

    public Task<int> CountForLibraryAsync(long libraryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_items.Values.Count(item => item.LibraryId == libraryId && item.Status == MediaItemStatus.Present));

    public Task SetStatusAsync(long id, MediaItemStatus status, CancellationToken cancellationToken = default)
    {
        if (!_items.TryGetValue(id, out var item))
        {
            throw new InvalidOperationException($"Missing id {id}");
        }

        _items[id] = item with { Status = status };
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MediaItem>> GetAllForLibraryAsync(long libraryId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MediaItem>>([.. _items.Values.Where(item => item.LibraryId == libraryId)]);

    public Task RecordObservationAsync(
        long id,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        MediaItemStatus status,
        CancellationToken cancellationToken = default)
    {
        if (!_items.TryGetValue(id, out var item))
        {
            throw new InvalidOperationException($"Missing id {id}");
        }

        _items[id] = item with { FileSizeBytes = fileSizeBytes, LastWriteTimeUtc = lastWriteTimeUtc, Status = status };
        return Task.CompletedTask;
    }

    public async Task RecordObservationsAsync(IReadOnlyList<MediaObservation> observations, CancellationToken cancellationToken = default)
    {
        foreach (var observation in observations)
        {
            await RecordObservationAsync(
                observation.MediaItemId,
                observation.FileSizeBytes,
                observation.LastWriteTimeUtc,
                observation.Status,
                cancellationToken);
        }
    }

    public async Task SetStatusesAsync(IReadOnlyList<long> ids, MediaItemStatus status, CancellationToken cancellationToken = default)
    {
        foreach (var id in ids)
        {
            await SetStatusAsync(id, status, cancellationToken);
        }
    }

    public Task SetFavoriteAsync(long id, bool isFavorite, CancellationToken cancellationToken = default)
    {
        if (!_items.TryGetValue(id, out var item))
        {
            throw new InvalidOperationException($"Missing id {id}");
        }

        var updated = item with { IsFavorite = isFavorite };
        _items[id] = updated;
        Mutated(updated);
        return Task.CompletedTask;
    }

    public Task SetRatingAsync(long id, int? rating, CancellationToken cancellationToken = default)
    {
        if (rating is < 1 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(rating), rating, "Rating must be between 1 and 5, or null.");
        }

        if (!_items.TryGetValue(id, out var item))
        {
            throw new InvalidOperationException($"Missing id {id}");
        }

        var updated = item with { Rating = rating };
        _items[id] = updated;
        Mutated(updated);
        return Task.CompletedTask;
    }

    /// <summary>Optional gate awaited before a bulk favorite update; lets tests hold a batch open.</summary>
    public Func<CancellationToken, Task>? BeforeSetFavoritesAsync { get; set; }

    public async Task<BulkWriteResult> SetFavoritesAsync(IReadOnlyList<long> ids, bool isFavorite, CancellationToken cancellationToken = default)
    {
        if (BeforeSetFavoritesAsync is not null)
        {
            await BeforeSetFavoritesAsync(cancellationToken);
        }

        var changed = new List<long>(ids.Count);
        var skipped = new List<long>();
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_items.TryGetValue(id, out var item))
            {
                var updated = item with { IsFavorite = isFavorite };
                _items[id] = updated;
                Mutated(updated);
                changed.Add(id);
            }
            else
            {
                skipped.Add(id);
            }
        }

        return new BulkWriteResult(changed, skipped);
    }

    public Task<BulkWriteResult> SetRatingsAsync(IReadOnlyList<long> ids, int? rating, CancellationToken cancellationToken = default)
    {
        if (rating is < 1 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(rating), rating, "Rating must be between 1 and 5, or null.");
        }

        var changed = new List<long>(ids.Count);
        var skipped = new List<long>();
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_items.TryGetValue(id, out var item))
            {
                var updated = item with { Rating = rating };
                _items[id] = updated;
                Mutated(updated);
                changed.Add(id);
            }
            else
            {
                skipped.Add(id);
            }
        }

        return Task.FromResult(new BulkWriteResult(changed, skipped));
    }
}
/// <summary>In-memory IMediaItemRepository.</summary>
public sealed class InMemoryBackgroundJobRepository : IBackgroundJobRepository
{
    private readonly Dictionary<long, BackgroundJob> _jobs = [];
    private long _nextId = 1;

    public Task<BackgroundJob> AddAsync(BackgroundJob job, CancellationToken cancellationToken = default)
    {
        // Honor pre-set ids (fixture seeding); assign otherwise, like the database would.
        var created = job.Id > 0 ? job : job with { Id = _nextId++ };
        if (_nextId <= created.Id)
        {
            _nextId = created.Id + 1;
        }

        _jobs[created.Id] = created;
        return Task.FromResult(created);
    }

    public Task<BackgroundJob?> FindByIdAsync(long id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_jobs.GetValueOrDefault(id));

    public Task<IReadOnlyList<BackgroundJob>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<BackgroundJob> result = [.. _jobs.Values
            .OrderByDescending(job => job.QueuedAtUtc)
            .ThenByDescending(job => job.Id)
            .Take(limit)];
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<BackgroundJob>> GetByStatusAsync(BackgroundJobStatus status, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<BackgroundJob> result = [.. _jobs.Values.Where(job => job.Status == status)];
        return Task.FromResult(result);
    }

    public Task MarkStartedAsync(long id, DateTimeOffset startedAtUtc, CancellationToken cancellationToken = default) =>
        Mutate(id, job => job with { Status = BackgroundJobStatus.Running, StartedAtUtc = startedAtUtc });

    public Task SetProgressAsync(long id, int filesProcessed, int filesTotal, CancellationToken cancellationToken = default) =>
        Mutate(id, job => job with { FilesProcessed = filesProcessed, FilesTotal = filesTotal });

    public Task MarkFinishedAsync(
        long id,
        BackgroundJobStatus terminalStatus,
        DateTimeOffset finishedAtUtc,
        long? scanGenerationId = null,
        string? lastError = null,
        CancellationToken cancellationToken = default) =>
        Mutate(id, job => job with
        {
            Status = terminalStatus,
            FinishedAtUtc = finishedAtUtc,
            ScanGenerationId = scanGenerationId ?? job.ScanGenerationId,
            LastError = lastError ?? job.LastError,
        });

    public Task RequeueAsync(long id, CancellationToken cancellationToken = default) =>
        Mutate(id, job => job with
        {
            Status = BackgroundJobStatus.Queued,
            StartedAtUtc = null,
            FinishedAtUtc = null,
            LastError = null,
        });

    /// <summary>Dangerous helper for recovery tests: inserts a row in any state.</summary>
    public void Seed(BackgroundJob job) => _jobs[job.Id] = job;
    private Task Mutate(long id, Func<BackgroundJob, BackgroundJob> transform)
    {
        if (!_jobs.TryGetValue(id, out var current))
        {
            throw new InvalidOperationException($"Missing job {id}");
        }

        _jobs[id] = transform(current);
        return Task.CompletedTask;
    }
}

/// <summary>Deterministic IApplicationPaths rooted at a fixed fake location.</summary>
public sealed class FakeApplicationPaths : IApplicationPaths
{
    public string RootDirectory => @"C:\po-fake";

    public string DevelopmentDirectory => RootDirectory;

    public string DataDirectory => Path.Combine(RootDirectory, "data");

    public string CatalogDatabasePath => Path.Combine(RootDirectory, "catalog.db");

    public string CacheDirectory => Path.Combine(RootDirectory, "cache");

    public string ThumbnailCacheDirectory => Path.Combine(CacheDirectory, "thumbnails");

    public string LogsDirectory => Path.Combine(RootDirectory, "logs");

    public string ModelsDirectory => Path.Combine(RootDirectory, "models");

    public string BackupsDirectory => Path.Combine(RootDirectory, "backups");

    public string ExportsDirectory => Path.Combine(RootDirectory, "exports");
}

/// <summary>
/// In-memory IGalleryQuery serving pre-seeded entries in insertion order,
/// sliced exactly like SQL LIMIT/OFFSET would.
/// </summary>
public sealed class FakeGalleryQuery : IGalleryQuery
{
    private readonly Dictionary<long, List<GalleryEntry>> _byLibrary = [];

    private readonly Dictionary<long, GalleryEntry> _details = [];

    private readonly Dictionary<long, List<GalleryEntry>> _byAlbum = [];

    private readonly Dictionary<long, List<GalleryEntry>> _byPerson = [];

    public int PageRequests { get; private set; }

    public void Seed(long libraryId, params GalleryEntry[] entries)
    {
        if (!_byLibrary.TryGetValue(libraryId, out var list))
        {
            list = [];
            _byLibrary[libraryId] = list;
        }

        list.AddRange(entries);
        foreach (var entry in entries)
        {
            _details[entry.MediaItemId] = entry;
        }
    }

    public void SeedAlbum(long albumId, params GalleryEntry[] entries)
    {
        if (!_byAlbum.TryGetValue(albumId, out var list))
        {
            list = [];
            _byAlbum[albumId] = list;
        }

        list.AddRange(entries);
    }

    public void SeedPerson(long personId, params GalleryEntry[] entries)
    {
        if (!_byPerson.TryGetValue(personId, out var list))
        {
            list = [];
            _byPerson[personId] = list;
        }

        list.AddRange(entries);
    }

    public Task<GalleryPageResult> QueryPageAsync(
        long libraryId,
        GalleryPageRequest request,
        CancellationToken cancellationToken = default)
    {
        PageRequests++;
        var all = _byLibrary.GetValueOrDefault(libraryId) ?? [];
        var slice = all.Skip(request.Offset).Take(request.Limit).ToList();
        return Task.FromResult(new GalleryPageResult(slice, all.Count, request.Offset + slice.Count < all.Count));
    }

    public Task<GalleryPageResult> QueryAlbumPageAsync(
        long albumId,
        GalleryPageRequest request,
        CancellationToken cancellationToken = default)
    {
        PageRequests++;
        var all = _byAlbum.GetValueOrDefault(albumId) ?? [];
        var slice = all.Skip(request.Offset).Take(request.Limit).ToList();
        return Task.FromResult(new GalleryPageResult(slice, all.Count, request.Offset + slice.Count < all.Count));
    }

    public Task<GalleryPageResult> QueryPersonPageAsync(
        long personId,
        GalleryPageRequest request,
        CancellationToken cancellationToken = default)
    {
        PageRequests++;
        var all = _byPerson.GetValueOrDefault(personId) ?? [];
        var slice = all.Skip(request.Offset).Take(request.Limit).ToList();
        return Task.FromResult(new GalleryPageResult(slice, all.Count, request.Offset + slice.Count < all.Count));
    }

    /// <summary>Optional hook awaited on every detail read; lets tests cancel mid-refresh.</summary>
    public Func<long, Task>? BeforeFindDetailAsync { get; set; }

    public async Task<GalleryEntry?> FindDetailAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        if (BeforeFindDetailAsync is not null)
        {
            await BeforeFindDetailAsync(mediaItemId);
        }

        return _details.GetValueOrDefault(mediaItemId);
    }

    /// <summary>
    /// Keeps projections in sync when a cooperating fake persists attribute changes,
    /// mirroring how both views read the same database row in production.
    /// </summary>
    public void ObserveItemMutation(MediaItem item)
    {
        if (!_details.TryGetValue(item.Id, out var entry))
        {
            return;
        }

        var updated = entry with { IsFavorite = item.IsFavorite, Rating = item.Rating };
        _details[item.Id] = updated;
        ReplaceIn(_byLibrary, updated);
        ReplaceIn(_byAlbum, updated);
    }

    private static void ReplaceIn(Dictionary<long, List<GalleryEntry>> map, GalleryEntry updated)
    {
        foreach (var list in map.Values)
        {
            var index = list.FindIndex(candidate => candidate.MediaItemId == updated.MediaItemId);
            if (index >= 0)
            {
                list[index] = updated;
            }
        }
    }

    /// <summary>Drops an album membership so later pages reflect the removal.</summary>
    public void RemoveAlbumItem(long albumId, long mediaItemId)
    {
        if (_byAlbum.TryGetValue(albumId, out var list))
        {
            list.RemoveAll(candidate => candidate.MediaItemId == mediaItemId);
        }
    }
}

/// <summary>In-memory ITagRepository.</summary>
public sealed class InMemoryTagRepository : ITagRepository
{
    private readonly Dictionary<long, Tag> _tags = [];
    private readonly Dictionary<long, HashSet<long>> _byItem = [];

    private long _nextTagId = 1;

    public Task<IReadOnlyList<Tag>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Tag>>([.. _tags.Values.OrderBy(tag => tag.Name)]);

    public Task<Tag> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        if (_tags.Values.Any(tag => string.Equals(tag.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DuplicateEntityException($"A tag named '{trimmed}' already exists.");
        }

        var created = new Tag(_nextTagId++, trimmed, DateTimeOffset.UtcNow);
        _tags[created.Id] = created;
        return Task.FromResult(created);
    }

    public Task<Tag?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        var tag = _tags.Values.FirstOrDefault(t => string.Equals(t.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(tag);
    }

    public Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        if (!_tags.Remove(id))
        {
            throw new InvalidOperationException($"Tag {id} does not exist.");
        }

        foreach (var assignments in _byItem.Values)
        {
            assignments.Remove(id);
        }

        return Task.CompletedTask;
    }

    public Task AssignToMediaItemAsync(long mediaItemId, long tagId, CancellationToken cancellationToken = default)
    {
        if (!_tags.ContainsKey(tagId))
        {
            throw new InvalidOperationException("Unknown tag.");
        }

        if (!_byItem.TryGetValue(mediaItemId, out var set))
        {
            set = [];
            _byItem[mediaItemId] = set;
        }

        if (!set.Add(tagId))
        {
            throw new DuplicateEntityException("Already assigned.");
        }

        return Task.CompletedTask;
    }

    public Task<BulkWriteResult> AssignToMediaItemsAsync(IReadOnlyList<long> mediaItemIds, long tagId, CancellationToken cancellationToken = default)
    {
        if (!_tags.ContainsKey(tagId))
        {
            throw new InvalidOperationException("Unknown tag.");
        }

        var changed = new List<long>(mediaItemIds.Count);
        var skipped = new List<long>();
        foreach (var id in mediaItemIds)
        {
            if (!_byItem.TryGetValue(id, out var set))
            {
                set = [];
                _byItem[id] = set;
            }

            (set.Add(tagId) ? changed : skipped).Add(id);
        }

        return Task.FromResult(new BulkWriteResult(changed, skipped));
    }

    public Task RemoveFromMediaItemAsync(long mediaItemId, long tagId, CancellationToken cancellationToken = default)
    {
        if (!_byItem.TryGetValue(mediaItemId, out var set) || !set.Remove(tagId))
        {
            throw new InvalidOperationException("Not assigned.");
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Tag>> GetForMediaItemAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        var assigned = _byItem.GetValueOrDefault(mediaItemId)?
            .Select(id => _tags[id])
            .OrderBy(tag => tag.Name)
            .ToList() ?? [];
        return Task.FromResult<IReadOnlyList<Tag>>(assigned);
    }
}

/// <summary>In-memory IAlbumRepository.</summary>
public sealed class InMemoryAlbumRepository : IAlbumRepository
{
    private readonly Dictionary<long, Album> _albums = [];
    private readonly Dictionary<long, List<(long ItemId, DateTimeOffset Added)>> _members = [];

    private long _nextAlbumId = 1;

    public int AddItemCalls { get; private set; }

    /// <summary>Raised on membership removal so cooperating fakes stay consistent.</summary>
    public event Action<long, long>? ItemRemoved;

    public Task<IReadOnlyList<AlbumSummary>> GetAllSummariesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<AlbumSummary> summaries = [.. _albums.Values
            .OrderBy(album => album.Name, StringComparer.OrdinalIgnoreCase)
            .Select(album => new AlbumSummary(
                album.Id,
                album.Name,
                _members.GetValueOrDefault(album.Id)?.Count ?? 0,
                album.IsSmart,
                album.CriteriaJson))];
        return Task.FromResult(summaries);
    }

    public Task<Album?> FindByIdAsync(long id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_albums.GetValueOrDefault(id));

    public Task<Album?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        var album = _albums.Values.FirstOrDefault(a => string.Equals(a.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(album);
    }

    public Task<Album> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        if (_albums.Values.Any(album => string.Equals(album.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DuplicateEntityException($"An album named '{trimmed}' already exists.");
        }

        var created = new Album(_nextAlbumId++, trimmed, DateTimeOffset.UtcNow);
        _albums[created.Id] = created;
        return Task.FromResult(created);
    }

    public Task<Album> CreateSmartAlbumAsync(string name, SmartAlbumCriteria criteria, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(criteria);
        var trimmed = name.Trim();
        if (_albums.Values.Any(album => string.Equals(album.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DuplicateEntityException($"An album named '{trimmed}' already exists.");
        }

        var json = System.Text.Json.JsonSerializer.Serialize(criteria);
        var created = new Album(_nextAlbumId++, trimmed, DateTimeOffset.UtcNow, true, json);
        _albums[created.Id] = created;
        return Task.FromResult(created);
    }

    public Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        if (!_albums.Remove(id))
        {
            throw new InvalidOperationException($"Album {id} does not exist.");
        }

        _members.Remove(id); // Cascade.
        return Task.CompletedTask;
    }

    public Task AddItemAsync(long albumId, long mediaItemId, CancellationToken cancellationToken = default)
    {
        if (!_albums.TryGetValue(albumId, out var album))
        {
            throw new InvalidOperationException("Unknown album.");
        }

        if (album.IsSmart)
        {
            throw new InvalidOperationException("Cannot manually add or remove photos from a smart album.");
        }

        var members = _members.TryGetValue(albumId, out var list) ? list : (_members[albumId] = []);
        if (members.Any(member => member.ItemId == mediaItemId))
        {
            throw new DuplicateEntityException("Already a member.");
        }

        members.Add((mediaItemId, DateTimeOffset.UtcNow));
        AddItemCalls++;
        return Task.CompletedTask;
    }

    public Task<BulkWriteResult> AddItemsAsync(long albumId, IReadOnlyList<long> mediaItemIds, CancellationToken cancellationToken = default)
    {
        if (!_albums.TryGetValue(albumId, out var album))
        {
            throw new InvalidOperationException("Unknown album.");
        }

        if (album.IsSmart)
        {
            throw new InvalidOperationException("Cannot manually add or remove photos from a smart album.");
        }

        var members = _members.TryGetValue(albumId, out var list) ? list : (_members[albumId] = []);
        var changed = new List<long>(mediaItemIds.Count);
        var skipped = new List<long>();
        foreach (var id in mediaItemIds)
        {
            if (members.Any(member => member.ItemId == id))
            {
                skipped.Add(id);
                continue;
            }

            members.Add((id, DateTimeOffset.UtcNow));
            AddItemCalls++;
            changed.Add(id);
        }

        return Task.FromResult(new BulkWriteResult(changed, skipped));
    }

    public Task RemoveItemAsync(long albumId, long mediaItemId, CancellationToken cancellationToken = default)
    {
        if (!_albums.TryGetValue(albumId, out var album))
        {
            throw new InvalidOperationException("Unknown album.");
        }

        if (album.IsSmart)
        {
            throw new InvalidOperationException("Cannot manually add or remove photos from a smart album.");
        }

        var removed = _members.TryGetValue(albumId, out var list) && list.RemoveAll(member => member.ItemId == mediaItemId) > 0;
        if (!removed)
        {
            throw new InvalidOperationException("Not a member.");
        }

        ItemRemoved?.Invoke(albumId, mediaItemId);
        return Task.CompletedTask;
    }

    public async Task<Album> CreateWithItemsAsync(string name, IReadOnlyList<long> mediaItemIds, CancellationToken cancellationToken = default)
    {
        var album = await CreateAsync(name, cancellationToken);
        foreach (var itemId in mediaItemIds)
        {
            await AddItemAsync(album.Id, itemId, cancellationToken);
        }
        return album;
    }

    public List<(string Name, IReadOnlyList<long> ItemIds)> PendingFolderAlbums { get; } = [];

    public async Task<FolderAlbumImportResult> ImportFolderAlbumsAsync(long? libraryId = null, CancellationToken cancellationToken = default)
    {
        int created = 0;
        int updated = 0;
        int linked = 0;
        foreach (var (name, itemIds) in PendingFolderAlbums)
        {
            var existing = await FindByNameAsync(name, cancellationToken);
            if (existing is null)
            {
                await CreateWithItemsAsync(name, itemIds, cancellationToken);
                created++;
                linked += itemIds.Count;
            }
            else if (!existing.IsSmart)
            {
                int groupLinked = 0;
                foreach (var id in itemIds)
                {
                    try
                    {
                        await AddItemAsync(existing.Id, id, cancellationToken);
                        groupLinked++;
                    }
                    catch (DuplicateEntityException)
                    {
                    }
                }

                if (groupLinked > 0)
                {
                    updated++;
                    linked += groupLinked;
                }
            }
        }

        return new FolderAlbumImportResult(created, updated, linked);
    }
}

/// <summary>In-memory ISearchQuery recording every request so tests can assert filter flow.</summary>
public sealed class FakeSearchQuery : ISearchQuery
{
    private readonly Dictionary<long, List<GalleryEntry>> _byLibrary = [];

    public List<SearchRequest> Requests { get; } = [];

    public void Seed(long libraryId, params GalleryEntry[] entries)
    {
        if (!_byLibrary.TryGetValue(libraryId, out var list))
        {
            list = [];
            _byLibrary[libraryId] = list;
        }

        list.AddRange(entries);
    }

    public Task<GalleryPageResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        var all = _byLibrary.GetValueOrDefault(request.LibraryId) ?? [];

        IEnumerable<GalleryEntry> filtered = all;
        if (!string.IsNullOrWhiteSpace(request.Query))
        {
            var terms = request.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            filtered = filtered.Where(entry =>
                terms.All(term => entry.FileName.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        if (request.FavoritesOnly)
        {
            filtered = filtered.Where(entry => entry.IsFavorite);
        }

        if (request.MinRating is { } min)
        {
            filtered = filtered.Where(entry => (entry.Rating ?? 0) >= min);
        }

        if (request.TagId is { } tagId && _tagged.TryGetValue(tagId, out var ids))
        {
            filtered = filtered.Where(entry => ids.Contains(entry.MediaItemId));
        }

        var matching = filtered.ToList();
        var slice = matching.Skip(request.Offset).Take(request.Limit).ToList();
        return Task.FromResult(new GalleryPageResult(slice, matching.Count, request.Offset + slice.Count < matching.Count));
    }

    private readonly Dictionary<long, HashSet<long>> _tagged = [];

    public void AssignTag(long tagId, long mediaItemId)
    {
        if (!_tagged.TryGetValue(tagId, out var set))
        {
            set = [];
            _tagged[tagId] = set;
        }

        set.Add(mediaItemId);
    }
}

/// <summary>Fake IDuplicateScanner: returns canned results or a gated task; records calls.</summary>
public sealed class FakeDuplicateScanner : IDuplicateScanner
{
    private TaskCompletionSource<DuplicateScanResult>? _gate;

    public int ScanCalls { get; private set; }

    public DuplicateScanResult ResultToReturn { get; set; } = new([], 0, 0, 0);

    public OperationCanceledException? ThrowOnScan { get; set; }

    public List<DuplicateScanProgress> ReportedProgress { get; } = [];

    /// <summary>Blocks scans until Release() is called; for testing the scanning guard.</summary>
    public void Gate()
    {
        _gate = new TaskCompletionSource<DuplicateScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Release() => _gate?.TrySetResult(ResultToReturn);

    public Task<DuplicateScanResult> ScanAsync(
        long libraryId,
        IProgress<DuplicateScanProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ScanCalls++;
        if (ThrowOnScan is not null)
        {
            return Task.FromException<DuplicateScanResult>(ThrowOnScan);
        }

        progress?.Report(new DuplicateScanProgress(1, 2));
        if (_gate is not null)
        {
            cancellationToken.Register(() => _gate.TrySetCanceled(cancellationToken));
            return _gate.Task;
        }

        return Task.FromResult(ResultToReturn);
    }
}

/// <summary>Fake ISimilarityScanner: canned results or a gated task; records threshold choices.</summary>
public sealed class FakeSimilarityScanner : ISimilarityScanner
{
    private TaskCompletionSource<SimilarityScanResult>? _gate;

    public int ScanCalls { get; private set; }

    public List<SimilarityThreshold> RequestedThresholds { get; } = [];

    public SimilarityScanResult ResultToReturn { get; set; } = new([], 0, 0, 0);

    public OperationCanceledException? ThrowOnScan { get; set; }

    public void Gate() =>
        _gate = new TaskCompletionSource<SimilarityScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _gate?.TrySetResult(ResultToReturn);

    public Task<SimilarityScanResult> ScanAsync(
        long libraryId,
        SimilarityThreshold threshold,
        IProgress<SimilarityScanProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ScanCalls++;
        RequestedThresholds.Add(threshold);
        if (ThrowOnScan is not null)
        {
            return Task.FromException<SimilarityScanResult>(ThrowOnScan);
        }

        progress?.Report(new SimilarityScanProgress(1, 1));
        if (_gate is not null)
        {
            cancellationToken.Register(() => _gate.TrySetCanceled(cancellationToken));
            return _gate.Task;
        }

        return Task.FromResult(ResultToReturn);
    }
}

/// <summary>
/// Fake ISemanticIndexer: canned results; records calls. Default result reports an
/// available model with zero work (already-indexed library), matching steady state.
/// </summary>
public sealed class FakeSemanticIndexer : ISemanticIndexer
{
    public int Calls { get; private set; }

    public SemanticIndexResult ResultToReturn { get; set; } = new(0, 12, 0, null);

    public List<long> RequestedLibraryIds { get; } = [];

    public Task<SemanticIndexResult> IndexAsync(
        long libraryId,
        IProgress<SemanticIndexProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        RequestedLibraryIds.Add(libraryId);
        return Task.FromResult(ResultToReturn);
    }
}

public sealed class FakeVisionAssistant : ILocalVisionAssistant
{
    public VisionServiceInfo InfoToReturn { get; set; } =
        VisionServiceInfo.Missing("http://127.0.0.1:1234", "LM Studio was not detected — start it and load a vision model");

    public int AnalyzeCalls { get; private set; }

    public VisionAnalysisResult AnalyzeResult { get; set; } = VisionAnalysisResult.Fail("not used in these tests");

    public string? LastSelectedModel { get; private set; }

    public int SelectModelCalls { get; private set; }

    public VisionServiceInfo Describe() => InfoToReturn;

    public void SelectModel(string modelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        SelectModelCalls++;
        LastSelectedModel = modelId;
    }

    public Task<VisionAnalysisResult> AnalyzeImageAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        AnalyzeCalls++;
        return Task.FromResult(AnalyzeResult);
    }
}

/// <summary>In-memory IVisionSuggestionRepository mirroring the SQL ordering rules.</summary>
public sealed class FakeVisionSuggestionRepository : IVisionSuggestionRepository
{
    private readonly Dictionary<long, List<VisionSuggestion>> _byItem = [];

    private long _nextId = 1;

    private TaskCompletionSource? _heldGetStarted;

    private TaskCompletionSource? _heldGetRelease;

    public int ReplacePendingCalls { get; private set; }

    public string? LastModelId { get; private set; }

    /// <summary>
    /// Holds the next <see cref="GetForMediaItemAsync"/> call until the returned gate is released,
    /// so tests can model a slow load that finishes after another picture was selected.
    /// </summary>
    public HeldGet HoldNextGet()
    {
        var gate = new HeldGet();
        _heldGetStarted = gate.StartedSource;
        _heldGetRelease = gate.ReleaseSource;
        return gate;
    }

    public Task ReplacePendingAsync(
        long mediaItemId,
        string? caption,
        IReadOnlyList<string> tags,
        string modelId,
        CancellationToken cancellationToken = default)
    {
        ReplacePendingCalls++;
        LastModelId = modelId;
        var rows = GetOrCreate(mediaItemId);
        rows.RemoveAll(row => row.Status == VisionSuggestionStatus.Pending);

        var now = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(caption))
        {
            rows.Add(new VisionSuggestion(_nextId++, mediaItemId, VisionSuggestionKind.Caption, caption.Trim(), VisionSuggestionStatus.Pending, modelId, now, null));
        }

        foreach (var rawTag in tags)
        {
            var tag = rawTag.Trim();
            if (tag.Length == 0)
            {
                continue;
            }

            var duplicate = rows.Any(row => row.Kind == VisionSuggestionKind.Tag
                && row.Status == VisionSuggestionStatus.Pending
                && string.Equals(row.Content, tag, StringComparison.OrdinalIgnoreCase));
            if (!duplicate)
            {
                rows.Add(new VisionSuggestion(_nextId++, mediaItemId, VisionSuggestionKind.Tag, tag, VisionSuggestionStatus.Pending, modelId, now, null));
            }
        }

        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<VisionSuggestion>> GetForMediaItemAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        var release = _heldGetRelease;
        if (release is not null)
        {
            _heldGetStarted?.TrySetResult();
            _heldGetStarted = null;
            _heldGetRelease = null;
            await release.Task;
        }

        List<VisionSuggestion> ordered = [.. GetOrCreate(mediaItemId)
            .OrderBy(row => row.Status == VisionSuggestionStatus.Pending ? 0 : 1)
            .ThenBy(row => row.Kind)
            .ThenByDescending(row => row.Id)];
        return ordered;
    }

    public Task<VisionSuggestion> DecideAsync(long suggestionId, VisionSuggestionStatus decision, CancellationToken cancellationToken = default)
    {
        var row = _byItem.Values.SelectMany(rows => rows).FirstOrDefault(row => row.Id == suggestionId)
            ?? throw new DuplicateEntityException($"Vision suggestion {suggestionId} was not found.");
        var updated = row with { Status = decision, DecidedAtUtc = DateTimeOffset.UtcNow };
        var list = _byItem[row.MediaItemId];
        list[list.IndexOf(row)] = updated;
        return Task.FromResult(updated);
    }

    public Task<string?> GetAcceptedCaptionAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        var caption = GetOrCreate(mediaItemId)
            .Where(row => row.Kind == VisionSuggestionKind.Caption && row.Status is VisionSuggestionStatus.Accepted or VisionSuggestionStatus.Edited)
            .OrderByDescending(row => row.DecidedAtUtc)
            .FirstOrDefault()?.Content;
        return Task.FromResult(caption);
    }

    private List<VisionSuggestion> GetOrCreate(long mediaItemId)
    {
        if (!_byItem.TryGetValue(mediaItemId, out var rows))
        {
            rows = [];
            _byItem[mediaItemId] = rows;
        }

        return rows;
    }

    public sealed class HeldGet
    {
        internal TaskCompletionSource StartedSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource ReleaseSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WaitStartedAsync() => StartedSource.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public void Release() => ReleaseSource.TrySetResult();
    }
}

/// <summary>In-memory IFaceAnalyzer for Diagnostics tests.</summary>
public sealed class FakeFaceAnalyzer : IFaceAnalyzer
{
    public FaceModelInfo InfoToReturn { get; set; } =
        FaceModelInfo.Missing(@"C:\fake\models\face-yunet-sface-onnx", "model pack folder not found");

    public int AnalyzeCalls { get; private set; }

    public FaceAnalysisResult AnalyzeResult { get; set; } = FaceAnalysisResult.Fail("not used in these tests");

    public FaceModelInfo Describe() => InfoToReturn;

    public Task<FaceAnalysisResult> AnalyzeAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        AnalyzeCalls++;
        return Task.FromResult(AnalyzeResult);
    }
}

/// <summary>In-memory IPersonRepository for PeopleViewModel and Details tests.</summary>
public sealed class InMemoryPersonRepository : IPersonRepository
{
    private readonly Dictionary<long, Person> _persons = [];
    private readonly Dictionary<long, List<long>> _personFaces = [];
    private readonly Dictionary<long, (long MediaId, string? Thumb)> _faceMetadata = [];
    private readonly Dictionary<long, PersistedFace> _faces = [];
    private long _nextId = 1;
    private long _nextFaceId = 1;

    public void SeedFace(long faceId, long mediaItemId, string? thumbnailRelativePath = null, int x = 10, int y = 10, int w = 50, int h = 50)
    {
        _faceMetadata[faceId] = (mediaItemId, thumbnailRelativePath);
        _faces[faceId] = new PersistedFace(faceId, mediaItemId, x, y, w, h, 0.9f, 100, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);
        if (_nextFaceId <= faceId)
        {
            _nextFaceId = faceId + 1;
        }
    }

    public Task<IReadOnlyList<PersonSummary>> GetAllSummariesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PersonSummary> summaries = [.. _persons.Values
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p =>
            {
                var faces = _personFaces.GetValueOrDefault(p.Id) ?? [];
                var photoCount = faces.Select(f => _faceMetadata.TryGetValue(f, out var meta) ? meta.MediaId : f).Distinct().Count();
                var coverFace = faces.FirstOrDefault();
                var coverMedia = coverFace != 0 && _faceMetadata.TryGetValue(coverFace, out var m) ? m.MediaId : (long?)null;
                var coverThumb = coverFace != 0 && _faceMetadata.TryGetValue(coverFace, out var t) ? t.Thumb : null;
                return new PersonSummary(p.Id, p.Name, faces.Count, photoCount, coverMedia, coverThumb);
            })];
        return Task.FromResult(summaries);
    }

    public Task<Person?> FindByIdAsync(long personId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_persons.GetValueOrDefault(personId));

    public Task<Person?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        var person = _persons.Values.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(person);
    }

    public Task<Person> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        if (_persons.Values.Any(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DuplicateEntityException($"A person named '{trimmed}' already exists.");
        }

        var created = new Person(_nextId++, trimmed, DateTimeOffset.UtcNow);
        _persons[created.Id] = created;
        _personFaces[created.Id] = [];
        return Task.FromResult(created);
    }

    public Task RenameAsync(long personId, string newName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        if (!_persons.TryGetValue(personId, out var person))
        {
            throw new KeyNotFoundException($"Person {personId} not found");
        }

        _persons[personId] = person with { Name = newName.Trim() };
        return Task.CompletedTask;
    }

    public Task DeleteAsync(long personId, CancellationToken cancellationToken = default)
    {
        if (!_persons.Remove(personId))
        {
            throw new KeyNotFoundException($"Person {personId} not found");
        }

        _personFaces.Remove(personId);
        return Task.CompletedTask;
    }

    public Task AssignFaceAsync(long personId, long faceId, CancellationToken cancellationToken = default)
    {
        if (!_persons.ContainsKey(personId))
        {
            throw new InvalidOperationException("Person not found");
        }

        foreach (var list in _personFaces.Values)
        {
            list.Remove(faceId);
        }

        var personList = _personFaces.TryGetValue(personId, out var l) ? l : (_personFaces[personId] = []);
        personList.Add(faceId);
        return Task.CompletedTask;
    }

    public Task UnassignFaceAsync(long faceId, CancellationToken cancellationToken = default)
    {
        foreach (var list in _personFaces.Values)
        {
            list.Remove(faceId);
        }

        return Task.CompletedTask;
    }

    public Task MergePersonsAsync(long sourcePersonId, long targetPersonId, CancellationToken cancellationToken = default)
    {
        if (!_persons.ContainsKey(sourcePersonId) || !_persons.ContainsKey(targetPersonId))
        {
            throw new KeyNotFoundException("Person not found");
        }

        var sourceFaces = _personFaces.GetValueOrDefault(sourcePersonId) ?? [];
        var targetFaces = _personFaces.TryGetValue(targetPersonId, out var tf) ? tf : (_personFaces[targetPersonId] = []);
        targetFaces.AddRange(sourceFaces);

        _persons.Remove(sourcePersonId);
        _personFaces.Remove(sourcePersonId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PersistedFace>> GetFacesForMediaItemAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        var faces = _faces.Values.Where(f => f.MediaItemId == mediaItemId).Select(f =>
        {
            var pId = _personFaces.FirstOrDefault(kv => kv.Value.Contains(f.Id)).Key;
            var pName = pId != 0 && _persons.TryGetValue(pId, out var p) ? p.Name : null;
            return f with { PersonId = pId != 0 ? pId : null, PersonName = pName };
        }).ToList();
        return Task.FromResult<IReadOnlyList<PersistedFace>>(faces);
    }

    public Task DeleteFaceAsync(long faceId, CancellationToken cancellationToken = default)
    {
        _faces.Remove(faceId);
        _faceMetadata.Remove(faceId);
        foreach (var list in _personFaces.Values)
        {
            list.Remove(faceId);
        }

        return Task.CompletedTask;
    }

    public Task StoreFacesForMediaItemAsync(
        long mediaItemId,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        IReadOnlyList<DetectedFace> faces,
        CancellationToken cancellationToken = default)
    {
        var existing = _faces.Values.Where(f => f.MediaItemId == mediaItemId).Select(f => f.Id).ToList();
        foreach (var id in existing)
        {
            _faces.Remove(id);
            _faceMetadata.Remove(id);
            foreach (var list in _personFaces.Values)
            {
                list.Remove(id);
            }
        }

        foreach (var face in faces)
        {
            var id = _nextFaceId++;
            _faces[id] = new PersistedFace(id, mediaItemId, face.X, face.Y, face.Width, face.Height, face.DetectionScore, fileSizeBytes, lastWriteTimeUtc, DateTimeOffset.UtcNow, null, null);
            _faceMetadata[id] = (mediaItemId, null);
        }

        return Task.CompletedTask;
    }
}

/// <summary>Fake IFaceIndexer for PeopleViewModel tests.</summary>
public sealed class FakeFaceIndexer : IFaceIndexer
{
    public int IndexCalls { get; private set; }

    public FaceIndexResult ResultToReturn { get; set; } = new(5, 0, 8, 3, null);

    public Action<IProgress<FaceIndexProgress>?>? OnIndex { get; set; }

    public Task<FaceIndexResult> IndexLibraryAsync(
        long libraryId,
        double clusterThreshold = 0.363,
        IProgress<FaceIndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        IndexCalls++;
        if (OnIndex is not null)
        {
            OnIndex(progress);
        }
        else
        {
            progress?.Report(new FaceIndexProgress(5, 5, 8));
        }
        return Task.FromResult(ResultToReturn);
    }

    public Task<FaceIndexResult> IndexAllAsync(
        double clusterThreshold = 0.363,
        IProgress<FaceIndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        IndexCalls++;
        if (OnIndex is not null)
        {
            OnIndex(progress);
        }
        else
        {
            progress?.Report(new FaceIndexProgress(5, 5, 8));
        }
        return Task.FromResult(ResultToReturn);
    }
}

/// <summary>In-memory IOcrExtractor for Diagnostics and UI tests.</summary>
public sealed class FakeOcrExtractor : IOcrExtractor
{
    public OcrModelInfo InfoToReturn { get; set; } =
        OcrModelInfo.Missing(@"C:\fake\models\ocr-ppocr-onnx", "model pack folder not found");

    public int ExtractCalls { get; private set; }

    public OcrResult ResultToReturn { get; set; } = OcrResult.Fail("not used in tests");

    public OcrModelInfo Describe() => InfoToReturn;

    public Task<OcrResult> ExtractTextAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        ExtractCalls++;
        return Task.FromResult(ResultToReturn);
    }
}

/// <summary>In-memory IOcrRepository for ViewModels tests.</summary>
public sealed class InMemoryOcrRepository : IOcrRepository
{
    public Dictionary<long, OcrRecord> Records { get; } = new();

    public Task<OcrRecord?> FindByMediaItemIdAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        Records.TryGetValue(mediaItemId, out var record);
        return Task.FromResult(record);
    }

    public Task StoreAsync(
        long mediaItemId,
        string fullText,
        int lineCount,
        int wordCount,
        long sourceFileSizeBytes,
        DateTimeOffset sourceLastWriteTimeUtc,
        CancellationToken cancellationToken = default)
    {
        Records[mediaItemId] = new OcrRecord(
            mediaItemId,
            fullText,
            lineCount,
            wordCount,
            sourceFileSizeBytes,
            sourceLastWriteTimeUtc,
            DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        Records.Remove(mediaItemId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<long>> GetStaleOrMissingMediaItemIdsAsync(long libraryId, CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<long>>(Array.Empty<long>());
    }
}

/// <summary>Fake IOcrIndexer for background/UI testing.</summary>
public sealed class FakeOcrIndexer : IOcrIndexer
{
    public int IndexCalls { get; private set; }

    public OcrIndexResult ResultToReturn { get; set; } = new(5, 0, 5, null);

    public Task<OcrIndexResult> IndexLibraryAsync(
        long libraryId,
        IProgress<OcrIndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        IndexCalls++;
        progress?.Report(new OcrIndexProgress(5, 5, 5));
        return Task.FromResult(ResultToReturn);
    }

    public Task<OcrIndexResult> IndexAllAsync(
        IProgress<OcrIndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        IndexCalls++;
        progress?.Report(new OcrIndexProgress(5, 5, 5));
        return Task.FromResult(ResultToReturn);
    }
}

/// <summary>In-memory ICatalogMaintenanceService for SettingsViewModel tests.</summary>
public sealed class FakeCatalogMaintenanceService : ICatalogMaintenanceService
{
    public int IntegrityCalls { get; private set; }

    public int VacuumCalls { get; private set; }

    public int BackupCalls { get; private set; }

    public int ExportCalls { get; private set; }

    public IntegrityCheckResult IntegrityResult { get; set; } = new(true, ["ok"]);

    public VacuumResult VacuumResult { get; set; } = new(2048000, 1024000, 1024000, 42);

    public BackupResult BackupResult { get; set; } = new(true, new BackupInfo(@"C:\fake\backup.db", "backup.db", 1024000, DateTimeOffset.UtcNow), null);

    public List<BackupInfo> Backups { get; } = [];

    public ExportResult ExportResult { get; set; } = new(true, @"C:\fake\catalog-export.json", 10, null);

    public Task<IntegrityCheckResult> CheckIntegrityAsync(CancellationToken cancellationToken = default)
    {
        IntegrityCalls++;
        return Task.FromResult(IntegrityResult);
    }

    public Task<VacuumResult> VacuumAndOptimizeAsync(CancellationToken cancellationToken = default)
    {
        VacuumCalls++;
        return Task.FromResult(VacuumResult);
    }

    public Task<BackupResult> CreateBackupAsync(string? customDestinationPath = null, CancellationToken cancellationToken = default)
    {
        BackupCalls++;
        if (BackupResult.Succeeded && BackupResult.Backup is not null)
        {
            Backups.Insert(0, BackupResult.Backup);
        }

        return Task.FromResult(BackupResult);
    }

    public Task<IReadOnlyList<BackupInfo>> GetBackupsAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<BackupInfo>>(Backups);
    }

    public Task<ExportResult> ExportMetadataAsync(string? customDestinationPath = null, CancellationToken cancellationToken = default)
    {
        ExportCalls++;
        return Task.FromResult(ExportResult);
    }
}

