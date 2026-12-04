using System.IO;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Faces;
using PictureOrganizer.Infrastructure.Data;

namespace PictureOrganizer.Infrastructure.Vision;

public sealed class SqliteFaceIndexer : IFaceIndexer
{
    public const string AlgoVersion = "sface-128-v1";

    private readonly SqliteCatalogDatabase _database;
    private readonly IFaceAnalyzer _faceAnalyzer;
    private readonly IPersonRepository _personRepository;

    public SqliteFaceIndexer(
        SqliteCatalogDatabase database,
        IFaceAnalyzer faceAnalyzer,
        IPersonRepository personRepository)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _faceAnalyzer = faceAnalyzer ?? throw new ArgumentNullException(nameof(faceAnalyzer));
        _personRepository = personRepository ?? throw new ArgumentNullException(nameof(personRepository));
    }

    public async Task<FaceIndexResult> IndexLibraryAsync(
        long libraryId,
        double clusterThreshold = FaceClusterer.DefaultThreshold,
        IProgress<FaceIndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var info = _faceAnalyzer.Describe();
        if (!info.IsAvailable)
        {
            return new FaceIndexResult(0, 0, 0, 0, info.UnavailableReason ?? "Face model pack not available.");
        }

        var candidates = await LoadCandidatesAsync(libraryId, cancellationToken);
        var (indexed, reused, facesFound) = await ProcessCandidatesAsync(candidates, progress, cancellationToken);

        if (cancellationToken.IsCancellationRequested)
        {
            var partialClusters = indexed > 0 ? await ClusterUnassignedFacesAsync(clusterThreshold, CancellationToken.None) : 0;
            return new FaceIndexResult(indexed, reused, facesFound, partialClusters, null, IsCanceled: true);
        }

        var clustersFormed = await ClusterUnassignedFacesAsync(clusterThreshold, cancellationToken);
        return new FaceIndexResult(indexed, reused, facesFound, clustersFormed, null);
    }

    public async Task<FaceIndexResult> IndexAllAsync(
        double clusterThreshold = FaceClusterer.DefaultThreshold,
        IProgress<FaceIndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var info = _faceAnalyzer.Describe();
        if (!info.IsAvailable)
        {
            return new FaceIndexResult(0, 0, 0, 0, info.UnavailableReason ?? "Face model pack not available.");
        }

        var candidates = await LoadCandidatesAsync(null, cancellationToken);
        var (indexed, reused, facesFound) = await ProcessCandidatesAsync(candidates, progress, cancellationToken);

        if (cancellationToken.IsCancellationRequested)
        {
            var partialClusters = indexed > 0 ? await ClusterUnassignedFacesAsync(clusterThreshold, CancellationToken.None) : 0;
            return new FaceIndexResult(indexed, reused, facesFound, partialClusters, null, IsCanceled: true);
        }

        var clustersFormed = await ClusterUnassignedFacesAsync(clusterThreshold, cancellationToken);
        return new FaceIndexResult(indexed, reused, facesFound, clustersFormed, null);
    }

    private async Task<(int Indexed, int Reused, int FacesFound)> ProcessCandidatesAsync(
        List<Candidate> candidates,
        IProgress<FaceIndexProgress>? progress,
        CancellationToken cancellationToken)
    {
        var indexed = 0;
        var reused = 0;
        var facesFound = 0;

        foreach (var candidate in candidates)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (candidate.IsFresh)
            {
                reused++;
                facesFound += candidate.CachedFacesCount;
            }
            else
            {
                var result = await _faceAnalyzer.AnalyzeAsync(candidate.DisplayPath, cancellationToken);
                if (result.IsCanceled || cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (result.Success)
                {
                    await StoreFacesAsync(
                        candidate.MediaItemId,
                        candidate.LiveLengthBytes,
                        candidate.LiveLastWriteTimeUtc,
                        result.Faces,
                        cancellationToken);
                    indexed++;
                    facesFound += result.Faces.Count;
                }
                else
                {
                    // If file failed to analyze/decode, we delete stale records so it does not stay outdated.
                    await ClearFacesForMediaItemAsync(candidate.MediaItemId, cancellationToken);
                }
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            progress?.Report(new FaceIndexProgress(
                indexed + reused,
                candidates.Count,
                facesFound,
                Path.GetFileName(candidate.DisplayPath)));
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            progress?.Report(new FaceIndexProgress(candidates.Count, candidates.Count, facesFound, null));
        }
        return (indexed, reused, facesFound);
    }

    internal async Task<List<Candidate>> LoadCandidatesAsync(long? libraryId, CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();

        var sql = """
            SELECT m.id, m.display_path, m.file_size_bytes, m.last_write_time_utc,
                   s.source_file_size_bytes, s.source_last_write_time_utc, s.algo_version, s.faces_detected_count
            FROM media_item m
            LEFT JOIN media_face_scan s ON s.media_item_id = m.id AND s.algo_version = $algo
            WHERE m.status = 'Present'
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
            """;

        if (libraryId.HasValue)
        {
            sql += " AND m.library_id = $libraryId";
            command.Parameters.AddWithValue("$libraryId", libraryId.Value);
        }

        sql += " ORDER BY m.id;";
        command.CommandText = sql;
        command.Parameters.AddWithValue("$algo", AlgoVersion);
        command.Parameters.AddWithValue("$extensions", SqliteSearchQuery.BuildExtensionJson());

        var candidates = new List<Candidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var mediaId = reader.GetInt64(0);
            var displayPath = reader.GetString(1);
            var liveLength = reader.GetInt64(2);
            var liveMtime = SqliteTime.Read(reader.GetString(3));

            try
            {
                var fileInfo = new FileInfo(displayPath);
                if (fileInfo.Exists)
                {
                    liveLength = fileInfo.Length;
                    liveMtime = fileInfo.LastWriteTimeUtc;
                }
            }
            catch (IOException)
            {
            }

            var isFresh = false;
            var cachedFacesCount = 0;

            if (!reader.IsDBNull(4))
            {
                var scanSize = reader.GetInt64(4);
                var scanMtime = SqliteTime.Read(reader.GetString(5));
                var scanAlgo = reader.IsDBNull(6) ? null : reader.GetString(6);
                var scanFaces = reader.GetInt32(7);

                if (scanSize == liveLength && scanMtime.Equals(liveMtime) && scanAlgo == AlgoVersion)
                {
                    isFresh = true;
                    cachedFacesCount = scanFaces;
                }
            }

            candidates.Add(new Candidate(mediaId, displayPath, isFresh, cachedFacesCount, liveLength, liveMtime));
        }

        return candidates;
    }

    private async Task StoreFacesAsync(
        long mediaItemId,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        IReadOnlyList<DetectedFace> faces,
        CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        // Delete existing detected faces for this media item (cascades to face_embedding and person_face).
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM detected_face WHERE media_item_id = $mediaId;";
            delete.Parameters.AddWithValue("$mediaId", mediaItemId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        var nowUtc = SqliteTime.Write(DateTimeOffset.UtcNow);
        var mtimeUtc = SqliteTime.Write(lastWriteTimeUtc);

        foreach (var face in faces)
        {
            long faceId;
            using (var insertFace = connection.CreateCommand())
            {
                insertFace.Transaction = transaction;
                insertFace.CommandText = """
                    INSERT INTO detected_face (
                        media_item_id, x, y, width, height, detection_score,
                        source_file_size_bytes, source_last_write_time_utc, detected_at_utc
                    ) VALUES (
                        $mediaId, $x, $y, $w, $h, $score, $size, $mtime, $now
                    );
                    SELECT last_insert_rowid();
                    """;
                insertFace.Parameters.AddWithValue("$mediaId", mediaItemId);
                insertFace.Parameters.AddWithValue("$x", face.X);
                insertFace.Parameters.AddWithValue("$y", face.Y);
                insertFace.Parameters.AddWithValue("$w", face.Width);
                insertFace.Parameters.AddWithValue("$h", face.Height);
                insertFace.Parameters.AddWithValue("$score", face.DetectionScore);
                insertFace.Parameters.AddWithValue("$size", fileSizeBytes);
                insertFace.Parameters.AddWithValue("$mtime", mtimeUtc);
                insertFace.Parameters.AddWithValue("$now", nowUtc);

                var idResult = await insertFace.ExecuteScalarAsync(cancellationToken);
                faceId = (long)(idResult ?? 0L);
            }

            if (face.Embedding.Length > 0)
            {
                using var insertEmb = connection.CreateCommand();
                insertEmb.Transaction = transaction;
                insertEmb.CommandText = """
                    INSERT INTO face_embedding (face_id, algo_version, vector, embedded_at_utc)
                    VALUES ($faceId, $algo, $vector, $now);
                    """;
                insertEmb.Parameters.AddWithValue("$faceId", faceId);
                insertEmb.Parameters.AddWithValue("$algo", AlgoVersion);
                insertEmb.Parameters.AddWithValue("$vector", EmbeddingCodec.ToBlob(face.Embedding));
                insertEmb.Parameters.AddWithValue("$now", nowUtc);
                await insertEmb.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        // Record scan status in media_face_scan (whether faces were found or 0 faces were found)
        using (var upsertScan = connection.CreateCommand())
        {
            upsertScan.Transaction = transaction;
            upsertScan.CommandText = """
                INSERT INTO media_face_scan (
                    media_item_id, algo_version, faces_detected_count,
                    source_file_size_bytes, source_last_write_time_utc, scanned_at_utc
                ) VALUES (
                    $mediaId, $algo, $count, $size, $mtime, $now
                )
                ON CONFLICT(media_item_id) DO UPDATE SET
                    algo_version = excluded.algo_version,
                    faces_detected_count = excluded.faces_detected_count,
                    source_file_size_bytes = excluded.source_file_size_bytes,
                    source_last_write_time_utc = excluded.source_last_write_time_utc,
                    scanned_at_utc = excluded.scanned_at_utc;
                """;
            upsertScan.Parameters.AddWithValue("$mediaId", mediaItemId);
            upsertScan.Parameters.AddWithValue("$algo", AlgoVersion);
            upsertScan.Parameters.AddWithValue("$count", faces.Count);
            upsertScan.Parameters.AddWithValue("$size", fileSizeBytes);
            upsertScan.Parameters.AddWithValue("$mtime", mtimeUtc);
            upsertScan.Parameters.AddWithValue("$now", nowUtc);
            await upsertScan.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task ClearFacesForMediaItemAsync(long mediaItemId, CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM detected_face WHERE media_item_id = $mediaId;
            DELETE FROM media_face_scan WHERE media_item_id = $mediaId;
            """;
        command.Parameters.AddWithValue("$mediaId", mediaItemId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal async Task<int> ClusterUnassignedFacesAsync(double clusterThreshold, CancellationToken cancellationToken)
    {
        // 1. Load existing persons and their face embeddings.
        var existingPersons = await LoadPersonEmbeddingsAsync(cancellationToken);

        // 2. Load unassigned face embeddings (faces not in person_face).
        var unassignedFaces = await LoadUnassignedFaceEmbeddingsAsync(cancellationToken);
        if (unassignedFaces.Count == 0)
        {
            return 0;
        }

        var newlyClusteredCount = 0;
        var remainingFaces = new List<UnassignedFace>();

        // 3. Match unassigned faces against existing persons first.
        foreach (var face in unassignedFaces)
        {
            long? bestPersonId = null;
            double bestScore = 0;

            foreach (var (personId, personVectors) in existingPersons)
            {
                foreach (var pv in personVectors)
                {
                    var score = FaceClusterer.Cosine(face.Embedding, pv);
                    if (score >= clusterThreshold && score > bestScore)
                    {
                        bestScore = score;
                        bestPersonId = personId;
                    }
                }
            }

            if (bestPersonId.HasValue)
            {
                await _personRepository.AssignFaceAsync(bestPersonId.Value, face.FaceId, cancellationToken);
                existingPersons[bestPersonId.Value].Add(face.Embedding);
            }
            else
            {
                remainingFaces.Add(face);
            }
        }

        if (remainingFaces.Count == 0)
        {
            return 0;
        }

        // 4. Cluster remaining unassigned faces.
        var remainingEmbeddings = remainingFaces.Select(f => f.Embedding).ToList();
        var clusterIds = FaceClusterer.Cluster(remainingEmbeddings, clusterThreshold);

        var clusterGroups = remainingFaces
            .Select((face, index) => (Face: face, ClusterId: clusterIds[index]))
            .GroupBy(x => x.ClusterId);

        // Find next sequential person number for naming.
        var allPersons = await _personRepository.GetAllSummariesAsync(cancellationToken);
        var existingPersonCount = allPersons.Count;

        foreach (var group in clusterGroups)
        {
            existingPersonCount++;
            var personName = $"Person {existingPersonCount}";
            var createdPerson = await _personRepository.CreateAsync(personName, cancellationToken);
            newlyClusteredCount++;

            foreach (var item in group)
            {
                await _personRepository.AssignFaceAsync(createdPerson.Id, item.Face.FaceId, cancellationToken);
            }
        }

        return newlyClusteredCount;
    }

    private async Task<Dictionary<long, List<float[]>>> LoadPersonEmbeddingsAsync(CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT pf.person_id, fe.vector
            FROM person_face pf
            JOIN face_embedding fe ON fe.face_id = pf.face_id
            WHERE fe.algo_version = $algo;
            """;
        command.Parameters.AddWithValue("$algo", AlgoVersion);

        var map = new Dictionary<long, List<float[]>>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var personId = reader.GetInt64(0);
            var blob = (byte[])reader.GetValue(1);
            var vector = EmbeddingCodec.FromBlob(blob);

            if (!map.TryGetValue(personId, out var list))
            {
                list = [];
                map[personId] = list;
            }

            list.Add(vector);
        }

        return map;
    }

    private async Task<List<UnassignedFace>> LoadUnassignedFaceEmbeddingsAsync(CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT df.id, fe.vector
            FROM detected_face df
            JOIN face_embedding fe ON fe.face_id = df.id
            LEFT JOIN person_face pf ON pf.face_id = df.id
            WHERE pf.person_id IS NULL
              AND fe.algo_version = $algo;
            """;
        command.Parameters.AddWithValue("$algo", AlgoVersion);

        var list = new List<UnassignedFace>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var faceId = reader.GetInt64(0);
            var blob = (byte[])reader.GetValue(1);
            var vector = EmbeddingCodec.FromBlob(blob);
            list.Add(new UnassignedFace(faceId, vector));
        }

        return list;
    }


    internal sealed record Candidate(
        long MediaItemId,
        string DisplayPath,
        bool IsFresh,
        int CachedFacesCount,
        long LiveLengthBytes,
        DateTimeOffset LiveLastWriteTimeUtc);

    private sealed record UnassignedFace(long FaceId, float[] Embedding);
}
