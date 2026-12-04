using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqliteLibraryRepository(SqliteCatalogDatabase database) : ILibraryRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<Library> CreateAsync(Library library, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);

        await using var connection = _database.OpenConnection();
        try
        {
            using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO library (name, root_path, normalized_root_path, created_at_utc)
                    VALUES ($name, $rootPath, $normalizedRootPath, $createdAtUtc)
                    RETURNING id;
                    """;
                insert.Parameters.AddWithValue("$name", library.Name);
                insert.Parameters.AddWithValue("$rootPath", library.RootPath);
                insert.Parameters.AddWithValue("$normalizedRootPath",
                    Core.Catalog.CatalogPaths.Normalize(library.NormalizedRootPath));
                insert.Parameters.AddWithValue("$createdAtUtc", SqliteTime.Write(library.CreatedAtUtc));
                var id = await insert.ExecuteScalarAsync(cancellationToken);
                return library with { Id = (long)(id ?? 0L) };
            }
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new DuplicateEntityException(
                $"A library with root '{library.NormalizedRootPath}' already exists.");
        }
    }

    public async Task<Library?> FindByIdAsync(long id, CancellationToken cancellationToken = default) =>
        await QuerySingleOrDefaultAsync(
            _database,
            "SELECT id, name, root_path, normalized_root_path, created_at_utc FROM library WHERE id = $id;",
            ("$id", id),
            cancellationToken);

    public async Task<Library?> FindByNormalizedRootPathAsync(
        string normalizedRootPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedRootPath);

        return await QuerySingleOrDefaultAsync(
            _database,
            "SELECT id, name, root_path, normalized_root_path, created_at_utc FROM library WHERE normalized_root_path = $path COLLATE NOCASE;",
            ("$path", Core.Catalog.CatalogPaths.Normalize(normalizedRootPath)),
            cancellationToken);
    }

    public async Task<IReadOnlyList<Library>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, name, root_path, normalized_root_path, created_at_utc FROM library ORDER BY name COLLATE NOCASE;";
        using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var libraries = new List<Library>();
        while (await reader.ReadAsync(cancellationToken))
        {
            libraries.Add(ReadLibrary(reader));
        }

        return libraries;
    }

    internal static async Task<Library?> QuerySingleOrDefaultAsync(
        SqliteCatalogDatabase database,
        string sql,
        (string Name, object Value) parameter,
        CancellationToken cancellationToken)
    {
        await using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return ReadLibrary(reader);
    }

    public async Task DeleteAsync(long libraryId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var transaction = connection.BeginTransaction();
        try
        {
            // 1. Delete background jobs referencing this library or its scan generations
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    DELETE FROM background_job
                    WHERE library_id = $id
                       OR scan_generation_id IN (SELECT id FROM scan_generation WHERE library_id = $id);
                    """;
                cmd.Parameters.AddWithValue("$id", libraryId);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // 2. Delete scan generations for this library
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = "DELETE FROM scan_generation WHERE library_id = $id;";
                cmd.Parameters.AddWithValue("$id", libraryId);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // 3. Delete metadata and thumbnails for items in this library
            // (media_metadata and thumbnail reference media_item without ON DELETE CASCADE)
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    DELETE FROM media_metadata WHERE media_item_id IN (SELECT id FROM media_item WHERE library_id = $id);
                    DELETE FROM thumbnail WHERE media_item_id IN (SELECT id FROM media_item WHERE library_id = $id);
                    """;
                cmd.Parameters.AddWithValue("$id", libraryId);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // 4. Delete media items in this library
            // (cascades to media_tag, album_item, detected_face, ocr_result, content_hash, perceptual_hash, image_embedding, vision_suggestion, and triggers media_fts)
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = "DELETE FROM media_item WHERE library_id = $id;";
                cmd.Parameters.AddWithValue("$id", libraryId);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // 5. Delete the library record itself
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = "DELETE FROM library WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", libraryId);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task UpdateRootPathAsync(long libraryId, string newRootPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newRootPath);

        var normalized = Core.Catalog.CatalogPaths.Normalize(newRootPath);
        await using var connection = _database.OpenConnection();
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE library
                SET root_path = $rootPath, normalized_root_path = $normalizedRootPath
                WHERE id = $id;
                """;
            command.Parameters.AddWithValue("$rootPath", newRootPath);
            command.Parameters.AddWithValue("$normalizedRootPath", normalized);
            command.Parameters.AddWithValue("$id", libraryId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new DuplicateEntityException(
                $"A library with root '{normalized}' already exists.");
        }
    }

    private static Library ReadLibrary(SqliteDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            SqliteTime.Read(reader.GetString(4)));
}
