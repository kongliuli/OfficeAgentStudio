using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.Bridge;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;

namespace Studio.Host.Mcp;

/// <summary>
/// PowerPoint MCP tool module providing all 13 PPT tools (7 base + 6 deep PPT tools) for the <c>/mcp/ppt</c> suite.
/// </summary>
public sealed class PptMcpToolModule : IMcpToolModule
{
    private static readonly Lazy<JsonArray> CachedTools = new(() => McpToolResultHelper.ParseToolArray(ToolsJson, "ppt"));

    private static readonly HashSet<string> SupportedTools = new(StringComparer.Ordinal)
    {
        "ppt_inspect_deck",
        "ppt_read_slide",
        "ppt_edit_slide_content",
        "ppt_manage_slides",
        "ppt_audit_layout",
        "ppt_read_slides_batch",
        "ppt_search_and_replace",
        "ppt_create_slide",
        "ppt_manage_shapes",
        "ppt_manage_media",
        "ppt_manage_tables_and_charts",
        "ppt_manage_theme",
        "ppt_generate_deck_from_outline"
    };

    private readonly PptDocumentStore _pptStore;
    private readonly CanvasRpcBridge _bridge;
    private readonly ApprovalGateService _approvalGate;

    public PptMcpToolModule(
        PptDocumentStore pptStore,
        CanvasRpcBridge bridge,
        ApprovalGateService approvalGate)
    {
        _pptStore = pptStore ?? throw new ArgumentNullException(nameof(pptStore));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _approvalGate = approvalGate ?? throw new ArgumentNullException(nameof(approvalGate));
    }

    public string ModuleName => "ppt";
    public int Order => 60;
    public bool IsCore => false;
    public IReadOnlyCollection<string> SuiteKinds => ["ppt"];
    public IReadOnlyCollection<string> KindAliases => ["ppt", "pptx", "slides"];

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

        var deepResult = await TryExecutePptDeepToolAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
        if (deepResult is not null)
        {
            return deepResult;
        }

        if (toolName == "ppt_manage_slides")
        {
            var action = McpToolResultHelper.GetRequiredString(args, "action");
            if (action.Equals("delete_slide", StringComparison.OrdinalIgnoreCase))
            {
                var rawArgs = args.GetRawText();
                var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                               _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                if (!approved)
                {
                    var delNum = args.TryGetProperty("delete_slide_number", out var dp) && dp.TryGetInt32(out var dn) ? dn : 0;
                    var ticket = _approvalGate.CreatePending(
                        workspaceId,
                        documentId,
                        toolName,
                        "destructive_slide_delete",
                        $"Delete slide #{delNum} from presentation '{documentId}'",
                        rawArgs);

                    await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                    return McpToolResultHelper.ApprovalRequiredResult(ticket);
                }
            }
        }

        object structured = toolName switch
        {
            "ppt_inspect_deck" => await _pptStore.InspectDeckAsync(documentId, ct),
            "ppt_read_slide" => await ExecutePptReadSlideAsync(workspaceId, documentId, args, ct),
            "ppt_edit_slide_content" => await ExecutePptEditSlideAsync(workspaceId, branchId, documentId, args, ct),
            "ppt_manage_slides" => await ExecutePptManageSlidesAsync(workspaceId, branchId, documentId, args, ct),
            "ppt_audit_layout" => await _pptStore.AuditLayoutAsync(documentId, ct),
            "ppt_read_slides_batch" => await ExecutePptReadSlidesBatchAsync(documentId, args, ct),
            "ppt_search_and_replace" => await ExecutePptSearchAndReplaceAsync(workspaceId, branchId, documentId, args, ct),
            _ => throw new InvalidOperationException($"Unknown PPT MCP tool '{toolName}'.")
        };

        return McpToolResultHelper.OkResult(structured);
    }

    private async Task<CallToolResult?> TryExecutePptDeepToolAsync(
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
            case "ppt_create_slide":
            {
                var req = new PptCreateSlideRequest(
                    LayoutName: McpToolResultHelper.GetNullableString(args, "layout_name"),
                    InsertAtSlideNumber: McpToolResultHelper.GetOptionalInt(args, "insert_at_slide_number"),
                    Title: McpToolResultHelper.GetNullableString(args, "title"),
                    Body: McpToolResultHelper.GetNullableString(args, "body"),
                    Subtitle: McpToolResultHelper.GetNullableString(args, "subtitle"),
                    NotesText: McpToolResultHelper.GetNullableString(args, "notes_text"),
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));
                var (result, track) = await _pptStore.CreateSlideFromLayoutAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(
                    workspaceId,
                    "ppt_render_deck",
                    new { documentId, projection = track.Projection, focusSlide = result.SlideNumber },
                    ct);

                return McpToolResultHelper.OkResult(new
                {
                    result,
                    commit_id = track.HotCommitId,
                    cold_commit_hash = track.ColdCommitHash,
                    cold_committed = track.ColdCommitted
                });
            }
            case "ppt_manage_shapes":
            {
                var slideNum = McpToolResultHelper.GetOptionalInt(args, "slide_number")
                    ?? throw new ArgumentException("Missing required integer argument 'slide_number'.");
                var action = McpToolResultHelper.GetRequiredString(args, "action").Trim().ToLowerInvariant();

                if (action is "delete" or "clear_all")
                {
                    var rawArgs = args.GetRawText();
                    var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                                   _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                    if (!approved)
                    {
                        var shapeLabel = McpToolResultHelper.GetNullableString(args, "shape_id") ?? "all shapes";
                        var reason = action == "clear_all" ? "destructive_clear_slide" : "destructive_shape_delete";
                        var ticket = _approvalGate.CreatePending(
                            workspaceId,
                            documentId,
                            toolName,
                            reason,
                            $"Execute '{action}' ({shapeLabel}) on slide #{slideNum} of '{documentId}'",
                            rawArgs);

                        await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                        return McpToolResultHelper.ApprovalRequiredResult(ticket);
                    }
                }

                var req = new PptManageShapesRequest(
                    SlideNumber: slideNum,
                    Action: action,
                    ShapeId: McpToolResultHelper.GetNullableString(args, "shape_id"),
                    ShapeKind: McpToolResultHelper.GetNullableString(args, "shape_kind"),
                    Name: McpToolResultHelper.GetNullableString(args, "name"),
                    BBox: ParseOptionalBBox(args, "bbox"),
                    Text: McpToolResultHelper.GetNullableString(args, "text"),
                    FillColorHex: McpToolResultHelper.GetNullableString(args, "fill_color_hex"),
                    BorderColorHex: McpToolResultHelper.GetNullableString(args, "border_color_hex"),
                    BorderWidthPt: McpToolResultHelper.GetOptionalDouble(args, "border_width_pt"),
                    TextColorHex: McpToolResultHelper.GetNullableString(args, "text_color_hex"),
                    FontSizePt: McpToolResultHelper.GetOptionalDouble(args, "font_size_pt"),
                    Bold: McpToolResultHelper.GetOptionalBool(args, "bold"),
                    Align: McpToolResultHelper.GetNullableString(args, "align"),
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await _pptStore.ManageShapesAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(
                    workspaceId,
                    "ppt_render_deck",
                    new { documentId, projection = track.Projection, focusSlide = slideNum, focusShapeId = result.TargetShapeId },
                    ct);

                return McpToolResultHelper.OkResult(new
                {
                    result,
                    commit_id = track.HotCommitId,
                    cold_commit_hash = track.ColdCommitHash,
                    cold_committed = track.ColdCommitted
                });
            }
            case "ppt_manage_media":
            {
                var slideNum = McpToolResultHelper.GetOptionalInt(args, "slide_number")
                    ?? throw new ArgumentException("Missing required integer argument 'slide_number'.");
                var req = new PptManageMediaRequest(
                    SlideNumber: slideNum,
                    Action: McpToolResultHelper.GetRequiredString(args, "action"),
                    Base64Data: McpToolResultHelper.GetRequiredString(args, "base64_data"),
                    ContentType: McpToolResultHelper.GetNullableString(args, "content_type"),
                    TargetShapeId: McpToolResultHelper.GetNullableString(args, "target_shape_id"),
                    BBox: ParseOptionalBBox(args, "bbox"),
                    Name: McpToolResultHelper.GetNullableString(args, "name"),
                    PreserveAspectRatio: McpToolResultHelper.GetOptionalBool(args, "preserve_aspect_ratio") ?? true,
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await _pptStore.ManageMediaAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(
                    workspaceId,
                    "ppt_render_deck",
                    new { documentId, projection = track.Projection, focusSlide = slideNum, focusShapeId = result.ShapeId },
                    ct);

                return McpToolResultHelper.OkResult(new
                {
                    result,
                    commit_id = track.HotCommitId,
                    cold_commit_hash = track.ColdCommitHash,
                    cold_committed = track.ColdCommitted
                });
            }
            case "ppt_manage_tables_and_charts":
            {
                var slideNum = McpToolResultHelper.GetOptionalInt(args, "slide_number")
                    ?? throw new ArgumentException("Missing required integer argument 'slide_number'.");
                var req = new PptManageTableOrChartRequest(
                    SlideNumber: slideNum,
                    Action: McpToolResultHelper.GetRequiredString(args, "action"),
                    TargetId: McpToolResultHelper.GetNullableString(args, "target_id"),
                    Name: McpToolResultHelper.GetNullableString(args, "name"),
                    BBox: ParseOptionalBBox(args, "bbox"),
                    Headers: McpToolResultHelper.ParseStringArray(args, "headers"),
                    Rows: McpToolResultHelper.ParseStringMatrix(args, "rows"),
                    HeaderFillHex: McpToolResultHelper.GetNullableString(args, "header_fill_hex"),
                    RowIndex: McpToolResultHelper.GetOptionalInt(args, "row_index"),
                    ColumnIndex: McpToolResultHelper.GetOptionalInt(args, "column_index"),
                    CellText: McpToolResultHelper.GetNullableString(args, "cell_text"),
                    RowValues: McpToolResultHelper.ParseStringArray(args, "row_values"),
                    ColumnValues: McpToolResultHelper.ParseStringArray(args, "column_values"),
                    ChartType: McpToolResultHelper.GetNullableString(args, "chart_type"),
                    ChartTitle: McpToolResultHelper.GetNullableString(args, "chart_title"),
                    Categories: McpToolResultHelper.ParseStringArray(args, "categories"),
                    Series: ParseChartSeries(args, "series"),
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await _pptStore.ManageTableOrChartAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                if (track is not null)
                {
                    await _bridge.TryPushEventAsync(
                        workspaceId,
                        "ppt_render_deck",
                        new { documentId, projection = track.Projection, focusSlide = slideNum, focusShapeId = result.TargetId },
                        ct);
                }

                return McpToolResultHelper.OkResult(new
                {
                    result,
                    commit_id = track?.HotCommitId,
                    cold_commit_hash = track?.ColdCommitHash,
                    cold_committed = track?.ColdCommitted ?? false
                });
            }
            case "ppt_manage_theme":
            {
                var action = McpToolResultHelper.GetOptionalString(args, "action", "get");
                Dictionary<string, string>? customColors = null;
                if (args.TryGetProperty("custom_color_scheme", out var ccProp) && ccProp.ValueKind == JsonValueKind.Object)
                {
                    customColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in ccProp.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString()))
                        {
                            customColors[p.Name] = p.Value.GetString()!;
                        }
                    }
                }

                var req = new PptManageThemeRequest(
                    Action: action,
                    PresetId: McpToolResultHelper.GetNullableString(args, "preset_id"),
                    ThemeName: McpToolResultHelper.GetNullableString(args, "theme_name"),
                    CustomColorScheme: customColors,
                    MajorFont: McpToolResultHelper.GetNullableString(args, "major_font"),
                    MinorFont: McpToolResultHelper.GetNullableString(args, "minor_font"),
                    ApplyToSlides: McpToolResultHelper.GetOptionalBool(args, "apply_to_slides") ?? true,
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await _pptStore.ManageThemeAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                if (track is not null)
                {
                    await _bridge.TryPushEventAsync(
                        workspaceId,
                        "ppt_render_deck",
                        new { documentId, projection = track.Projection },
                        ct);
                }

                return McpToolResultHelper.OkResult(new
                {
                    result,
                    commit_id = track?.HotCommitId,
                    cold_commit_hash = track?.ColdCommitHash,
                    cold_committed = track?.ColdCommitted ?? false
                });
            }
            case "ppt_generate_deck_from_outline":
            {
                var sourceText = McpToolResultHelper.GetRequiredString(args, "source_text");
                var req = new PptGenerateDeckFromOutlineRequest(
                    SourceText: sourceText,
                    DeckTitle: McpToolResultHelper.GetNullableString(args, "deck_title"),
                    Subtitle: McpToolResultHelper.GetNullableString(args, "subtitle"),
                    ThemePresetId: McpToolResultHelper.GetNullableString(args, "theme_preset_id"),
                    IncludeAgenda: McpToolResultHelper.GetOptionalBool(args, "include_agenda") ?? true,
                    IncludeSummary: McpToolResultHelper.GetOptionalBool(args, "include_summary") ?? true,
                    GenerateNotes: McpToolResultHelper.GetOptionalBool(args, "generate_notes") ?? true,
                    ReplaceExisting: McpToolResultHelper.GetOptionalBool(args, "replace_existing") ?? true,
                    MaxSlides: McpToolResultHelper.GetOptionalInt(args, "max_slides") ?? 12,
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await _pptStore.GenerateDeckFromOutlineAndTrackAsync(
                    workspaceId, branchId, documentId, req, McpToolResultHelper.GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(
                    workspaceId,
                    "ppt_render_deck",
                    new { documentId, projection = track.Projection, focusSlide = 1 },
                    ct);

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

    private Task<PptReadSlidesBatchResult> ExecutePptReadSlidesBatchAsync(string documentId, JsonElement args, CancellationToken ct)
    {
        List<int>? slideNumbers = null;
        if (args.TryGetProperty("slide_numbers", out var snProp) && snProp.ValueKind == JsonValueKind.Array)
        {
            slideNumbers = snProp.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out _))
                .Select(e => e.GetInt32())
                .ToList();
        }
        var startSlide = args.TryGetProperty("start_slide", out var ss) && ss.TryGetInt32(out var ssv) ? ssv : 1;
        int? endSlide = args.TryGetProperty("end_slide", out var es) && es.TryGetInt32(out var esv) ? esv : null;
        var includeNotes = !args.TryGetProperty("include_notes", out var inc) || inc.ValueKind != JsonValueKind.False;
        return _pptStore.ReadSlidesBatchAsync(documentId, slideNumbers, startSlide, endSlide, includeNotes, ct);
    }

    private async Task<object> ExecutePptSearchAndReplaceAsync(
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

        var (result, track) = await _pptStore.SearchAndReplaceAndTrackAsync(
            workspaceId, branchId, documentId, query, replaceWith, caseSensitive, dryRun, author, commitMessage, ct);

        if (track is not null)
        {
            await _bridge.TryPushEventAsync(workspaceId, "ppt_render_deck", new { documentId, projection = track.Projection }, ct);
        }

        return new
        {
            result,
            commit_id = track?.HotCommitId,
            cold_commit_hash = track?.ColdCommitHash,
            cold_committed = track?.ColdCommitted ?? false
        };
    }

    private async Task<object> ExecutePptReadSlideAsync(
        string workspaceId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var slideNum = args.TryGetProperty("slide_number", out var sp) && sp.TryGetInt32(out var sv) ? sv : 1;
        var detail = await _pptStore.ReadSlideAsync(documentId, slideNum, ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "ppt_focus_shape",
            new
            {
                documentId,
                slideNumber = detail.SlideNumber,
                shapeId = detail.Shapes.FirstOrDefault()?.ShapeId,
                statusLabel = $"Reading PPT slide {detail.SlideNumber}"
            },
            ct);

        return detail;
    }

    private async Task<object> ExecutePptEditSlideAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var slideNum = args.TryGetProperty("slide_number", out var sp) && sp.TryGetInt32(out var sv)
            ? sv
            : throw new ArgumentException("Missing required integer argument 'slide_number'.");

        NormalizedBBox? insertBox = ParseOptionalBBox(args, "insert_box");

        var req = new PptEditSlideRequest(
            SlideNumber: slideNum,
            ShapeId: McpToolResultHelper.GetNullableString(args, "shape_id"),
            NewText: McpToolResultHelper.GetNullableString(args, "new_text"),
            NotesText: McpToolResultHelper.GetNullableString(args, "notes_text"),
            FontSizePt: McpToolResultHelper.GetOptionalDouble(args, "font_size_pt"),
            Bold: McpToolResultHelper.GetOptionalBool(args, "bold"),
            ExpectedContentHash: McpToolResultHelper.GetNullableString(args, "expected_content_hash"),
            InsertBox: insertBox,
            InsertName: McpToolResultHelper.GetNullableString(args, "insert_name"),
            Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

        var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");
        var (edit, track) = await _pptStore.EditSlideAndTrackAsync(workspaceId, branchId, documentId, req, commitMessage, ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "ppt_render_deck",
            new { documentId, projection = track.Projection, focusSlide = slideNum, focusShapeId = edit.TargetId },
            ct);

        return new
        {
            edit,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private async Task<object> ExecutePptManageSlidesAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var action = McpToolResultHelper.GetRequiredString(args, "action");
        List<int>? slideOrder = null;
        if (args.TryGetProperty("slide_order", out var so) && so.ValueKind == JsonValueKind.Array)
        {
            slideOrder = so.EnumerateArray()
                .Where(e => e.TryGetInt32(out _))
                .Select(e => e.GetInt32())
                .ToList();
        }

        var req = new PptManageSlidesRequest(
            Action: action,
            SourceSlideNumber: McpToolResultHelper.GetOptionalInt(args, "source_slide_number"),
            InsertAtSlideNumber: McpToolResultHelper.GetOptionalInt(args, "insert_at_slide_number"),
            DeleteSlideNumber: McpToolResultHelper.GetOptionalInt(args, "delete_slide_number"),
            SlideOrder: slideOrder,
            NewTitle: McpToolResultHelper.GetNullableString(args, "new_title"),
            Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

        var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");
        var (result, track) = await _pptStore.ManageSlidesAndTrackAsync(workspaceId, branchId, documentId, req, commitMessage, ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "ppt_render_deck",
            new { documentId, projection = track.Projection },
            ct);

        return new
        {
            result,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private static NormalizedBBox? ParseOptionalBBox(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var bp) || bp.ValueKind != JsonValueKind.Object) return null;
        return new NormalizedBBox(
            bp.GetProperty("x0").GetDouble(),
            bp.GetProperty("y0").GetDouble(),
            bp.GetProperty("x1").GetDouble(),
            bp.GetProperty("y1").GetDouble());
    }

    private static List<PptChartSeriesData>? ParseChartSeries(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array) return null;
        var list = new List<PptChartSeriesData>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var serName = item.TryGetProperty("name", out var n) ? n.GetString() ?? "Series" : "Series";
            var values = item.TryGetProperty("values", out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetDouble()).ToList()
                : [];
            var colorHex = item.TryGetProperty("color_hex", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()
                : null;
            list.Add(new PptChartSeriesData(serName, values, colorHex));
        }
        return list;
    }

    private const string ToolsJson = """
    [
      {
        "name": "ppt_inspect_deck",
        "title": "Inspect PPTX Deck Outline",
        "description": "Return slide count, aspect ratio, available SlideLayouts, per-slide titles/shape counts, speaker notes presence, and layout warnings.",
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
        "name": "ppt_read_slide",
        "title": "Read PPTX Slide Shapes and Notes",
        "description": "Read a single slide's deterministic shape_id/table elements with top-left normalized [x0, y0, x1, y1] coordinates (0.0-1.0), font metadata, speaker notes, and layout warnings.",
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
            "slide_number": { "type": "integer", "minimum": 1 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "slide_number"],
          "additionalProperties": false
        }
      },
      {
        "name": "ppt_edit_slide_content",
        "title": "Edit PPTX Slide Shape, Table Cell, or Notes",
        "description": "Update an existing shape_id (e.g. s01_sh002) or table cell (s02_tbl001_r2_c3), update speaker notes, or insert a new textbox at a normalized bbox. Returns layout_warnings (overflow/overlap) and records hot/cold Git commits.",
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
            "slide_number": { "type": "integer", "minimum": 1 },
            "shape_id": { "type": "string", "description": "Target shape_id (s01_sh002) or table cell (s02_tbl001_r2_c3)." },
            "new_text": { "type": "string" },
            "notes_text": { "type": "string", "description": "When provided, updates speaker notes for this slide." },
            "font_size_pt": { "type": "number", "minimum": 6, "maximum": 144 },
            "bold": { "type": "boolean" },
            "expected_content_hash": { "type": "string" },
            "insert_box": {
              "type": "object",
              "properties": {
                "x0": { "type": "number", "minimum": 0, "maximum": 1 },
                "y0": { "type": "number", "minimum": 0, "maximum": 1 },
                "x1": { "type": "number", "minimum": 0, "maximum": 1 },
                "y1": { "type": "number", "minimum": 0, "maximum": 1 }
              },
              "required": ["x0", "y0", "x1", "y1"],
              "additionalProperties": false
            },
            "insert_name": { "type": "string" },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "slide_number"],
          "additionalProperties": false
        }
      },
      {
        "name": "ppt_manage_slides",
        "title": "Clone, Reorder, or Delete PPTX Slides",
        "description": "Clone an existing slide preserving its SlideLayout, reorder slides, or delete a slide (delete_slide triggers SEP-2322 human approval).",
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
            "action": { "type": "string", "enum": ["clone_slide", "reorder_slides", "delete_slide"] },
            "source_slide_number": { "type": "integer", "minimum": 1 },
            "insert_at_slide_number": { "type": "integer", "minimum": 1 },
            "delete_slide_number": { "type": "integer", "minimum": 1 },
            "slide_order": {
              "type": "array",
              "items": { "type": "integer", "minimum": 1 },
              "minItems": 1
            },
            "new_title": { "type": "string" },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "action"],
          "additionalProperties": false
        }
      },
      {
        "name": "ppt_audit_layout",
        "title": "Audit PPTX Layout for Overflow and Overlaps",
        "description": "Scan all slides in the presentation for estimated text overflow, shape overlaps, and unfilled placeholder text.",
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
        "name": "ppt_read_slides_batch",
        "title": "Batch Read Multiple PPTX Slides",
        "description": "Read text, titles, tables, and speaker notes from multiple slides (or the entire deck in compact mode) in one single call—ideal for summarizing large presentations.",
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
            "slide_numbers": {
              "type": "array",
              "items": { "type": "integer", "minimum": 1 },
              "description": "Optional list of 1-based slide numbers; omit to read from start_slide to end_slide."
            },
            "start_slide": { "type": "integer", "minimum": 1, "default": 1 },
            "end_slide": { "type": "integer", "minimum": 1 },
            "include_notes": { "type": "boolean", "default": true }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "ppt_search_and_replace",
        "title": "Batch Search and Replace Across PPTX Deck",
        "description": "Search text across all slides (shapes, grouped shapes, and tables) and optionally replace all occurrences in one atomic version layer. Set dry_run=true to search only.",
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
        "name": "ppt_create_slide",
        "title": "Create Slide From Layout",
        "description": "Create a new slide from a matching SlideLayout (or Title/Content fallback), fill title/subtitle/body placeholders and speaker notes, and record hot/cold Git commits.",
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
            "layout_name": { "type": "string" },
            "insert_at_slide_number": { "type": "integer", "minimum": 1 },
            "title": { "type": "string" },
            "body": { "type": "string" },
            "subtitle": { "type": "string" },
            "notes_text": { "type": "string" },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "ppt_manage_shapes",
        "title": "Add, Move, Resize, Style, Order, or Delete Shapes",
        "description": "Manage shapes on a slide including inside grouped shapes (add rect/roundRect/textbox/ellipse, move_resize, style, bring_to_front, send_to_back, delete, clear_all). delete and clear_all require SEP-2322 human approval.",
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
            "slide_number": { "type": "integer", "minimum": 1 },
            "action": {
              "type": "string",
              "enum": ["add", "move_resize", "style", "delete", "bring_to_front", "send_to_back", "clear_all"]
            },
            "shape_id": { "type": "string" },
            "shape_kind": { "type": "string", "enum": ["rect", "roundRect", "textbox", "ellipse"] },
            "name": { "type": "string" },
            "bbox": {
              "type": "object",
              "properties": {
                "x0": { "type": "number", "minimum": 0, "maximum": 1 },
                "y0": { "type": "number", "minimum": 0, "maximum": 1 },
                "x1": { "type": "number", "minimum": 0, "maximum": 1 },
                "y1": { "type": "number", "minimum": 0, "maximum": 1 }
              },
              "required": ["x0", "y0", "x1", "y1"],
              "additionalProperties": false
            },
            "text": { "type": "string" },
            "fill_color_hex": { "type": "string" },
            "border_color_hex": { "type": "string" },
            "border_width_pt": { "type": "number", "minimum": 0.25, "maximum": 20 },
            "text_color_hex": { "type": "string" },
            "font_size_pt": { "type": "number", "minimum": 6, "maximum": 144 },
            "bold": { "type": "boolean" },
            "align": { "type": "string", "enum": ["left", "center", "right", "justify"] },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "slide_number", "action"],
          "additionalProperties": false
        }
      },
      {
        "name": "ppt_manage_media",
        "title": "Insert or Replace Slide Images",
        "description": "Insert or replace an image on a slide from base64-encoded PNG/JPEG/GIF/WebP bytes (<= 10 MB; validates magic bytes, rejects external URIs) while preserving aspect ratio.",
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
            "slide_number": { "type": "integer", "minimum": 1 },
            "action": { "type": "string", "enum": ["insert", "replace"] },
            "base64_data": { "type": "string", "minLength": 1 },
            "content_type": { "type": "string" },
            "target_shape_id": { "type": "string" },
            "bbox": {
              "type": "object",
              "properties": {
                "x0": { "type": "number", "minimum": 0, "maximum": 1 },
                "y0": { "type": "number", "minimum": 0, "maximum": 1 },
                "x1": { "type": "number", "minimum": 0, "maximum": 1 },
                "y1": { "type": "number", "minimum": 0, "maximum": 1 }
              },
              "required": ["x0", "y0", "x1", "y1"],
              "additionalProperties": false
            },
            "name": { "type": "string" },
            "preserve_aspect_ratio": { "type": "boolean", "default": true },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "slide_number", "action", "base64_data"],
          "additionalProperties": false
        }
      },
      {
        "name": "ppt_manage_tables_and_charts",
        "title": "Manage Native PPTX Tables and Charts",
        "description": "Create and mutate native OpenXML tables (create_table, set_table_cell, add_table_row, delete_table_row, add_table_column, delete_table_column) and native OOXML charts (create_chart, read_chart, update_chart_data for column/bar/line/pie).",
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
            "slide_number": { "type": "integer", "minimum": 1 },
            "action": {
              "type": "string",
              "enum": [
                "create_table", "set_table_cell", "add_table_row", "delete_table_row",
                "add_table_column", "delete_table_column",
                "create_chart", "read_chart", "update_chart_data"
              ]
            },
            "target_id": { "type": "string" },
            "name": { "type": "string" },
            "bbox": {
              "type": "object",
              "properties": {
                "x0": { "type": "number", "minimum": 0, "maximum": 1 },
                "y0": { "type": "number", "minimum": 0, "maximum": 1 },
                "x1": { "type": "number", "minimum": 0, "maximum": 1 },
                "y1": { "type": "number", "minimum": 0, "maximum": 1 }
              },
              "required": ["x0", "y0", "x1", "y1"],
              "additionalProperties": false
            },
            "headers": { "type": "array", "items": { "type": "string" } },
            "rows": { "type": "array", "items": { "type": "array", "items": { "type": "string" } } },
            "header_fill_hex": { "type": "string" },
            "row_index": { "type": "integer", "minimum": 1 },
            "column_index": { "type": "integer", "minimum": 1 },
            "cell_text": { "type": "string" },
            "row_values": { "type": "array", "items": { "type": "string" } },
            "column_values": { "type": "array", "items": { "type": "string" } },
            "chart_type": { "type": "string", "enum": ["column", "bar", "line", "pie"] },
            "chart_title": { "type": "string" },
            "categories": { "type": "array", "items": { "type": "string" } },
            "series": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "values": { "type": "array", "items": { "type": "number" } },
                  "color_hex": { "type": "string" }
                },
                "required": ["name", "values"],
                "additionalProperties": false
              }
            },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "slide_number", "action"],
          "additionalProperties": false
        }
      },
      {
        "name": "ppt_manage_theme",
        "title": "Read or Switch PPTX Master Theme (ColorScheme & FontScheme)",
        "description": "Read the current ThemePart or apply a built-in professional theme preset (executive-blue, tech-cyber, emerald-finance, academic-serif, warm-amber, midnight-dark) or custom color/font scheme directly to the PPTX ThemePart (a:clrScheme / a:fontScheme) with optional slide harmonization and LayerFS commit tracking.",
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
            "action": { "type": "string", "enum": ["get", "apply_preset", "set_custom"], "default": "get" },
            "preset_id": {
              "type": "string",
              "enum": ["executive-blue", "tech-cyber", "emerald-finance", "academic-serif", "warm-amber", "midnight-dark"]
            },
            "theme_name": { "type": "string" },
            "custom_color_scheme": {
              "type": "object",
              "additionalProperties": { "type": "string" },
              "description": "Optional color overrides keyed by dk1, lt1, dk2, lt2, accent1..accent6, hlink, folHlink."
            },
            "major_font": { "type": "string" },
            "minor_font": { "type": "string" },
            "apply_to_slides": { "type": "boolean", "default": true },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "action"],
          "additionalProperties": false
        }
      },
      {
        "name": "ppt_generate_deck_from_outline",
        "title": "Generate Complete PPTX Deck From Markdown Outline or Long Document",
        "description": "Parse a Markdown outline or long document text and generate a complete multi-slide presentation (cover, agenda, metric cards, two-column comparisons, native tables, bullet slides, summary) with automatic speaker notes and theme application in one atomic LayerFS version commit.",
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
            "source_text": { "type": "string", "minLength": 1, "description": "Markdown outline (# / ## / ### / bullets / KPI pairs / tables) or long-form document text." },
            "deck_title": { "type": "string" },
            "subtitle": { "type": "string" },
            "theme_preset_id": {
              "type": "string",
              "enum": ["executive-blue", "tech-cyber", "emerald-finance", "academic-serif", "warm-amber", "midnight-dark"],
              "default": "executive-blue"
            },
            "include_agenda": { "type": "boolean", "default": true },
            "include_summary": { "type": "boolean", "default": true },
            "generate_notes": { "type": "boolean", "default": true },
            "replace_existing": { "type": "boolean", "default": true },
            "max_slides": { "type": "integer", "minimum": 3, "maximum": 25, "default": 12 },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "source_text"],
          "additionalProperties": false
        }
      }
    ]
    """;
}
