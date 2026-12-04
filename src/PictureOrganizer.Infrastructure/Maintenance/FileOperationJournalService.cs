using System.Globalization;
using System.IO;
using System.Text;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;

namespace PictureOrganizer.Infrastructure.Maintenance;

/// <summary>
/// Export and clear for the append-only organizer operation journal (ADR 0052).
/// The journal repository itself keeps its INSERT/SELECT-only contract (ADR 0049); this service
/// is the single, user-invoked retention entry point.
/// </summary>
public sealed class FileOperationJournalService : IFileOperationJournalService
{
    private const string CsvHeader =
        "id,occurred_at_utc,outcome,source_path,destination_path,file_size_bytes,media_item_id,error";

    private readonly SqliteCatalogDatabase _database;
    private readonly IApplicationPaths _paths;

    public FileOperationJournalService(SqliteCatalogDatabase database, IApplicationPaths paths)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM file_operation;";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    public async Task<ExportResult> ExportCsvAsync(
        string? customDestinationPath = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var exportsDir = _paths.ExportsDirectory;
            Directory.CreateDirectory(exportsDir);

            var (destPath, pathError) = ExportDestination.Resolve(
                customDestinationPath,
                exportsDir,
                "file-operations",
                ".csv");

            if (pathError is not null)
            {
                return new ExportResult(false, null, 0, pathError);
            }

            var rows = 0;
            try
            {
                // CreateNew refuses to touch a file this call did not create (ADR 0047).
                var stream = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                await writer.WriteLineAsync(CsvHeader);

                await using var connection = _database.OpenConnection();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT id, occurred_at_utc, outcome, source_path, destination_path,
                           file_size_bytes, media_item_id, error
                    FROM file_operation
                    ORDER BY id;
                    """;
                using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var line = string.Join(
                        ',',
                        reader.GetInt64(0).ToString(CultureInfo.InvariantCulture),
                        Escape(reader.GetString(1)),
                        Escape(reader.GetString(2)),
                        Escape(reader.GetString(3)),
                        reader.IsDBNull(4) ? string.Empty : Escape(reader.GetString(4)),
                        reader.GetInt64(5).ToString(CultureInfo.InvariantCulture),
                        reader.IsDBNull(6) ? string.Empty : reader.GetInt64(6).ToString(CultureInfo.InvariantCulture),
                        reader.IsDBNull(7) ? string.Empty : Escape(reader.GetString(7)));
                    await writer.WriteLineAsync(line);
                    rows++;
                }

                await writer.FlushAsync(cancellationToken);
            }
            catch
            {
                // Remove only the partial file this call created; never an existing one.
                TryDelete(destPath);
                throw;
            }

            return new ExportResult(true, destPath, rows, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ExportResult(false, null, 0, ex.Message);
        }
    }

    public async Task<int> ClearAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM file_operation;";
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Read-only sweep over an explicit set of journal rows (ADR 0056). The caller passes what it is
    /// showing, so the check follows the active filter and page. Files are only ever stat-ed; a
    /// directory, a locked file, or a malformed recorded path is reported as such instead of being
    /// called "missing".
    /// </summary>
    public async Task<JournalVerificationResult> VerifyAsync(
        IReadOnlyList<long> operationIds,
        CancellationToken cancellationToken = default)
    {
        if (operationIds is null || operationIds.Count == 0)
        {
            return JournalVerificationResult.Empty;
        }

        // Duplicate ids would double-count a row; the order the caller passed is preserved.
        var requested = operationIds.Distinct().ToList();
        var storedRows = new Dictionary<long, (string? DestinationPath, long RecordedSize)>(requested.Count);

        await using var connection = _database.OpenConnection();

        // Chunked so a large selection cannot exceed SQLite's bound-parameter limit.
        foreach (var chunk in requested.Chunk(500))
        {
            using var command = connection.CreateCommand();
            var placeholders = new StringBuilder();
            for (var i = 0; i < chunk.Length; i++)
            {
                if (i > 0)
                {
                    placeholders.Append(", ");
                }

                var name = $"$id{i}";
                placeholders.Append(name);
                command.Parameters.AddWithValue(name, chunk[i]);
            }

            command.CommandText =
                $"SELECT id, destination_path, file_size_bytes FROM file_operation WHERE id IN ({placeholders});";

            using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                storedRows[reader.GetInt64(0)] = (
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetInt64(2));
            }
        }

        var rows = new List<JournalVerificationRow>(requested.Count);
        var sizeMatches = 0;
        var sizeDiffers = 0;
        var missing = 0;
        var unreadable = 0;
        var notCopied = 0;

        foreach (var operationId in requested)
        {
            // A row cleared between the page load and this call is skipped, never invented.
            if (!storedRows.TryGetValue(operationId, out var stored))
            {
                continue;
            }

            var (status, currentSize) = Inspect(stored.DestinationPath, stored.RecordedSize);
            switch (status)
            {
                case JournalVerificationStatus.SizeMatches:
                    sizeMatches++;
                    break;
                case JournalVerificationStatus.SizeDiffers:
                    sizeDiffers++;
                    break;
                case JournalVerificationStatus.Missing:
                    missing++;
                    break;
                case JournalVerificationStatus.Unreadable:
                    unreadable++;
                    break;
                default:
                    notCopied++;
                    break;
            }

            rows.Add(new JournalVerificationRow(operationId, status, stored.DestinationPath, currentSize));
        }

        return new JournalVerificationResult(
            rows.Count,
            sizeMatches,
            sizeDiffers,
            missing,
            unreadable,
            notCopied,
            rows);
    }

    private static (JournalVerificationStatus Status, long? CurrentSizeBytes) Inspect(
        string? destinationPath,
        long recordedSize)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return (JournalVerificationStatus.NotCopied, null);
        }

        try
        {
            // GetFullPath rejects malformed recorded paths (for example an embedded NUL) instead of
            // letting a swallowed exception look like absence.
            var fullPath = Path.GetFullPath(destinationPath);

            FileAttributes attributes;
            try
            {
                // GetAttributes, unlike FileInfo.Exists, reports denied access and missing files as
                // different outcomes instead of folding both into "false".
                attributes = File.GetAttributes(fullPath);
            }
            catch (FileNotFoundException)
            {
                return (JournalVerificationStatus.Missing, null);
            }
            catch (DirectoryNotFoundException)
            {
                return (JournalVerificationStatus.Missing, null);
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                // Something is there, but the copied file is not.
                return (JournalVerificationStatus.Missing, null);
            }

            var length = new FileInfo(fullPath).Length;
            return length == recordedSize
                ? (JournalVerificationStatus.SizeMatches, length)
                : (JournalVerificationStatus.SizeDiffers, length);
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or System.Security.SecurityException)
        {
            // A path we cannot inspect is not a path we may declare gone.
            return (JournalVerificationStatus.Unreadable, null);
        }
    }

    /// <summary>RFC 4180: quote fields containing a comma, quote, or line break; double inner quotes.</summary>
    private static string Escape(string value)
    {
        if (value.Length == 0)
        {
            return string.Empty;
        }

        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: a locked partial export is left for the user to delete.
        }
        catch (UnauthorizedAccessException)
        {
            // Same: never mask the original export failure.
        }
    }
}
