using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.Bridge;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Host.Adapters.Word;

namespace Studio.Host.Mcp;

/// <summary>
/// Word MCP tool module providing all 11 Word tools (7 base + 4 WordDeepEngine tools) for the <c>/mcp/word</c> suite.
/// </summary>
public sealed class WordMcpToolModule : IMcpToolModule
{
    private static readonly Lazy<JsonArray> CachedTools = new(() => McpToolResultHelper.ParseToolArray(ToolsJson, "word"));

    private static readonly HashSet<string> SupportedTools = new(StringComparer.Ordinal)
    {
        "word_inspect_outline",
        "word_read_blocks",
        "word_propose_edit",
        "word_manage_comments",
        "word_resolve_revisions",
        "word_search_and_replace",
        "word_insert_structure",
        "word_format_blocks",
        "word_manage_table",
        "word_manage_sections",
        "word_insert_media"
    };

    private readonly WordDocumentStore _wordStore;
    private readonly CanvasRpcBridge _bridge;
    private readonly ApprovalGateService _approvalGate;

    public WordMcpToolModule(
        WordDocumentStore wordStore,
        CanvasRpcBridge bridge,
        ApprovalGateService approvalGate)
    {
        _wordStore = wordStore ?? throw new ArgumentNullException(nameof(wordStore));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _approvalGate = approvalGate ?? throw new ArgumentNullException(nameof(approvalGate));
    }

    public string ModuleName => "word";
    public int Order => 40;
    public bool IsCore => false;
    public IReadOnlyCollection<string> SuiteKinds => ["word"];
    public IReadOnlyCollection<string> KindAliases => ["word", "docx"];

    public static JsonArray GetStaticToolDefinitions() => CachedTools.Value;
    public JsonArray GetToolDefinitions() => CachedTools.Value;

    public bool CanHandle(string toolName) => SupportedTools.Contains(toolName);

    public async Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
    {
        var toolName = context.ToolName;
        var workspaceId = context.WorkspaceId;
        var branchId = context.BranchId;
        var documentId = context.DocumentId;
        var args = context.Arguments;
        var approvalId = context.ApprovalId;

        var deepResult = await TryExecuteWordDeepToolAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
        if (deepResult is not null)
        {
            return deepResult;
        }

        object structured = toolName switch
        {
            "word_inspect_outline" => await _wordStore.InspectOutlineAsync(documentId, ct),
            "word_read_blocks" => await _wordStore.ReadBlocksAsync(
                documentId,
                McpToolResultHelper.GetNullableString(args, "start_block_id"),
                args.TryGetProperty("max_blocks", out var maxProp) && maxProp.TryGetInt32(out var maxVal) ? maxVal : 50,
                ct),
            "word_propose_edit" => await ExecuteWordProposeEditAsync(workspaceId, branchId, documentId, args, ct),
            "word_manage_comments" => await ExecuteWordCommentAsync(workspaceId, branchId, documentId, args, ct),
            "word_resolve_revisions" => await ExecuteWordResolveAsync(workspaceId, branchId, documentId, args, ct),
            "word_search_and_replace" => await ExecuteWordSearchAndReplaceAsync(workspaceId, branchId, documentId, args, ct),
            "word_insert_structure" => await ExecuteWordInsertStructureAsync(workspaceId, branchId, documentId, args, ct),
            _ => throw new InvalidOperationException($"Unknown Word MCP tool '{toolName}'.")
        };

        return McpToolResultHelper.OkResult(structured);
    }

    private async Task<CallToolResult?> TryExecuteWordDeepToolAsync(
        string toolName,
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        string approvalId,
        CancellationToken ct)
    {
        switch (toolName)
        {
            case "word_format_blocks":
            {
                var blockIds = McpToolResultHelper.ParseStringArray(args, "block_ids")
                    ?? throw new ArgumentException("Missing required array argument 'block_ids'.");
                var req = new WordFormatBlocksRequest(
                    BlockIds: blockIds,
                    StyleId: McpToolResultHelper.GetNullableString(args, "style_id"),
                    Alignment: McpToolResultHelper.GetNullableString(args, "alignment"),
                    ListKind: McpToolResultHelper.GetNullableString(args, "list_kind"),
                    ListLevel: McpToolResultHelper.GetOptionalInt(args, "list_level"),
                    Bold: McpToolResultHelper.GetOptionalBool(args, "bold"),
                    Italic: McpToolResultHelper.GetOptionalBool(args, "italic"),
                    Underline: McpToolResultHelper.GetOptionalBool(args, "underline"),
                    Strike: McpToolResultHelper.GetOptionalBool(args, "strike"),
                    FontSizePt: McpToolResultHelper.GetOptionalDouble(args, "font_size_pt"),
                    ColorHex: McpToolResultHelper.GetNullableString(args, "color_hex"),
                    FontName: McpToolResultHelper.GetNullableString(args, "font_name"),
                    ShadingHex: McpToolResultHelper.GetNullableString(args, "shading_hex"),
                    SpaceBeforePt: McpToolResultHelper.GetOptionalDouble(args, "space_before_pt"),
                    SpaceAfterPt: McpToolResultHelper.GetOptionalDouble(args, "space_after_pt"),
                    LineSpacing: McpToolResultHelper.GetOptionalDouble(args, "line_spacing"),
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await _wordStore.FormatBlocksAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
                return McpToolResultHelper.OkResult(new
                {
                    result,
                    commit_id = track.HotCommitId,
                    cold_commit_hash = track.ColdCommitHash,
                    cold_committed = track.ColdCommitted
                });
            }
            case "word_manage_table":
            {
                var action = McpToolResultHelper.GetRequiredString(args, "action").Trim().ToLowerInvariant();
                if (action == "delete_table")
                {
                    var rawArgs = args.GetRawText();
                    var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                                   _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                    if (!approved)
                    {
                        var tblLabel = McpToolResultHelper.GetNullableString(args, "table_id") ?? "tbl_001";
                        var ticket = _approvalGate.CreatePending(
                            workspaceId,
                            documentId,
                            toolName,
                            "destructive_table_delete",
                            $"Delete table '{tblLabel}' from '{documentId}'",
                            rawArgs);

                        await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                        return McpToolResultHelper.ApprovalRequiredResult(ticket);
                    }
                }

                var req = new WordManageTableRequest(
                    Action: action,
                    TableId: McpToolResultHelper.GetNullableString(args, "table_id"),
                    RowIndex: McpToolResultHelper.GetOptionalInt(args, "row_index"),
                    ColumnIndex: McpToolResultHelper.GetOptionalInt(args, "column_index"),
                    EndRowIndex: McpToolResultHelper.GetOptionalInt(args, "end_row_index"),
                    EndColumnIndex: McpToolResultHelper.GetOptionalInt(args, "end_column_index"),
                    CellText: McpToolResultHelper.GetNullableString(args, "cell_text"),
                    RowValues: McpToolResultHelper.ParseStringArray(args, "row_values"),
                    ColumnValues: McpToolResultHelper.ParseStringArray(args, "column_values"),
                    BorderColorHex: McpToolResultHelper.GetNullableString(args, "border_color_hex"),
                    HeaderFillHex: McpToolResultHelper.GetNullableString(args, "header_fill_hex"),
                    BoldHeader: McpToolResultHelper.GetOptionalBool(args, "bold_header"),
                    ColumnWidthsIn: McpToolResultHelper.ParseDoubleArray(args, "column_widths_in"),
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await _wordStore.ManageTableAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                if (track is not null)
                {
                    await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
                }

                return McpToolResultHelper.OkResult(new
                {
                    result,
                    commit_id = track?.HotCommitId,
                    cold_commit_hash = track?.ColdCommitHash,
                    cold_committed = track?.ColdCommitted ?? false
                });
            }
            case "word_manage_sections":
            {
                var action = McpToolResultHelper.GetRequiredString(args, "action").Trim().ToLowerInvariant();
                if (action == "delete_blocks")
                {
                    var rawArgs = args.GetRawText();
                    var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                                   _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                    if (!approved)
                    {
                        var ids = McpToolResultHelper.ParseStringArray(args, "delete_block_ids") ?? [];
                        var ticket = _approvalGate.CreatePending(
                            workspaceId,
                            documentId,
                            toolName,
                            "destructive_block_delete",
                            $"Delete {ids.Count} block(s)/table(s) ({string.Join(", ", ids)}) from '{documentId}'",
                            rawArgs);

                        await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                        return McpToolResultHelper.ApprovalRequiredResult(ticket);
                    }
                }

                Dictionary<string, string>? templateValues = null;
                if (args.TryGetProperty("template_values", out var tvProp) && tvProp.ValueKind == JsonValueKind.Object)
                {
                    templateValues = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var prop in tvProp.EnumerateObject())
                    {
                        templateValues[prop.Name] = prop.Value.ValueKind == JsonValueKind.String
                            ? prop.Value.GetString() ?? string.Empty
                            : prop.Value.ToString();
                    }
                }

                var req = new WordManageSectionsRequest(
                    Action: action,
                    HeaderText: McpToolResultHelper.GetNullableString(args, "header_text"),
                    FooterText: McpToolResultHelper.GetNullableString(args, "footer_text"),
                    IncludePageNumber: McpToolResultHelper.GetOptionalBool(args, "include_page_number"),
                    PageSize: McpToolResultHelper.GetNullableString(args, "page_size"),
                    Orientation: McpToolResultHelper.GetNullableString(args, "orientation"),
                    MarginTopIn: McpToolResultHelper.GetOptionalDouble(args, "margin_top_in"),
                    MarginBottomIn: McpToolResultHelper.GetOptionalDouble(args, "margin_bottom_in"),
                    MarginLeftIn: McpToolResultHelper.GetOptionalDouble(args, "margin_left_in"),
                    MarginRightIn: McpToolResultHelper.GetOptionalDouble(args, "margin_right_in"),
                    Title: McpToolResultHelper.GetNullableString(args, "title"),
                    Subject: McpToolResultHelper.GetNullableString(args, "subject"),
                    Creator: McpToolResultHelper.GetNullableString(args, "creator"),
                    Keywords: McpToolResultHelper.GetNullableString(args, "keywords"),
                    DeleteBlockIds: McpToolResultHelper.ParseStringArray(args, "delete_block_ids"),
                    CommentId: McpToolResultHelper.GetNullableString(args, "comment_id"),
                    ReplyText: McpToolResultHelper.GetNullableString(args, "reply_text"),
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"),
                    SourceHeadingBlockId: McpToolResultHelper.GetNullableString(args, "source_heading_block_id"),
                    TargetHeadingBlockId: McpToolResultHelper.GetNullableString(args, "target_heading_block_id"),
                    Position: McpToolResultHelper.GetNullableString(args, "position"),
                    CommentActionMode: McpToolResultHelper.GetNullableString(args, "comment_action_mode"),
                    ReplacementText: McpToolResultHelper.GetNullableString(args, "replacement_text"),
                    ResolveComment: McpToolResultHelper.GetOptionalBool(args, "resolve_comment"),
                    TemplateValues: templateValues);

                var (result, track) = await _wordStore.ManageSectionsAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                if (track is not null)
                {
                    await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
                }

                return McpToolResultHelper.OkResult(new
                {
                    result,
                    commit_id = track?.HotCommitId,
                    cold_commit_hash = track?.ColdCommitHash,
                    cold_committed = track?.ColdCommitted ?? false
                });
            }
            case "word_insert_media":
            {
                var req = new WordInsertMediaRequest(
                    Base64Data: McpToolResultHelper.GetRequiredString(args, "base64_data"),
                    ContentType: McpToolResultHelper.GetNullableString(args, "content_type"),
                    AnchorBlockId: McpToolResultHelper.GetNullableString(args, "anchor_block_id"),
                    Position: McpToolResultHelper.GetOptionalString(args, "position", "after"),
                    WidthIn: McpToolResultHelper.GetOptionalDouble(args, "width_in"),
                    HeightIn: McpToolResultHelper.GetOptionalDouble(args, "height_in"),
                    AltText: McpToolResultHelper.GetNullableString(args, "alt_text"),
                    Caption: McpToolResultHelper.GetNullableString(args, "caption"),
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await _wordStore.InsertMediaAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
                return McpToolResultHelper.OkResult(new
                {
                    result,
                    commit_id = track.HotCommitId,
                    cold_commit_hash = track.ColdCommitHash,
                    cold_committed = track.ColdCommitted
                });
            }
            default:
                return null;
        }
    }

    private async Task<object> ExecuteWordSearchAndReplaceAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var query = McpToolResultHelper.GetRequiredString(args, "query");
        var replaceWith = McpToolResultHelper.GetNullableString(args, "replace_with");
        var caseSensitive = args.TryGetProperty("case_sensitive", out var cs) && cs.ValueKind == JsonValueKind.True;
        var dryRun = !args.TryGetProperty("dry_run", out var dr) || dr.ValueKind != JsonValueKind.False;
        var author = McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");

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
        var kind = McpToolResultHelper.GetRequiredString(args, "kind");
        var anchorBlockId = McpToolResultHelper.GetNullableString(args, "anchor_block_id");
        var position = McpToolResultHelper.GetOptionalString(args, "position", "after");
        var text = McpToolResultHelper.GetNullableString(args, "text");
        var author = McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");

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
        var blockId = McpToolResultHelper.GetRequiredString(args, "block_id");
        var findText = args.TryGetProperty("find_text", out var fProp) && fProp.ValueKind == JsonValueKind.String ? fProp.GetString()! : string.Empty;
        var replaceText = args.TryGetProperty("replace_text", out var rProp) && rProp.ValueKind == JsonValueKind.String ? rProp.GetString()! : string.Empty;
        var expectedHash = McpToolResultHelper.GetNullableString(args, "expected_content_hash");
        var author = McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");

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
        var blockId = McpToolResultHelper.GetRequiredString(args, "block_id");
        var commentText = McpToolResultHelper.GetRequiredString(args, "comment_text");
        var anchorText = McpToolResultHelper.GetNullableString(args, "anchor_text");
        var author = McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp");
        var initials = McpToolResultHelper.GetNullableString(args, "initials");
        var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");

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
        var author = McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");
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

    private const string ToolsJson = """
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
      },
      {
        "name": "word_format_blocks",
        "title": "Format Word Paragraphs, Headings, Lists, and Runs",
        "description": "Apply paragraph-level and run-level formatting to one or more block_id anchors (Heading1-Heading6/Normal style, alignment, native bullet/decimal lists, spacing, shading, bold, italic, underline, strike, font family/size, text color) and record hot/cold commits.",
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
            "block_ids": {
              "type": "array",
              "minItems": 1,
              "items": { "type": "string", "minLength": 1 },
              "description": "Target block_id values such as ['p_001', 'p_002'] or table cell IDs."
            },
            "style_id": { "type": "string", "description": "Optional paragraph style ID such as Heading1, Heading2, Heading3, or Normal." },
            "alignment": { "type": "string", "enum": ["left", "center", "right", "justify"] },
            "list_kind": { "type": "string", "enum": ["bullet", "decimal", "none"] },
            "list_level": { "type": "integer", "minimum": 0, "maximum": 8 },
            "bold": { "type": "boolean" },
            "italic": { "type": "boolean" },
            "underline": { "type": "boolean" },
            "strike": { "type": "boolean" },
            "font_size_pt": { "type": "number", "minimum": 6, "maximum": 96 },
            "color_hex": { "type": "string", "description": "Hex text color such as #0B57D0." },
            "font_name": { "type": "string", "description": "Font family name applied to ASCII/EastAsia/HighAnsi." },
            "shading_hex": { "type": "string", "description": "Paragraph background shading hex such as #F0F4F9." },
            "space_before_pt": { "type": "number", "minimum": 0, "maximum": 200 },
            "space_after_pt": { "type": "number", "minimum": 0, "maximum": 200 },
            "line_spacing": { "type": "number", "minimum": 0.8, "maximum": 3.0 },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "block_ids"],
          "additionalProperties": false
        }
      },
      {
        "name": "word_manage_table",
        "title": "Manage Word Tables (Inspect, Rows, Columns, Cells, Merge, Style, Delete)",
        "description": "Inspect or deeply edit native OOXML Word tables: add/delete rows or columns, update cell text, merge cell rectangles (GridSpan/VerticalMerge), apply borders/header shading/column widths, or delete a table. Action 'delete_table' triggers SEP-2322 human approval.",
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
            "action": {
              "type": "string",
              "enum": ["inspect", "add_row", "delete_row", "add_column", "delete_column", "update_cell", "merge_cells", "style_table", "delete_table"]
            },
            "table_id": { "type": "string", "description": "Target table ID like tbl_001 (defaults to tbl_001 when omitted)." },
            "row_index": { "type": "integer", "minimum": 1 },
            "column_index": { "type": "integer", "minimum": 1 },
            "end_row_index": { "type": "integer", "minimum": 1 },
            "end_column_index": { "type": "integer", "minimum": 1 },
            "cell_text": { "type": "string" },
            "row_values": { "type": "array", "items": { "type": "string" } },
            "column_values": { "type": "array", "items": { "type": "string" } },
            "border_color_hex": { "type": "string" },
            "header_fill_hex": { "type": "string" },
            "bold_header": { "type": "boolean" },
            "column_widths_in": { "type": "array", "items": { "type": "number", "minimum": 0.25 } },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "action"],
          "additionalProperties": false
        }
      },
      {
        "name": "word_manage_sections",
        "title": "Manage Word Sections, Headers/Footers, Properties, Block Deletion, Comments, and Markdown Export",
        "description": "Inspect or edit document-level settings and lifecycle: headers/footers with native PAGE numbering, page setup (A4/Letter/Legal, orientation, margins), metadata properties, delete blocks/tables (triggers SEP-2322 human approval), reply/delete comments, or export clean Markdown.",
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
            "action": {
              "type": "string",
              "enum": ["inspect", "export_markdown", "set_header_footer", "set_page_setup", "set_properties", "delete_blocks", "delete_comment", "reply_comment", "reorder_section", "apply_comment_edit", "inspect_placeholders", "fill_template"]
            },
            "header_text": { "type": "string" },
            "footer_text": { "type": "string" },
            "include_page_number": { "type": "boolean" },
            "page_size": { "type": "string", "enum": ["a4", "letter", "legal"] },
            "orientation": { "type": "string", "enum": ["portrait", "landscape"] },
            "margin_top_in": { "type": "number", "minimum": 0.1, "maximum": 4.0 },
            "margin_bottom_in": { "type": "number", "minimum": 0.1, "maximum": 4.0 },
            "margin_left_in": { "type": "number", "minimum": 0.1, "maximum": 4.0 },
            "margin_right_in": { "type": "number", "minimum": 0.1, "maximum": 4.0 },
            "title": { "type": "string" },
            "subject": { "type": "string" },
            "creator": { "type": "string" },
            "keywords": { "type": "string" },
            "delete_block_ids": {
              "type": "array",
              "items": { "type": "string", "minLength": 1 },
              "description": "Block or table IDs to delete (e.g. ['p_003', 'tbl_001']). Triggers SEP-2322 approval."
            },
            "comment_id": { "type": "string" },
            "reply_text": { "type": "string" },
            "source_heading_block_id": { "type": "string", "description": "Source heading block_id for action='reorder_section'." },
            "target_heading_block_id": { "type": "string", "description": "Target heading block_id for action='reorder_section'." },
            "position": { "type": "string", "enum": ["before", "after"] },
            "comment_action_mode": { "type": "string", "enum": ["adopt", "rewrite"] },
            "replacement_text": { "type": "string", "description": "Optional explicit replacement text for action='apply_comment_edit'." },
            "resolve_comment": { "type": "boolean" },
            "template_values": { "type": "object", "additionalProperties": { "type": "string" }, "description": "Key-value map for action='fill_template'." },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "action"],
          "additionalProperties": false
        }
      },
      {
        "name": "word_insert_media",
        "title": "Insert Embedded Image into Word Document",
        "description": "Insert a Base64-encoded PNG or JPEG image (<= 15 MB) as an inline OOXML Drawing with optional aspect-preserving width/height, alt text, and caption paragraph, anchored before/after a target block_id.",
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
            "base64_data": { "type": "string", "minLength": 1, "description": "Raw Base64 or data URL of PNG/JPEG image." },
            "content_type": { "type": "string", "description": "Optional MIME hint such as image/png or image/jpeg." },
            "anchor_block_id": { "type": "string", "description": "Optional block_id to insert before/after; omit to append." },
            "position": { "type": "string", "enum": ["before", "after"], "default": "after" },
            "width_in": { "type": "number", "minimum": 0.25, "maximum": 6.5 },
            "height_in": { "type": "number", "minimum": 0.2, "maximum": 9.0 },
            "alt_text": { "type": "string" },
            "caption": { "type": "string" },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "base64_data"],
          "additionalProperties": false
        }
      }
    ]
    """;
}
