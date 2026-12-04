using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;

namespace PictureOrganizer.Infrastructure.Maintenance;

/// <summary>
/// Provides SQLite catalog database maintenance, online backups via VACUUM INTO,
/// integrity verification, and metadata export (ADR 0026).
/// Original photographs remain strictly read-only and untouched.
/// </summary>
public sealed class SqliteCatalogMaintenanceService : ICatalogMaintenanceService
{
    private readonly SqliteCatalogDatabase _database;
    private readonly IApplicationPaths _paths;

    public SqliteCatalogMaintenanceService(
        SqliteCatalogDatabase database,
        IApplicationPaths paths)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public async Task<IntegrityCheckResult> CheckIntegrityAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";

        var messages = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(0))
            {
                messages.Add(reader.GetString(0));
            }
        }

        var isHealthy = messages.Count == 1 && string.Equals(messages[0], "ok", StringComparison.OrdinalIgnoreCase);
        return new IntegrityCheckResult(isHealthy, messages);
    }

    public async Task<VacuumResult> VacuumAndOptimizeAsync(CancellationToken cancellationToken = default)
    {
        var dbPath = _database.DatabasePath;
        var fileInfoBefore = new FileInfo(dbPath);
        var bytesBefore = fileInfoBefore.Exists ? fileInfoBefore.Length : 0L;

        var sw = Stopwatch.StartNew();
        await using (var connection = _database.OpenConnection())
        {
            await using (var vacuumCmd = connection.CreateCommand())
            {
                vacuumCmd.CommandText = "VACUUM;";
                await vacuumCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var optimizeCmd = connection.CreateCommand())
            {
                optimizeCmd.CommandText = "PRAGMA optimize;";
                await optimizeCmd.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        sw.Stop();

        var fileInfoAfter = new FileInfo(dbPath);
        var bytesAfter = fileInfoAfter.Exists ? fileInfoAfter.Length : 0L;
        var bytesReclaimed = Math.Max(0, bytesBefore - bytesAfter);

        return new VacuumResult(bytesBefore, bytesAfter, bytesReclaimed, sw.ElapsedMilliseconds);
    }

    public async Task<BackupResult> CreateBackupAsync(string? customDestinationPath = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var backupsDir = _paths.BackupsDirectory;
            Directory.CreateDirectory(backupsDir);

            var (destPath, pathError) = ExportDestination.Resolve(
                customDestinationPath,
                backupsDir,
                "catalog-backup",
                ".db");

            if (pathError is not null)
            {
                return new BackupResult(false, null, pathError);
            }

            await using (var connection = _database.OpenConnection())
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "VACUUM INTO $dest;";
                command.Parameters.AddWithValue("$dest", destPath);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            var fi = new FileInfo(destPath);
            var info = new BackupInfo(
                destPath,
                Path.GetFileName(destPath),
                fi.Length,
                fi.CreationTimeUtc);

            return new BackupResult(true, info, null);
        }
        catch (Exception ex)
        {
            return new BackupResult(false, null, ex.Message);
        }
    }

    public Task<IReadOnlyList<BackupInfo>> GetBackupsAsync(CancellationToken cancellationToken = default)
    {
        var backupsDir = _paths.BackupsDirectory;
        if (!Directory.Exists(backupsDir))
        {
            return Task.FromResult<IReadOnlyList<BackupInfo>>([]);
        }

        var dir = new DirectoryInfo(backupsDir);
        var list = dir.GetFiles("*.db")
            .OrderByDescending(f => f.CreationTimeUtc)
            .ThenByDescending(f => f.Name)
            .Select(f => new BackupInfo(f.FullName, f.Name, f.Length, f.CreationTimeUtc))
            .ToList();

        return Task.FromResult<IReadOnlyList<BackupInfo>>(list);
    }

    public async Task<ExportResult> ExportMetadataAsync(string? customDestinationPath = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var exportsDir = _paths.ExportsDirectory;
            Directory.CreateDirectory(exportsDir);

            var (destPath, pathError) = ExportDestination.Resolve(
                customDestinationPath,
                exportsDir,
                "catalog-export",
                ".json");

            if (pathError is not null)
            {
                return new ExportResult(false, null, 0, pathError);
            }

            var libraries = new List<ExportLibraryItem>();
            var items = new List<ExportMediaItem>();
            var tagsByMediaId = new Dictionary<long, List<string>>();
            var albumsByMediaId = new Dictionary<long, List<string>>();

            await using (var connection = _database.OpenConnection())
            {
                // 1. Libraries
                using (var cmd = connection.CreateCommand())
                {
                    cmd.CommandText = "SELECT id, name, root_path FROM library ORDER BY id;";
                    using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        libraries.Add(new ExportLibraryItem(
                            reader.GetInt64(0),
                            reader.GetString(1),
                            reader.GetString(2)));
                    }
                }

                // 2. Tags
                using (var cmd = connection.CreateCommand())
                {
                    cmd.CommandText = """
                        SELECT mt.media_item_id, t.name
                        FROM media_tag mt
                        JOIN tag t ON t.id = mt.tag_id
                        ORDER BY mt.media_item_id;
                        """;
                    using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        var mediaId = reader.GetInt64(0);
                        var tagName = reader.GetString(1);
                        if (!tagsByMediaId.TryGetValue(mediaId, out var tagList))
                        {
                            tagList = [];
                            tagsByMediaId[mediaId] = tagList;
                        }

                        tagList.Add(tagName);
                    }
                }

                // 3. Albums
                using (var cmd = connection.CreateCommand())
                {
                    cmd.CommandText = """
                        SELECT ai.media_item_id, a.name
                        FROM album_item ai
                        JOIN album a ON a.id = ai.album_id
                        ORDER BY ai.media_item_id;
                        """;
                    using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        var mediaId = reader.GetInt64(0);
                        var albumName = reader.GetString(1);
                        if (!albumsByMediaId.TryGetValue(mediaId, out var albumList))
                        {
                            albumList = [];
                            albumsByMediaId[mediaId] = albumList;
                        }

                        albumList.Add(albumName);
                    }
                }

                // 4. Media items with metadata and OCR
                using (var cmd = connection.CreateCommand())
                {
                    cmd.CommandText = """
                        SELECT m.id, m.library_id, m.normalized_path, m.file_name,
                               m.file_size_bytes, m.last_write_time_utc, m.favorite, m.rating,
                               meta.camera_make, meta.camera_model, meta.date_taken_utc,
                               meta.width_px, meta.height_px, meta.gps_latitude, meta.gps_longitude,
                               ocr.full_text
                        FROM media_item m
                        LEFT JOIN media_metadata meta ON meta.media_item_id = m.id
                        LEFT JOIN ocr_result ocr ON ocr.media_item_id = m.id
                        WHERE m.status = 'Present'
                        ORDER BY m.id;
                        """;
                    using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        var id = reader.GetInt64(0);
                        var libId = reader.GetInt64(1);
                        var relPath = reader.GetString(2);
                        var fileName = reader.GetString(3);
                        var sizeBytes = reader.GetInt64(4);
                        var lastWrite = SqliteTime.Read(reader.GetString(5));
                        var favorite = reader.GetInt32(6) == 1;
                        int? rating = reader.IsDBNull(7) ? null : reader.GetInt32(7);
                        var make = reader.IsDBNull(8) ? null : reader.GetString(8);
                        var model = reader.IsDBNull(9) ? null : reader.GetString(9);
                        DateTimeOffset? dateTaken = reader.IsDBNull(10) ? null : SqliteTime.Read(reader.GetString(10));
                        int? width = reader.IsDBNull(11) ? null : reader.GetInt32(11);
                        int? height = reader.IsDBNull(12) ? null : reader.GetInt32(12);
                        double? lat = reader.IsDBNull(13) ? null : reader.GetDouble(13);
                        double? lon = reader.IsDBNull(14) ? null : reader.GetDouble(14);
                        var ocrText = reader.IsDBNull(15) ? null : reader.GetString(15);

                        var tags = tagsByMediaId.TryGetValue(id, out var t) ? t : (IReadOnlyList<string>)[];
                        var albums = albumsByMediaId.TryGetValue(id, out var a) ? a : (IReadOnlyList<string>)[];

                        items.Add(new ExportMediaItem(
                            id,
                            libId,
                            relPath,
                            fileName,
                            sizeBytes,
                            lastWrite,
                            favorite,
                            rating,
                            make,
                            model,
                            dateTaken,
                            width,
                            height,
                            lat,
                            lon,
                            tags,
                            albums,
                            ocrText));
                    }
                }
            }

            var appVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "1.0.0";
            var exportDoc = new CatalogExportData(
                DateTimeOffset.UtcNow,
                appVersion,
                libraries,
                items);

            await WriteExportFileAsync(destPath, exportDoc, cancellationToken);

            return new ExportResult(true, destPath, items.Count, null);
        }
        catch (Exception ex)
        {
            return new ExportResult(false, null, 0, ex.Message);
        }
    }

    /// <summary>
    /// Writes the export with <see cref="FileMode.CreateNew"/> so a pre-existing file can never be
    /// truncated. If serialization fails, the partial file created by this call is removed again.
    /// </summary>
    private static async Task WriteExportFileAsync(
        string destPath,
        CatalogExportData exportDoc,
        CancellationToken cancellationToken)
    {
        // CreateNew throws when the file appeared in the meantime; nothing is deleted in that case.
        var stream = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);

        try
        {
            await using (stream)
            {
                await JsonSerializer.SerializeAsync(stream, exportDoc, new JsonSerializerOptions
                {
                    WriteIndented = true,
                }, cancellationToken);
            }
        }
        catch
        {
            try
            {
                File.Delete(destPath);
            }
            catch
            {
                // Best effort: the export already failed and the path is reported in the result.
            }

            throw;
        }
    }
}
