namespace Studio.Core.GitEngine;

public static class HotGitSchema
{
    public const string InitSql = """
        PRAGMA journal_mode = WAL;
        PRAGMA synchronous = NORMAL;
        PRAGMA foreign_keys = ON;

        CREATE TABLE IF NOT EXISTS commits (
            commit_id           TEXT PRIMARY KEY,
            workspace_id        TEXT NOT NULL,
            document_id         TEXT NOT NULL,
            parent_commit_id    TEXT NULL REFERENCES commits(commit_id),
            is_keyframe         INTEGER NOT NULL CHECK (is_keyframe IN (0, 1)),
            depth_from_keyframe INTEGER NOT NULL CHECK (depth_from_keyframe >= 0),
            payload_gzip        BLOB NOT NULL,
            content_sha256      TEXT NOT NULL,
            author              TEXT NOT NULL,
            message             TEXT NOT NULL,
            tool_trace_json     TEXT NULL,
            created_at_utc      TEXT NOT NULL
        );

        CREATE INDEX IF NOT EXISTS idx_commits_ws_doc_created
            ON commits (workspace_id, document_id, created_at_utc DESC);

        CREATE INDEX IF NOT EXISTS idx_commits_ws_parent
            ON commits (workspace_id, parent_commit_id);

        CREATE TABLE IF NOT EXISTS branches (
            workspace_id        TEXT NOT NULL,
            branch_id           TEXT NOT NULL,
            head_commit_id      TEXT NOT NULL REFERENCES commits(commit_id),
            updated_at_utc      TEXT NOT NULL,
            PRIMARY KEY (workspace_id, branch_id)
        );

        CREATE TABLE IF NOT EXISTS document_branches (
            workspace_id        TEXT NOT NULL,
            document_id         TEXT NOT NULL,
            branch_id           TEXT NOT NULL,
            head_commit_id      TEXT NOT NULL REFERENCES commits(commit_id),
            updated_at_utc      TEXT NOT NULL,
            PRIMARY KEY (workspace_id, document_id, branch_id)
        );
        """;
}

public sealed record CommitMetadata(
    string CommitId,
    string WorkspaceId,
    string DocumentId,
    string? ParentCommitId,
    bool IsKeyframe,
    int DepthFromKeyframe,
    string ContentSha256,
    string Author,
    string Message,
    string? ToolTraceJson,
    DateTimeOffset CreatedAtUtc);

public sealed record BranchPointer(
    string WorkspaceId,
    string BranchId,
    string HeadCommitId,
    DateTimeOffset UpdatedAtUtc);

public sealed record CommitResult(
    CommitMetadata Commit,
    bool PromotedToKeyframe,
    int StoredBytes);

public sealed record RestoreResult(
    string CommitId,
    string SnapshotJson,
    int DeltasReplayed);

public sealed record CommitGraphSnapshot(
    IReadOnlyList<BranchPointer> Branches,
    IReadOnlyList<CommitMetadata> Commits);
