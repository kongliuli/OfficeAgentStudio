using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Studio.Core.GitEngine;

public sealed class SqliteHotSnapshotEngine
{
    private readonly string _connectionString;
    private readonly int _keyframeInterval;
    private readonly double _deltaPromoteRatio;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public SqliteHotSnapshotEngine(
        string dbPath,
        int keyframeInterval = 10,
        double deltaPromoteRatio = 0.65)
    {
        if (keyframeInterval < 1) throw new ArgumentOutOfRangeException(nameof(keyframeInterval));

        var dir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            DefaultTimeout = 5
        }.ToString();

        _keyframeInterval = keyframeInterval;
        _deltaPromoteRatio = deltaPromoteRatio;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);

        await using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
            await pragmaCmd.ExecuteNonQueryAsync(ct);
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = HotGitSchema.InitSql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        await cmd.ExecuteNonQueryAsync(ct);
        return conn;
    }

    public async Task<CommitResult> CommitAsync(
        string workspaceId,
        string branchId,
        string documentId,
        string nextStateJson,
        string author,
        string message,
        string? toolTraceJson = null,
        bool forceKeyframe = false,
        CancellationToken ct = default)
    {
        var nextNode = JsonNode.Parse(nextStateJson)
            ?? throw new ArgumentException("Snapshot JSON cannot be null.", nameof(nextStateJson));

        var canonicalSha = JsonDeltaEngine.ComputeCanonicalSha256(nextNode);
        var fullPayloadGzip = JsonDeltaEngine.CompressUtf8(nextNode.ToJsonString());

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = conn.BeginTransaction(deferred: false);

            var parentInfo = await GetDocumentBranchHeadInfoAsync(conn, tx, workspaceId, documentId, branchId, ct);

            bool isKeyframe;
            int depthFromKeyframe;
            byte[] payloadToStore;
            var promotedBySize = false;

            if (parentInfo is null || forceKeyframe || parentInfo.Value.DepthFromKeyframe + 1 >= _keyframeInterval)
            {
                isKeyframe = true;
                depthFromKeyframe = 0;
                payloadToStore = fullPayloadGzip;
            }
            else
            {
                var parentRestore = await ReconstructInternalAsync(conn, tx, workspaceId, parentInfo.Value.CommitId, ct);
                var parentNode = JsonNode.Parse(parentRestore.SnapshotJson)!;
                var ops = JsonDeltaEngine.ComputeDiff(parentNode, nextNode);
                var deltaGzip = JsonDeltaEngine.CompressUtf8(JsonDeltaEngine.SerializePatch(ops));

                if (deltaGzip.Length >= fullPayloadGzip.Length * _deltaPromoteRatio)
                {
                    isKeyframe = true;
                    depthFromKeyframe = 0;
                    payloadToStore = fullPayloadGzip;
                    promotedBySize = true;
                }
                else
                {
                    isKeyframe = false;
                    depthFromKeyframe = parentInfo.Value.DepthFromKeyframe + 1;
                    payloadToStore = deltaGzip;
                }
            }

            var commitId = Guid.NewGuid().ToString("N")[..12];
            var now = DateTimeOffset.UtcNow;

            await using (var insertCmd = conn.CreateCommand())
            {
                insertCmd.Transaction = tx;
                insertCmd.CommandText = """
                    INSERT INTO commits (
                        commit_id, workspace_id, document_id, parent_commit_id,
                        is_keyframe, depth_from_keyframe, payload_gzip, content_sha256,
                        author, message, tool_trace_json, created_at_utc
                    ) VALUES (
                        $commitId, $workspaceId, $documentId, $parentCommitId,
                        $isKeyframe, $depthFromKeyframe, $payloadGzip, $contentSha256,
                        $author, $message, $toolTraceJson, $createdAtUtc
                    );
                    """;
                insertCmd.Parameters.AddWithValue("$commitId", commitId);
                insertCmd.Parameters.AddWithValue("$workspaceId", workspaceId);
                insertCmd.Parameters.AddWithValue("$documentId", documentId);
                insertCmd.Parameters.AddWithValue("$parentCommitId", (object?)parentInfo?.CommitId ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$isKeyframe", isKeyframe ? 1 : 0);
                insertCmd.Parameters.AddWithValue("$depthFromKeyframe", depthFromKeyframe);
                insertCmd.Parameters.AddWithValue("$payloadGzip", payloadToStore);
                insertCmd.Parameters.AddWithValue("$contentSha256", canonicalSha);
                insertCmd.Parameters.AddWithValue("$author", author);
                insertCmd.Parameters.AddWithValue("$message", message);
                insertCmd.Parameters.AddWithValue("$toolTraceJson", (object?)toolTraceJson ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$createdAtUtc", now.ToString("O"));
                await insertCmd.ExecuteNonQueryAsync(ct);
            }

            await UpsertBranchPointerAsync(conn, tx, workspaceId, documentId, branchId, commitId, now, ct);
            await tx.CommitAsync(ct);

            var metadata = new CommitMetadata(
                commitId,
                workspaceId,
                documentId,
                parentInfo?.CommitId,
                isKeyframe,
                depthFromKeyframe,
                canonicalSha,
                author,
                message,
                toolTraceJson,
                now);

            return new CommitResult(metadata, promotedBySize, payloadToStore.Length);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<BranchPointer> CreateBranchAsync(
        string workspaceId,
        string newBranchId,
        string fromCommitId,
        CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = conn.BeginTransaction(deferred: false);

            var documentId = await EnsureCommitExistsAndGetDocumentIdAsync(conn, tx, workspaceId, fromCommitId, ct);

            var now = DateTimeOffset.UtcNow;
            await using (var docBranchCmd = conn.CreateCommand())
            {
                docBranchCmd.Transaction = tx;
                docBranchCmd.CommandText = """
                    INSERT INTO document_branches (workspace_id, document_id, branch_id, head_commit_id, updated_at_utc)
                    VALUES ($workspaceId, $documentId, $branchId, $headCommitId, $updatedAtUtc);
                    """;
                docBranchCmd.Parameters.AddWithValue("$workspaceId", workspaceId);
                docBranchCmd.Parameters.AddWithValue("$documentId", documentId);
                docBranchCmd.Parameters.AddWithValue("$branchId", newBranchId);
                docBranchCmd.Parameters.AddWithValue("$headCommitId", fromCommitId);
                docBranchCmd.Parameters.AddWithValue("$updatedAtUtc", now.ToString("O"));
                await docBranchCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO branches (workspace_id, branch_id, head_commit_id, updated_at_utc)
                    VALUES ($workspaceId, $branchId, $headCommitId, $updatedAtUtc)
                    ON CONFLICT (workspace_id, branch_id)
                    DO UPDATE SET
                        head_commit_id = excluded.head_commit_id,
                        updated_at_utc = excluded.updated_at_utc;
                    """;
                cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
                cmd.Parameters.AddWithValue("$branchId", newBranchId);
                cmd.Parameters.AddWithValue("$headCommitId", fromCommitId);
                cmd.Parameters.AddWithValue("$updatedAtUtc", now.ToString("O"));
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return new BranchPointer(workspaceId, newBranchId, fromCommitId, now);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<RestoreResult> RollbackBranchAsync(
        string workspaceId,
        string branchId,
        string targetCommitId,
        CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = conn.BeginTransaction(deferred: false);

            var documentId = await EnsureCommitExistsAndGetDocumentIdAsync(conn, tx, workspaceId, targetCommitId, ct);
            var restored = await ReconstructInternalAsync(conn, tx, workspaceId, targetCommitId, ct);

            await UpsertBranchPointerAsync(conn, tx, workspaceId, documentId, branchId, targetCommitId, DateTimeOffset.UtcNow, ct);
            await tx.CommitAsync(ct);

            return restored;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<RestoreResult> ReconstructStateAsync(
        string workspaceId,
        string commitId,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        return await ReconstructInternalAsync(conn, null, workspaceId, commitId, ct);
    }

    public async Task<CommitMetadata?> GetCommitMetadataAsync(
        string workspaceId,
        string commitId,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT commit_id, workspace_id, document_id, parent_commit_id,
                   is_keyframe, depth_from_keyframe, content_sha256,
                   author, message, tool_trace_json, created_at_utc
            FROM commits
            WHERE workspace_id = $workspaceId AND commit_id = $commitId
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
        cmd.Parameters.AddWithValue("$commitId", commitId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return new CommitMetadata(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt32(4) == 1,
            reader.GetInt32(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            DateTimeOffset.Parse(reader.GetString(10)));
    }

    public async Task<string?> GetBranchHeadCommitIdAsync(
        string workspaceId,
        string branchId,
        CancellationToken ct = default,
        string? documentId = null)
    {
        await using var conn = await OpenConnectionAsync(ct);

        if (!string.IsNullOrWhiteSpace(documentId))
        {
            await using var docCmd = conn.CreateCommand();
            docCmd.CommandText = """
                SELECT head_commit_id
                FROM document_branches
                WHERE workspace_id = $workspaceId AND document_id = $documentId AND branch_id = $branchId
                LIMIT 1;
                """;
            docCmd.Parameters.AddWithValue("$workspaceId", workspaceId);
            docCmd.Parameters.AddWithValue("$documentId", documentId);
            docCmd.Parameters.AddWithValue("$branchId", branchId);
            var docScalar = await docCmd.ExecuteScalarAsync(ct);
            if (docScalar is string ds) return ds;
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT head_commit_id
            FROM branches
            WHERE workspace_id = $workspaceId AND branch_id = $branchId
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
        cmd.Parameters.AddWithValue("$branchId", branchId);

        var scalar = await cmd.ExecuteScalarAsync(ct);
        return scalar is string s ? s : null;
    }

    public async Task<(string BaseCommitId, string TargetCommitId, IReadOnlyList<JsonPatchOp> Ops)> ComputeCommitDiffAsync(
        string workspaceId,
        string baseCommitId,
        string targetCommitId,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);

        var baseRestore = await ReconstructInternalAsync(conn, null, workspaceId, baseCommitId, ct);
        var targetRestore = await ReconstructInternalAsync(conn, null, workspaceId, targetCommitId, ct);

        var baseNode = JsonNode.Parse(baseRestore.SnapshotJson);
        var targetNode = JsonNode.Parse(targetRestore.SnapshotJson);
        var ops = JsonDeltaEngine.ComputeDiff(baseNode, targetNode);

        return (baseCommitId, targetCommitId, ops);
    }

    public async Task<CommitGraphSnapshot> GetCommitGraphAsync(
        string workspaceId,
        string documentId,
        int limit = 100,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);

        var branches = new List<BranchPointer>();
        await using (var dbCmd = conn.CreateCommand())
        {
            dbCmd.CommandText = """
                SELECT workspace_id, branch_id, head_commit_id, updated_at_utc
                FROM document_branches
                WHERE workspace_id = $workspaceId AND document_id = $documentId
                ORDER BY branch_id ASC;
                """;
            dbCmd.Parameters.AddWithValue("$workspaceId", workspaceId);
            dbCmd.Parameters.AddWithValue("$documentId", documentId);
            await using var reader = await dbCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                branches.Add(new BranchPointer(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    DateTimeOffset.Parse(reader.GetString(3))));
            }
        }

        if (branches.Count == 0)
        {
            await using var bCmd = conn.CreateCommand();
            bCmd.CommandText = """
                SELECT workspace_id, branch_id, head_commit_id, updated_at_utc
                FROM branches
                WHERE workspace_id = $workspaceId
                ORDER BY branch_id ASC;
                """;
            bCmd.Parameters.AddWithValue("$workspaceId", workspaceId);
            await using var reader = await bCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                branches.Add(new BranchPointer(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    DateTimeOffset.Parse(reader.GetString(3))));
            }
        }

        var commits = new List<CommitMetadata>();
        await using (var cCmd = conn.CreateCommand())
        {
            cCmd.CommandText = """
                SELECT commit_id, workspace_id, document_id, parent_commit_id,
                       is_keyframe, depth_from_keyframe, content_sha256,
                       author, message, tool_trace_json, created_at_utc
                FROM commits
                WHERE workspace_id = $workspaceId AND document_id = $documentId
                ORDER BY created_at_utc DESC
                LIMIT $limit;
                """;
            cCmd.Parameters.AddWithValue("$workspaceId", workspaceId);
            cCmd.Parameters.AddWithValue("$documentId", documentId);
            cCmd.Parameters.AddWithValue("$limit", limit);

            await using var reader = await cCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                commits.Add(new CommitMetadata(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetInt32(4) == 1,
                    reader.GetInt32(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    DateTimeOffset.Parse(reader.GetString(10))));
            }
        }

        return new CommitGraphSnapshot(branches, commits);
    }

    private static async Task<RestoreResult> ReconstructInternalAsync(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string workspaceId,
        string targetCommitId,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            WITH RECURSIVE ancestor_chain(
                commit_id, parent_commit_id, is_keyframe, payload_gzip, content_sha256, step_depth
            ) AS (
                SELECT commit_id, parent_commit_id, is_keyframe, payload_gzip, content_sha256, 0
                FROM commits
                WHERE workspace_id = $workspaceId AND commit_id = $commitId
                UNION ALL
                SELECT c.commit_id, c.parent_commit_id, c.is_keyframe, c.payload_gzip, c.content_sha256, ac.step_depth + 1
                FROM commits c
                INNER JOIN ancestor_chain ac ON c.commit_id = ac.parent_commit_id
                WHERE ac.is_keyframe = 0
                  AND c.workspace_id = $workspaceId
                  AND ac.step_depth < 1000
            )
            SELECT commit_id, is_keyframe, payload_gzip, content_sha256
            FROM ancestor_chain
            ORDER BY step_depth DESC;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
        cmd.Parameters.AddWithValue("$commitId", targetCommitId);

        JsonNode? currentDoc = null;
        string? expectedTargetSha = null;
        var deltasReplayed = 0;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var isKeyframe = reader.GetInt32(1) == 1;
            var payloadBytes = (byte[])reader.GetValue(2);
            expectedTargetSha = reader.GetString(3);

            var payloadJson = JsonDeltaEngine.DecompressUtf8(payloadBytes);
            if (isKeyframe)
            {
                currentDoc = JsonNode.Parse(payloadJson)
                    ?? throw new InvalidOperationException("Corrupted keyframe payload.");
            }
            else
            {
                if (currentDoc is null)
                {
                    throw new InvalidOperationException($"Broken commit chain: missing keyframe before '{targetCommitId}'.");
                }

                var ops = JsonDeltaEngine.DeserializePatch(payloadJson);
                currentDoc = JsonDeltaEngine.ApplyPatch(currentDoc, ops);
                deltasReplayed++;
            }
        }

        if (currentDoc is null || expectedTargetSha is null)
        {
            throw new KeyNotFoundException($"Commit '{targetCommitId}' not found in workspace '{workspaceId}'.");
        }

        var actualSha = JsonDeltaEngine.ComputeCanonicalSha256(currentDoc);
        if (!string.Equals(actualSha, expectedTargetSha, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Snapshot integrity mismatch on commit '{targetCommitId}': expected {expectedTargetSha}, got {actualSha}.");
        }

        return new RestoreResult(targetCommitId, currentDoc.ToJsonString(), deltasReplayed);
    }

    private static async Task<(string CommitId, int DepthFromKeyframe)?> GetDocumentBranchHeadInfoAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string workspaceId,
        string documentId,
        string branchId,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT c.commit_id, c.depth_from_keyframe
            FROM document_branches b
            INNER JOIN commits c ON b.head_commit_id = c.commit_id
            WHERE b.workspace_id = $workspaceId
              AND b.document_id = $documentId
              AND b.branch_id = $branchId
              AND c.document_id = $documentId;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
        cmd.Parameters.AddWithValue("$documentId", documentId);
        cmd.Parameters.AddWithValue("$branchId", branchId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return (reader.GetString(0), reader.GetInt32(1));
    }

    private static async Task<string> EnsureCommitExistsAndGetDocumentIdAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string workspaceId,
        string commitId,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT document_id FROM commits
            WHERE workspace_id = $workspaceId AND commit_id = $commitId
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
        cmd.Parameters.AddWithValue("$commitId", commitId);

        var scalar = await cmd.ExecuteScalarAsync(ct);
        if (scalar is not string docId)
        {
            throw new KeyNotFoundException($"Commit '{commitId}' does not exist in workspace '{workspaceId}'.");
        }
        return docId;
    }

    private static async Task UpsertBranchPointerAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string workspaceId,
        string documentId,
        string branchId,
        string headCommitId,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct)
    {
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO branches (workspace_id, branch_id, head_commit_id, updated_at_utc)
                VALUES ($workspaceId, $branchId, $headCommitId, $updatedAtUtc)
                ON CONFLICT (workspace_id, branch_id)
                DO UPDATE SET
                    head_commit_id = excluded.head_commit_id,
                    updated_at_utc = excluded.updated_at_utc;
                """;
            cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
            cmd.Parameters.AddWithValue("$branchId", branchId);
            cmd.Parameters.AddWithValue("$headCommitId", headCommitId);
            cmd.Parameters.AddWithValue("$updatedAtUtc", updatedAtUtc.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await UpsertDocumentBranchPointerAsync(conn, tx, workspaceId, documentId, branchId, headCommitId, updatedAtUtc, ct);
    }

    private static async Task UpsertDocumentBranchPointerAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string workspaceId,
        string documentId,
        string branchId,
        string headCommitId,
        DateTimeOffset updatedAtUtc,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO document_branches (workspace_id, document_id, branch_id, head_commit_id, updated_at_utc)
            VALUES ($workspaceId, $documentId, $branchId, $headCommitId, $updatedAtUtc)
            ON CONFLICT (workspace_id, document_id, branch_id)
            DO UPDATE SET
                head_commit_id = excluded.head_commit_id,
                updated_at_utc = excluded.updated_at_utc;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
        cmd.Parameters.AddWithValue("$documentId", documentId);
        cmd.Parameters.AddWithValue("$branchId", branchId);
        cmd.Parameters.AddWithValue("$headCommitId", headCommitId);
        cmd.Parameters.AddWithValue("$updatedAtUtc", updatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
