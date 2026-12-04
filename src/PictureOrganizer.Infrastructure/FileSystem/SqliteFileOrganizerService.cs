using System.Buffers;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Infrastructure.Data;

namespace PictureOrganizer.Infrastructure.FileSystem;

/// <summary>
/// Safe, non-destructive file organizer implementation (ADR 0031).
/// Copies cataloged photographs into structured date-based directories on disk.
/// Source photographs are strictly read-only and never deleted, moved, or altered.
/// </summary>
public sealed class SqliteFileOrganizerService : IFileOrganizerService
{
    private const int ContentComparisonBufferSize = 64 * 1024;

    private readonly SqliteCatalogDatabase _database;
    private readonly IAlbumRepository _albumRepository;
    private readonly IFileOperationRepository? _fileOperations;
    private readonly ILogger<SqliteFileOrganizerService> _logger;

    /// <summary>
    /// The journal is optional only so older tests and call sites keep compiling; the DI
    /// container always supplies it. A null journal means "do not record", never "fail".
    /// </summary>
    public SqliteFileOrganizerService(
        SqliteCatalogDatabase database,
        IAlbumRepository albumRepository,
        ILogger<SqliteFileOrganizerService>? logger = null,
        IFileOperationRepository? fileOperations = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _albumRepository = albumRepository ?? throw new ArgumentNullException(nameof(albumRepository));
        _logger = logger ?? NullLogger<SqliteFileOrganizerService>.Instance;
        _fileOperations = fileOperations;
    }

    public async Task<OrganizePlan> CreatePlanAsync(
        OrganizeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationRoot);

        var candidates = await LoadCandidatesAsync(request, cancellationToken);
        var sourceFolderName = await ResolveSourceFolderNameAsync(request, cancellationToken);
        var planItems = await BuildPlanItemsAsync(candidates, request, sourceFolderName, cancellationToken);

        var totalFiles = planItems.Count;
        var totalBytes = planItems.Sum(p => p.FileSizeBytes);
        var existingFiles = planItems.Count(p => p.DestinationExists);
        var identicalFiles = planItems.Count(p => p.IsIdentical);
        var conflicts = planItems.Count(p => p.DestinationExists && !p.IsIdentical);

        var sampleItems = planItems.Take(50).ToList();

        return new OrganizePlan(
            request.DestinationRoot,
            totalFiles,
            totalBytes,
            existingFiles,
            identicalFiles,
            conflicts,
            sampleItems);
    }

    public async Task<OrganizeResult> ExecuteAsync(
        OrganizeRequest request,
        IProgress<OrganizeProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationRoot);

        try
        {
            var candidates = await LoadCandidatesAsync(request, cancellationToken);
            var sourceFolderName = await ResolveSourceFolderNameAsync(request, cancellationToken);
            var planItems = await BuildPlanItemsAsync(candidates, request, sourceFolderName, cancellationToken);

            var totalFiles = planItems.Count;
            var totalBytes = planItems.Sum(p => p.FileSizeBytes);
            var processed = 0;
            var copied = 0;
            var skipped = 0;
            var conflicts = 0;
            long bytesCopied = 0;

            Directory.CreateDirectory(request.DestinationRoot);

            foreach (var item in planItems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                processed++;

                if (!File.Exists(item.SourcePath))
                {
                    progress?.Report(new OrganizeProgress(
                        processed, totalFiles, copied, skipped, conflicts, bytesCopied, totalBytes, Path.GetFileName(item.SourcePath)));
                    continue;
                }

                // If destination already exists with identical size/content, skip safely.
                if (item.IsIdentical && File.Exists(item.DestinationPath))
                {
                    skipped++;
                    progress?.Report(new OrganizeProgress(
                        processed, totalFiles, copied, skipped, conflicts, bytesCopied, totalBytes, item.FinalFileName));
                    continue;
                }

                var targetDir = Path.GetDirectoryName(item.DestinationPath)!;
                Directory.CreateDirectory(targetDir);

                var isConflict = item.DestinationExists && !item.IsIdentical;

                // Copy source file non-destructively; never overwrite existing files.
                try
                {
                    File.Copy(item.SourcePath, item.DestinationPath, overwrite: false);
                }
                catch (Exception ex)
                {
                    // Record why the run stops, then preserve the existing fail-fast behavior.
                    await RecordOperationAsync(item, FileOperationOutcome.Failed, ex.Message);
                    throw;
                }

                // Preserve original creation and modification timestamps on the destination copy.
                try
                {
                    File.SetCreationTimeUtc(item.DestinationPath, item.DateTaken.UtcDateTime);
                    File.SetLastWriteTimeUtc(item.DestinationPath, item.DateTaken.UtcDateTime);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not set timestamps on '{Path}'", item.DestinationPath);
                }

                copied++;
                bytesCopied += item.FileSizeBytes;

                if (isConflict)
                {
                    conflicts++;
                }

                // Journal only after the bytes are on disk. A journal problem is logged and
                // never turns a successful copy into a failed run (ADR 0049).
                await RecordOperationAsync(
                    item,
                    isConflict ? FileOperationOutcome.ConflictCopied : FileOperationOutcome.Copied,
                    error: null);

                progress?.Report(new OrganizeProgress(
                    processed, totalFiles, copied, skipped, conflicts, bytesCopied, totalBytes, item.FinalFileName));
            }

            return OrganizeResult.Success(copied, skipped, conflicts, bytesCopied);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "File organization failed.");
            return OrganizeResult.Failed(ex.Message);
        }
    }

    /// <summary>
    /// Appends a journal row for one copy attempt. Any failure here is logged and swallowed:
    /// the copy already happened, and an auditing outage must never turn it into a failure.
    /// The insert is deliberately not cancelled with the run token, so a copy that completed is
    /// still recorded during a user cancel.
    /// </summary>
    private async Task RecordOperationAsync(
        OrganizePlanItem item,
        FileOperationOutcome outcome,
        string? error)
    {
        if (_fileOperations is null)
        {
            return;
        }

        try
        {
            await _fileOperations.AddAsync(
                new FileOperation(
                    Id: 0,
                    OccurredAtUtc: DateTimeOffset.UtcNow,
                    Outcome: outcome,
                    SourcePath: item.SourcePath,
                    DestinationPath: item.DestinationPath,
                    FileSizeBytes: item.FileSizeBytes,
                    MediaItemId: item.MediaItemId,
                    Error: error),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not journal organizer {Outcome} for '{SourcePath}'.",
                outcome,
                item.SourcePath);
        }
    }

    private static async Task<List<OrganizePlanItem>> BuildPlanItemsAsync(
        List<CandidateItem> candidates,
        OrganizeRequest request,
        string? sourceFolderName,
        CancellationToken cancellationToken)
    {
        var items = new List<OrganizePlanItem>(candidates.Count);
        var allocatedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relativeFolder = GetRelativeFolder(c.DateTaken, request.Structure, sourceFolderName);
            var targetDir = string.IsNullOrWhiteSpace(relativeFolder)
                ? request.DestinationRoot
                : Path.Combine(request.DestinationRoot, relativeFolder);

            var baseFileName = GetBaseFileName(c.FileName, c.DateTaken, request.Naming);
            var initialDestPath = Path.Combine(targetDir, baseFileName);

            var existsOnDisk = File.Exists(initialDestPath);
            var isIdentical = false;

            if (existsOnDisk)
            {
                isIdentical = await FilesAreIdenticalAsync(c.DisplayPath, initialDestPath, cancellationToken);
            }

            string finalDestPath;
            string finalFileName;

            if (isIdentical && !allocatedPaths.Contains(initialDestPath))
            {
                finalDestPath = initialDestPath;
                finalFileName = baseFileName;
                allocatedPaths.Add(finalDestPath);
            }
            else
            {
                // Find a non-colliding destination path if a conflict exists on disk or was allocated earlier in this run.
                var candidatePath = initialDestPath;
                var candidateName = baseFileName;

                if (File.Exists(candidatePath) || allocatedPaths.Contains(candidatePath))
                {
                    var nameWithoutExt = Path.GetFileNameWithoutExtension(baseFileName);
                    var ext = Path.GetExtension(baseFileName);
                    var suffix = 1;

                    do
                    {
                        candidateName = $"{nameWithoutExt}_{suffix}{ext}";
                        candidatePath = Path.Combine(targetDir, candidateName);
                        suffix++;
                    } while (File.Exists(candidatePath) || allocatedPaths.Contains(candidatePath));
                }

                finalDestPath = candidatePath;
                finalFileName = candidateName;
                allocatedPaths.Add(finalDestPath);
            }

            items.Add(new OrganizePlanItem(
                c.Id,
                c.DisplayPath,
                finalDestPath,
                c.FileSizeBytes,
                c.DateTaken,
                existsOnDisk,
                isIdentical,
                finalFileName));
        }

        return items;
    }

    /// <summary>
    /// Confirms that an existing destination file is a byte-for-byte copy of its source.
    /// Equal lengths alone are not proof of identity: two different photographs can share a
    /// file size, and treating them as "identical" would silently drop one of them (ADR 0047).
    /// Unreadable or missing files are reported as not identical so the caller copies under a
    /// suffixed name instead of overwriting anything.
    /// </summary>
    private static async Task<bool> FilesAreIdenticalAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        try
        {
            var sourceInfo = new FileInfo(sourcePath);
            var destinationInfo = new FileInfo(destinationPath);

            if (!sourceInfo.Exists || !destinationInfo.Exists)
            {
                return false;
            }

            if (sourceInfo.Length != destinationInfo.Length)
            {
                return false;
            }

            await using var source = OpenForSequentialRead(sourcePath);
            await using var destination = OpenForSequentialRead(destinationPath);

            return await StreamsAreEqualAsync(source, destination, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // A lock, permission problem, or disappearing file is never proof of identity.
            return false;
        }
    }

    private static FileStream OpenForSequentialRead(string path) => new(
        path,
        FileMode.Open,
        FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete,
        ContentComparisonBufferSize,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static async Task<bool> StreamsAreEqualAsync(
        Stream left,
        Stream right,
        CancellationToken cancellationToken)
    {
        var leftBuffer = ArrayPool<byte>.Shared.Rent(ContentComparisonBufferSize);
        var rightBuffer = ArrayPool<byte>.Shared.Rent(ContentComparisonBufferSize);

        try
        {
            while (true)
            {
                var leftRead = await ReadBlockAsync(left, leftBuffer, cancellationToken);
                var rightRead = await ReadBlockAsync(right, rightBuffer, cancellationToken);

                if (leftRead != rightRead)
                {
                    return false;
                }

                if (leftRead == 0)
                {
                    return true;
                }

                if (!leftBuffer.AsSpan(0, leftRead).SequenceEqual(rightBuffer.AsSpan(0, rightRead)))
                {
                    return false;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(leftBuffer);
            ArrayPool<byte>.Shared.Return(rightBuffer);
        }
    }

    /// <summary>Reads until the buffer is full or the stream ends, so both sides advance in lockstep.</summary>
    private static async Task<int> ReadBlockAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;

        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static string GetRelativeFolder(DateTimeOffset date, OrganizeFolderStructure structure, string? sourceFolderName) => structure switch
    {
        OrganizeFolderStructure.YearSlashYearMonth => Path.Combine(date.Year.ToString("D4"), $"{date.Year:D4}-{date.Month:D2}"),
        OrganizeFolderStructure.YearSlashMonth => Path.Combine(date.Year.ToString("D4"), date.Month.ToString("D2")),
        OrganizeFolderStructure.YearMonthDay => Path.Combine(date.Year.ToString("D4"), $"{date.Year:D4}-{date.Month:D2}-{date.Day:D2}"),
        OrganizeFolderStructure.YearOnly => date.Year.ToString("D4"),
        OrganizeFolderStructure.AlbumOrSourceName => sourceFolderName ?? string.Empty,
        OrganizeFolderStructure.Flat => string.Empty,
        _ => Path.Combine(date.Year.ToString("D4"), $"{date.Year:D4}-{date.Month:D2}"),
    };

    private async Task<string?> ResolveSourceFolderNameAsync(OrganizeRequest request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.CustomFolderName))
        {
            return SanitizeFolderName(request.CustomFolderName);
        }

        if (request.AlbumId.HasValue)
        {
            var album = await _albumRepository.FindByIdAsync(request.AlbumId.Value, cancellationToken);
            if (album is not null && !string.IsNullOrWhiteSpace(album.Name))
            {
                return SanitizeFolderName(album.Name);
            }
        }
        else if (request.LibraryId.HasValue)
        {
            await using var connection = _database.OpenConnection();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT name FROM library WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", request.LibraryId.Value);
            var name = (string?)await cmd.ExecuteScalarAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return SanitizeFolderName(name);
            }
        }

        return "Organized";
    }

    private static string SanitizeFolderName(string folderName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(folderName.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Organized" : cleaned;
    }

    private static string GetBaseFileName(string originalFileName, DateTimeOffset date, OrganizeFileNameFormat naming)
    {
        return naming switch
        {
            OrganizeFileNameFormat.Original => originalFileName,
            OrganizeFileNameFormat.DatePrefixed => $"{date:yyyy-MM-dd}_{originalFileName}",
            OrganizeFileNameFormat.DateTimePrefixed => $"{date:yyyyMMdd_HHmmss}_{originalFileName}",
            _ => originalFileName,
        };
    }

    private async Task<List<CandidateItem>> LoadCandidatesAsync(
        OrganizeRequest request,
        CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();

        if (request.AlbumId.HasValue)
        {
            var album = await _albumRepository.FindByIdAsync(request.AlbumId.Value, cancellationToken);
            if (album is { IsSmart: true, CriteriaJson: not null })
            {
                try
                {
                    var criteria = JsonSerializer.Deserialize<SmartAlbumCriteria>(album.CriteriaJson);
                    if (criteria is not null)
                    {
                        return await LoadSmartAlbumCandidatesAsync(connection, criteria, cancellationToken);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to deserialize criteria for smart album {Id}", album.Id);
                }
            }

            return await LoadStandardAlbumCandidatesAsync(connection, request.AlbumId.Value, cancellationToken);
        }

        return await LoadLibraryCandidatesAsync(connection, request.LibraryId, cancellationToken);
    }

    private static async Task<List<CandidateItem>> LoadLibraryCandidatesAsync(
        SqliteConnection connection,
        long? libraryId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var sql = """
            SELECT m.id, m.display_path, m.file_name, m.file_size_bytes,
                   m.last_write_time_utc, m.capture_date_utc
            FROM media_item m
            WHERE m.status = 'Present'
            """;

        if (libraryId.HasValue)
        {
            sql += " AND m.library_id = $libId";
            command.Parameters.AddWithValue("$libId", libraryId.Value);
        }

        sql += " ORDER BY m.capture_date_utc ASC, m.id ASC;";
        command.CommandText = sql;

        return await ReadCandidateListAsync(command, cancellationToken);
    }

    private static async Task<List<CandidateItem>> LoadStandardAlbumCandidatesAsync(
        SqliteConnection connection,
        long albumId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.display_path, m.file_name, m.file_size_bytes,
                   m.last_write_time_utc, m.capture_date_utc
            FROM media_item m
            INNER JOIN album_item ai ON ai.media_item_id = m.id AND ai.album_id = $albumId
            WHERE m.status = 'Present'
            ORDER BY m.capture_date_utc ASC, m.id ASC;
            """;
        command.Parameters.AddWithValue("$albumId", albumId);

        return await ReadCandidateListAsync(command, cancellationToken);
    }

    private static async Task<List<CandidateItem>> LoadSmartAlbumCandidatesAsync(
        SqliteConnection connection,
        SmartAlbumCriteria criteria,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var sql = """
            SELECT m.id, m.display_path, m.file_name, m.file_size_bytes,
                   m.last_write_time_utc, m.capture_date_utc
            FROM media_item m
            WHERE m.status = 'Present'
              AND ($libraryId IS NULL OR m.library_id = $libraryId)
              AND ($favoritesOnly = 0 OR m.favorite = 1)
              AND ($minRating IS NULL OR m.rating >= $minRating)
              AND ($fromDate IS NULL OR m.capture_date_utc >= $fromDate)
              AND ($toDate IS NULL OR m.capture_date_utc <= $toDate)
              AND ($tagId IS NULL OR EXISTS (
                    SELECT 1 FROM media_tag mt WHERE mt.media_item_id = m.id AND mt.tag_id = $tagId))
              AND ($personId IS NULL OR EXISTS (
                    SELECT 1 FROM person_face pf
                    JOIN detected_face df ON df.id = pf.face_id
                    WHERE df.media_item_id = m.id AND pf.person_id = $personId))
            """;

        var matchExpression = SqliteSearchQuery.BuildMatchExpression(criteria.TextQuery);
        if (matchExpression.Length > 0)
        {
            sql += "\n  AND (m.id IN (SELECT rowid FROM media_fts WHERE media_fts MATCH $match) OR m.id IN (SELECT rowid FROM ocr_fts WHERE ocr_fts MATCH $match))";
            command.Parameters.AddWithValue("$match", matchExpression);
        }

        sql += " ORDER BY m.capture_date_utc ASC, m.id ASC;";
        command.CommandText = sql;

        command.Parameters.AddWithValue("$libraryId", (object?)criteria.LibraryId ?? DBNull.Value);
        command.Parameters.AddWithValue("$favoritesOnly", criteria.FavoritesOnly ? 1 : 0);
        command.Parameters.AddWithValue("$minRating", (object?)criteria.MinRating ?? DBNull.Value);
        command.Parameters.AddWithValue("$fromDate", criteria.FromDateUtc.HasValue ? SqliteTime.Write(criteria.FromDateUtc.Value) : DBNull.Value);
        command.Parameters.AddWithValue("$toDate", criteria.ToDateUtc.HasValue ? SqliteTime.Write(criteria.ToDateUtc.Value) : DBNull.Value);
        command.Parameters.AddWithValue("$tagId", (object?)criteria.TagId ?? DBNull.Value);
        command.Parameters.AddWithValue("$personId", (object?)criteria.PersonId ?? DBNull.Value);

        return await ReadCandidateListAsync(command, cancellationToken);
    }

    private static async Task<List<CandidateItem>> ReadCandidateListAsync(
        SqliteCommand command,
        CancellationToken cancellationToken)
    {
        var list = new List<CandidateItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt64(0);
            var displayPath = reader.GetString(1);
            var fileName = reader.GetString(2);
            var sizeBytes = reader.GetInt64(3);
            var lastWriteUtc = SqliteTime.Read(reader.GetString(4));
            var dateTaken = reader.IsDBNull(5)
                ? lastWriteUtc
                : SqliteTime.Read(reader.GetString(5));

            list.Add(new CandidateItem(id, displayPath, fileName, sizeBytes, dateTaken));
        }

        return list;
    }

    private sealed record CandidateItem(
        long Id,
        string DisplayPath,
        string FileName,
        long FileSizeBytes,
        DateTimeOffset DateTaken);
}
