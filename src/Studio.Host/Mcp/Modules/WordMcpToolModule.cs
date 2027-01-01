using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.Bridge;
using Studio.Core.Mcp;
using Studio.Host.Adapters.Word;

namespace Studio.Host.Mcp.Modules;

/// <summary>
/// Product MCP tool module exposing all 7 Word document tools.
/// </summary>
public sealed class WordMcpToolModule : IMcpToolModule
{
    private static readonly Lazy<IReadOnlyList<JsonObject>> CachedTools = new(() => McpToolHelpers.ParseToolDefinitions(ToolSchemasJson));

    private readonly WordDocumentStore _wordStore;
    private readonly CanvasRpcBridge _bridge;

    public WordMcpToolModule(WordDocumentStore wordStore, CanvasRpcBridge bridge)
    {
        _wordStore = wordStore;
        _bridge = bridge;
    }

    public string ModuleId => "word";

    public IReadOnlyCollection<string> SuiteKinds => ["word", "docx"];

    public int Order => 200;

    public static IReadOnlyList<JsonObject> ToolDefinitions => CachedTools.Value;

    public IReadOnlyList<JsonObject> GetToolDefinitions() => CachedTools.Value;

    public bool CanHandle(string toolName) => toolName.StartsWith("word_", StringComparison.Ordinal);

    public async Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
    {
        var args = context.Arguments;
        object structured = context.ToolName switch
        {
            "word_inspect_outline" => await _wordStore.InspectOutlineAsync(context.DocumentId, ct),
            "word_read_blocks" => await _wordStore.ReadBlocksAsync(
                context.DocumentId,
                McpToolHelpers.GetNullableString(args, "start_block_id"),
                McpToolHelpers.GetOptionalInt(args, "max_blocks") ?? 50,
                ct),
            "word_propose_edit" => await ExecuteWordProposeEditAsync(context.WorkspaceId, context.BranchId, context.DocumentId, args, ct),
            "word_manage_comments" => await ExecuteWordCommentAsync(context.WorkspaceId, context.BranchId, context.DocumentId, args, ct),
            "word_resolve_revisions" => await ExecuteWordResolveAsync(context.WorkspaceId, context.BranchId, context.DocumentId, args, ct),
            "word_search_and_replace" => await ExecuteWordSearchAndReplaceAsync(context.WorkspaceId, context.BranchId, context.DocumentId, args, ct),
            "word_insert_structure" => await ExecuteWordInsertStructureAsync(context.WorkspaceId, context.BranchId, context.DocumentId, args, ct),
            _ => throw new InvalidOperationException($"Unknown Word MCP tool '{context.ToolName}'.")
        };

        return McpToolHelpers.OkResult(structured);
    }

    private async Task<object> ExecuteWordSearchAndReplaceAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var query = McpToolHelpers.GetRequiredString(args, "query");
        var replaceWith = McpToolHelpers.GetNullableString(args, "replace_with");
        var caseSensitive = args.TryGetProperty("case_sensitive", out var cs) && cs.ValueKind == JsonValueKind.True;
        var dryRun = !args.TryGetProperty("dry_run", out var dr) || dr.ValueKind != JsonValueKind.False;
        var author = McpToolHelpers.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolHelpers.GetNullableString(args, "commit_message");

        var (result, track) = await _wordStore.SearchAndReplaceAndTrackAsync(
            workspaceId, branchId, documentId, query, replaceWith, caseSensitive, dryRun, author, commitMessage, ct);

        if (track is not null)
        {
            await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
        }

        return new
        {
            result,
            commit_id = track?.HotCommitId,
            cold_commit_hash = track?.ColdCommitHash,
            cold_committed = track?.ColdCommitted ?? false
        };
    }

    private async Task<object> ExecuteWordInsertStructureAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var kind = McpToolHelpers.GetRequiredString(args, "kind");
        var anchorBlockId = McpToolHelpers.GetNullableString(args, "anchor_block_id");
        var position = McpToolHelpers.GetOptionalString(args, "position", "after");
        var text = McpToolHelpers.GetNullableString(args, "text");
        var author = McpToolHelpers.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolHelpers.GetNullableString(args, "commit_message");

        List<string>? items = null;
        if (args.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
        {
            items = itemsProp.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .ToList();
        }

        List<IReadOnlyList<string>>? tableRows = null;
        if (args.TryGetProperty("table_rows", out var rowsProp) && rowsProp.ValueKind == JsonValueKind.Array)
        {
            tableRows = rowsProp.EnumerateArray()
                .Where(r => r.ValueKind == JsonValueKind.Array)
                .Select(r => (IReadOnlyList<string>)r.EnumerateArray()
                    .Select(c => c.ValueKind == JsonValueKind.String ? c.GetString()! : c.ToString())
                    .ToList())
                .ToList();
        }

        var (result, track) = await _wordStore.InsertStructureAndTrackAsync(
            workspaceId,
            branchId,
            documentId,
            new WordInsertStructureRequest(kind, anchorBlockId, position, text, items, tableRows, author),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);

        return new
        {
            result,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private async Task<object> ExecuteWordProposeEditAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var blockId = McpToolHelpers.GetRequiredString(args, "block_id");
        var findText = args.TryGetProperty("find_text", out var fProp) && fProp.ValueKind == JsonValueKind.String ? fProp.GetString()! : string.Empty;
        var replaceText = args.TryGetProperty("replace_text", out var rProp) && rProp.ValueKind == JsonValueKind.String ? rProp.GetString()! : string.Empty;
        var expectedHash = McpToolHelpers.GetNullableString(args, "expected_content_hash");
        var author = McpToolHelpers.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolHelpers.GetNullableString(args, "commit_message");

        var (edit, track) = await _wordStore.ProposeEditAndTrackAsync(
            workspaceId,
            branchId,
            documentId,
            new WordProposeEditRequest(blockId, findText, replaceText, author, expectedHash),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "word_render_projection",
            new { documentId, projection = track.Projection },
            ct);

        return new
        {
            edit,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private async Task<object> ExecuteWordCommentAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var blockId = McpToolHelpers.GetRequiredString(args, "block_id");
        var commentText = McpToolHelpers.GetRequiredString(args, "comment_text");
        var anchorText = McpToolHelpers.GetNullableString(args, "anchor_text");
        var author = McpToolHelpers.GetOptionalString(args, "author", "agent:mcp");
        var initials = McpToolHelpers.GetNullableString(args, "initials");
        var commitMessage = McpToolHelpers.GetNullableString(args, "commit_message");

        var (comment, track) = await _wordStore.AddCommentAndTrackAsync(
            workspaceId,
            branchId,
            documentId,
            new WordAddCommentRequest(blockId, commentText, anchorText, author, initials),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "word_render_projection",
            new { documentId, projection = track.Projection },
            ct);

        return new
        {
            comment,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private async Task<object> ExecuteWordResolveAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var accept = args.TryGetProperty("accept", out var acceptProp) && acceptProp.ValueKind == JsonValueKind.True;
        var author = McpToolHelpers.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolHelpers.GetNullableString(args, "commit_message");
        List<string>? revisionIds = null;

        if (args.TryGetProperty("revision_ids", out var idsProp) && idsProp.ValueKind == JsonValueKind.Array)
        {
            revisionIds = idsProp.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString()))
                .Select(e => e.GetString()!)
                .ToList();
        }

        var (resolved, track) = await _wordStore.ResolveRevisionsAndTrackAsync(
            workspaceId,
            branchId,
            documentId,
            revisionIds,
            accept,
            author,
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "word_render_projection",
            new { documentId, projection = track.Projection },
            ct);

        return new
        {
            resolved,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private const string ToolSchemasJson = """
    [
      {
        "name": "word_inspect_outline",
        "title": "Inspect Word Outline and Revisions",
        "description": "Return heading outline with deterministic block_id anchors, block/table counts, pending tracked revisions, and comments.",
        "annotations": {
          "readOnlyHint": true,
          "destructiveHint": false,
          "idempotentHint": true,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "document_id": { "type": "string", "minLength": 1 }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "word_read_blocks",
        "title": "Read Word Blocks",
        "description": "Read deterministic paragraph and table cell blocks starting from an optional block_id, including inline formatting and pending revisions.",
        "annotations": {
          "readOnlyHint": true,
          "destructiveHint": false,
          "idempotentHint": true,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "document_id": { "type": "string", "minLength": 1 },
            "start_block_id": { "type": "string", "description": "Optional starting block_id such as p_001 or tbl_001_r1_c2." },
            "max_blocks": { "type": "integer", "minimum": 1, "maximum": 200, "default": 50 }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "word_propose_edit",
        "title": "Propose Tracked Word Edit",
        "description": "Propose a text edit using native OOXML Tracked Changes (w:del and w:ins) on a target block_id while preserving run formatting. Records both hot SQLite snapshot and cold Git commit.",
        "annotations": {
          "readOnlyHint": false,
          "destructiveHint": true,
          "idempotentHint": false,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "document_id": { "type": "string", "minLength": 1 },
            "block_id": { "type": "string", "minLength": 1, "description": "Target block_id from word_inspect_outline or word_read_blocks." },
            "find_text": { "type": "string", "description": "Exact anchor text to replace; empty string appends at end of paragraph." },
            "replace_text": { "type": "string", "description": "Replacement text to insert as w:ins; empty string deletes find_text." },
            "expected_content_hash": { "type": "string", "description": "Optional optimistic concurrency guard hash from word_read_blocks." },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "block_id", "find_text", "replace_text"],
          "additionalProperties": false
        }
      },
      {
        "name": "word_manage_comments",
        "title": "Add Word Review Comment",
        "description": "Attach a native OOXML review comment anchored to a block_id or specific text span inside the block.",
        "annotations": {
          "readOnlyHint": false,
          "destructiveHint": false,
          "idempotentHint": false,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "document_id": { "type": "string", "minLength": 1 },
            "block_id": { "type": "string", "minLength": 1 },
            "comment_text": { "type": "string", "minLength": 1 },
            "anchor_text": { "type": "string", "description": "Optional text span inside block_id to wrap with commentRangeStart/End." },
            "author": { "type": "string", "default": "agent:mcp" },
            "initials": { "type": "string", "maxLength": 6 },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "block_id", "comment_text"],
          "additionalProperties": false
        }
      },
      {
        "name": "word_resolve_revisions",
        "title": "Accept or Reject Word Revisions",
        "description": "Accept or reject specific revision IDs (or all pending revisions when revision_ids is omitted) and record hot/cold commits.",
        "annotations": {
          "readOnlyHint": false,
          "destructiveHint": true,
          "idempotentHint": false,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "document_id": { "type": "string", "minLength": 1 },
            "accept": { "type": "boolean", "description": "True to accept revisions, false to reject them." },
            "revision_ids": {
              "type": "array",
              "items": { "type": "string", "minLength": 1 },
              "description": "Optional list of revision IDs; omit to resolve all pending revisions."
            },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "accept"],
          "additionalProperties": false
        }
      },
      {
        "name": "word_search_and_replace",
        "title": "Batch Search and Tracked Replace in Word",
        "description": "Search paragraphs and table cells by text and optionally replace all matches using native OOXML Tracked Changes (w:del/w:ins). Set dry_run=true to search only.",
        "annotations": {
          "readOnlyHint": false,
          "destructiveHint": true,
          "idempotentHint": false,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "document_id": { "type": "string", "minLength": 1 },
            "query": { "type": "string", "minLength": 1 },
            "replace_with": { "type": "string" },
            "case_sensitive": { "type": "boolean", "default": false },
            "dry_run": { "type": "boolean", "default": true },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "query"],
          "additionalProperties": false
        }
      },
      {
        "name": "word_insert_structure",
        "title": "Insert Word Heading, Paragraph, List, or Table",
        "description": "Insert a new heading (H1-H3), paragraph, bullet list, table, or page break before/after a target block_id (or at document end) and record hot/cold commits.",
        "annotations": {
          "readOnlyHint": false,
          "destructiveHint": false,
          "idempotentHint": false,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "document_id": { "type": "string", "minLength": 1 },
            "kind": { "type": "string", "enum": ["heading1", "heading2", "heading3", "paragraph", "bullets", "table", "page_break"] },
            "anchor_block_id": { "type": "string", "description": "Optional target block_id; omit to append at end of document." },
            "position": { "type": "string", "enum": ["before", "after"], "default": "after" },
            "text": { "type": "string" },
            "items": { "type": "array", "items": { "type": "string" } },
            "table_rows": { "type": "array", "items": { "type": "array", "items": { "type": "string" } } },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "kind"],
          "additionalProperties": false
        }
      }
    ]
    """;
}
