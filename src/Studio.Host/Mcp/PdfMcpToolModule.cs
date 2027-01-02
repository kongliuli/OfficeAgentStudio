using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.Bridge;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Host.Adapters.Pdf;

namespace Studio.Host.Mcp;

/// <summary>
/// PDF MCP tool module providing all 13 PDF tools (6 base + 7 deep PDF tools) for the <c>/mcp/pdf</c> suite.
/// </summary>
public sealed class PdfMcpToolModule : IMcpToolModule
{
    private static readonly Lazy<JsonArray> CachedTools = new(() => McpToolResultHelper.ParseToolArray(ToolsJson, "pdf"));

    private static readonly HashSet<string> SupportedTools = new(StringComparer.Ordinal)
    {
        "pdf_inspect_structure",
        "pdf_read_pages",
        "pdf_annotate_and_highlight",
        "pdf_fill_form_or_organize",
        "pdf_search_text",
        "pdf_extract_tables",
        "pdf_export_baked",
        "pdf_manage_pages",
        "pdf_inspect_forms",
        "pdf_render_page_image",
        "pdf_compare_documents",
        "pdf_analyze_layout_and_vision",
        "pdf_batch_fill_forms"
    };

    private readonly PdfDocumentStore _pdfStore;
    private readonly CanvasRpcBridge _bridge;
    private readonly ApprovalGateService _approvalGate;

    public PdfMcpToolModule(
        PdfDocumentStore pdfStore,
        CanvasRpcBridge bridge,
        ApprovalGateService approvalGate)
    {
        _pdfStore = pdfStore ?? throw new ArgumentNullException(nameof(pdfStore));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _approvalGate = approvalGate ?? throw new ArgumentNullException(nameof(approvalGate));
    }

    public string ModuleName => "pdf";
    public int Order => 50;
    public bool IsCore => false;
    public IReadOnlyCollection<string> SuiteKinds => ["pdf"];
    public IReadOnlyCollection<string> KindAliases => ["pdf"];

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

        var deepResult = await TryExecutePdfDeepToolAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
        if (deepResult is not null)
        {
            return deepResult;
        }

        object structured = toolName switch
        {
            "pdf_inspect_structure" => await _pdfStore.InspectStructureAsync(documentId, ct),
            "pdf_read_pages" => await ExecutePdfReadPagesAsync(workspaceId, documentId, args, ct),
            "pdf_annotate_and_highlight" => await ExecutePdfAnnotateAsync(workspaceId, branchId, documentId, args, ct),
            "pdf_fill_form_or_organize" => await ExecutePdfOrganizeAsync(workspaceId, branchId, documentId, args, ct),
            "pdf_search_text" => await ExecutePdfSearchTextAsync(documentId, args, ct),
            "pdf_extract_tables" => await ExecutePdfExtractTablesAsync(documentId, args, ct),
            _ => throw new InvalidOperationException($"Unknown PDF MCP tool '{toolName}'.")
        };

        return McpToolResultHelper.OkResult(structured);
    }

    private async Task<CallToolResult?> TryExecutePdfDeepToolAsync(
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
            case "pdf_export_baked":
            {
                var baked = await _pdfStore.ExportBakedAsync(documentId, ct);
                return McpToolResultHelper.OkResult(baked);
            }

            case "pdf_inspect_forms":
            {
                var forms = await _pdfStore.InspectFormsAsync(documentId, ct);
                return McpToolResultHelper.OkResult(forms);
            }

            case "pdf_manage_pages":
            {
                var action = McpToolResultHelper.GetRequiredString(args, "action").Trim().ToLowerInvariant();
                var overwrite = args.TryGetProperty("overwrite", out var owProp) && owProp.ValueKind == JsonValueKind.True;

                if (action == "redact" || overwrite)
                {
                    var rawArgs = args.GetRawText();
                    var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                                   _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                    if (!approved)
                    {
                        var reason = action == "redact" ? "destructive_pdf_redaction" : "destructive_pdf_overwrite";
                        var summary = action == "redact"
                            ? $"Apply physical redaction masks on PDF '{documentId}'"
                            : $"Overwrite PDF '{documentId}' with action '{action}'";
                        var ticket = _approvalGate.CreatePending(
                            workspaceId,
                            documentId,
                            toolName,
                            reason,
                            summary,
                            rawArgs);

                        await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                        return McpToolResultHelper.ApprovalRequiredResult(ticket);
                    }
                }

                List<string>? sourceIds = null;
                if (args.TryGetProperty("source_document_ids", out var srcProp) && srcProp.ValueKind == JsonValueKind.Array)
                {
                    sourceIds = srcProp.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString()))
                        .Select(e => e.GetString()!.Trim())
                        .ToList();
                }

                List<int>? pages = null;
                if (args.TryGetProperty("pages", out var pProp) && pProp.ValueKind == JsonValueKind.Array)
                {
                    pages = pProp.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out _))
                        .Select(e => e.GetInt32())
                        .ToList();
                }

                List<PdfRedactRegion>? redactRegions = null;
                if (args.TryGetProperty("redact_regions", out var rrProp) && rrProp.ValueKind == JsonValueKind.Array)
                {
                    redactRegions = [];
                    foreach (var item in rrProp.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        if (!item.TryGetProperty("page_number", out var pnProp) || !pnProp.TryGetInt32(out var pn)) continue;
                        if (!item.TryGetProperty("bbox", out var bbProp) || bbProp.ValueKind != JsonValueKind.Object) continue;

                        var bbox = new NormalizedBBox(
                            bbProp.GetProperty("x0").GetDouble(),
                            bbProp.GetProperty("y0").GetDouble(),
                            bbProp.GetProperty("x1").GetDouble(),
                            bbProp.GetProperty("y1").GetDouble());
                        redactRegions.Add(new PdfRedactRegion(pn, bbox, McpToolResultHelper.GetNullableString(item, "label")));
                    }
                }

                var req = new PdfManagePagesRequest(
                    Action: action,
                    SourceDocumentIds: sourceIds,
                    Pages: pages,
                    SplitRanges: McpToolResultHelper.GetNullableString(args, "split_ranges"),
                    RotateDegrees: args.TryGetProperty("rotate_degrees", out var rdProp) && rdProp.TryGetInt32(out var rdVal) ? rdVal : 90,
                    WatermarkText: McpToolResultHelper.GetNullableString(args, "watermark_text"),
                    WatermarkOpacity: args.TryGetProperty("watermark_opacity", out var woProp) && woProp.TryGetDouble(out var woVal) ? woVal : 0.2,
                    RedactRegions: redactRegions,
                    OutputDocumentId: McpToolResultHelper.GetNullableString(args, "output_document_id"),
                    Overwrite: overwrite,
                    Author: McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp"));

                var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");
                var managed = await _pdfStore.ManagePagesAsync(workspaceId, branchId, documentId, req, commitMessage, ct);

                if (action != "split")
                {
                    var nextOverlay = await _pdfStore.GetOverlayStateAsync(managed.DocumentId, ct);
                    await _bridge.TryPushEventAsync(
                        workspaceId,
                        "pdf_render_overlay",
                        new { documentId = managed.DocumentId, overlay = nextOverlay },
                        ct);
                }

                return McpToolResultHelper.OkResult(managed);
            }

            case "pdf_render_page_image":
            {
                var pageNumber = args.TryGetProperty("page_number", out var pProp) && pProp.TryGetInt32(out var pv)
                    ? Math.Max(1, pv)
                    : 1;

                try
                {
                    var rpcRes = await _bridge.InvokeAsync(
                        workspaceId,
                        "pdf_render_page_image",
                        args,
                        TimeSpan.FromSeconds(15),
                        ct);

                    if (!rpcRes.Ok || !rpcRes.Result.HasValue)
                    {
                        return McpToolResultHelper.OkResult(new PdfRenderPageImageResult(
                            Status: "canvas_unavailable",
                            PageNumber: pageNumber,
                            ImageBase64: null,
                            MimeType: null,
                            WidthPx: null,
                            HeightPx: null,
                            FallbackHint: rpcRes.Error ?? "Open the PDF in Studio browser UI or use pdf_read_pages / pdf_extract_tables instead."));
                    }

                    var el = rpcRes.Result.Value;
                    var status = el.TryGetProperty("status", out var stProp) && stProp.ValueKind == JsonValueKind.String
                        ? stProp.GetString() ?? "ok"
                        : "ok";

                    return McpToolResultHelper.OkResult(new PdfRenderPageImageResult(
                        Status: status,
                        PageNumber: el.TryGetProperty("page_number", out var pn) && pn.TryGetInt32(out var pnv) ? pnv : pageNumber,
                        ImageBase64: el.TryGetProperty("image_base64", out var ib) && ib.ValueKind == JsonValueKind.String ? ib.GetString() : null,
                        MimeType: el.TryGetProperty("mime_type", out var mt) && mt.ValueKind == JsonValueKind.String ? mt.GetString() : "image/png",
                        WidthPx: el.TryGetProperty("width_px", out var wp) && wp.TryGetInt32(out var wpv) ? wpv : null,
                        HeightPx: el.TryGetProperty("height_px", out var hp) && hp.TryGetInt32(out var hpv) ? hpv : null,
                        FallbackHint: el.TryGetProperty("fallback_hint", out var fh) && fh.ValueKind == JsonValueKind.String ? fh.GetString() : null));
                }
                catch (InvalidOperationException)
                {
                    return McpToolResultHelper.OkResult(new PdfRenderPageImageResult(
                        Status: "canvas_unavailable",
                        PageNumber: pageNumber,
                        ImageBase64: null,
                        MimeType: null,
                        WidthPx: null,
                        HeightPx: null,
                        FallbackHint: "Open the PDF in Studio browser UI or use pdf_read_pages / pdf_extract_tables instead."));
                }
            }

            case "pdf_compare_documents":
            {
                var baselineDocId = McpToolResultHelper.GetOptionalString(args, "baseline_document_id", documentId);
                var revisedDocId = McpToolResultHelper.GetRequiredString(args, "revised_document_id");
                var startPage = args.TryGetProperty("start_page", out var sp) && sp.TryGetInt32(out var spv) ? spv : 1;
                int? endPage = args.TryGetProperty("end_page", out var ep) && ep.TryGetInt32(out var epv) ? epv : null;
                var ignoreWs = !args.TryGetProperty("ignore_whitespace", out var iw) || iw.ValueKind != JsonValueKind.False;
                var ignoreCase = args.TryGetProperty("ignore_case", out var ic) && ic.ValueKind == JsonValueKind.True;

                var diff = await _pdfStore.CompareDocumentsAsync(
                    baselineDocId,
                    revisedDocId,
                    startPage,
                    endPage,
                    ignoreWs,
                    ignoreCase,
                    ct);

                var firstChangedPage = diff.Pages.FirstOrDefault(p => p.Changes.Count > 0);
                if (firstChangedPage is not null)
                {
                    var boxes = firstChangedPage.Changes
                        .Select(c => c.BaselineBBox ?? c.RevisedBBox)
                        .Where(b => b is not null)
                        .Take(12)
                        .ToList();
                    await _bridge.TryPushEventAsync(
                        workspaceId,
                        "pdf_focus_highlight",
                        new
                        {
                            documentId = baselineDocId,
                            pageNumber = firstChangedPage.PageNumber,
                            bboxes = boxes,
                            statusLabel = $"Compared {baselineDocId} vs {revisedDocId}: {diff.TotalChanges} diff(s)"
                        },
                        ct);
                }

                return McpToolResultHelper.OkResult(diff);
            }

            case "pdf_analyze_layout_and_vision":
            {
                var startPage = args.TryGetProperty("start_page", out var sp) && sp.TryGetInt32(out var spv) ? spv : 1;
                int? endPage = args.TryGetProperty("end_page", out var ep) && ep.TryGetInt32(out var epv) ? epv : null;
                var stripHidden = !args.TryGetProperty("strip_hidden_text", out var sh) || sh.ValueKind != JsonValueKind.False;

                var analysis = await _pdfStore.AnalyzeLayoutAndVisionAsync(documentId, startPage, endPage, stripHidden, ct);
                if (analysis.Pages.Count > 0)
                {
                    var firstPage = analysis.Pages[0];
                    var boxes = firstPage.Regions.Take(12).Select(r => r.BBox).ToList();
                    await _bridge.TryPushEventAsync(
                        workspaceId,
                        "pdf_focus_highlight",
                        new
                        {
                            documentId,
                            pageNumber = firstPage.PageNumber,
                            bboxes = boxes,
                            statusLabel = firstPage.IsScannedOrImageHeavy
                                ? $"Scanned page {firstPage.PageNumber} detected ({firstPage.Regions.Count} regions)"
                                : $"Analyzed page {firstPage.PageNumber} layout ({firstPage.Regions.Count} regions)"
                        },
                        ct);
                }

                return McpToolResultHelper.OkResult(analysis);
            }

            case "pdf_batch_fill_forms":
            {
                List<IReadOnlyDictionary<string, string>>? records = null;
                if (args.TryGetProperty("records", out var recProp) && recProp.ValueKind == JsonValueKind.Array)
                {
                    records = [];
                    foreach (var item in recProp.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var prop in item.EnumerateObject())
                        {
                            dict[prop.Name] = prop.Value.ValueKind switch
                            {
                                JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                                JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
                                _ => prop.Value.GetRawText()
                            };
                        }
                        records.Add(dict);
                    }
                }

                var csvContent = McpToolResultHelper.GetNullableString(args, "csv_content");
                Dictionary<string, string>? fieldMapping = null;
                if (args.TryGetProperty("field_mapping", out var mapProp) && mapProp.ValueKind == JsonValueKind.Object)
                {
                    fieldMapping = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var prop in mapProp.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                        {
                            fieldMapping[prop.Name] = prop.Value.GetString()!.Trim();
                        }
                    }
                }

                var outputPrefix = McpToolResultHelper.GetNullableString(args, "output_prefix");
                var fileNameField = McpToolResultHelper.GetNullableString(args, "filename_field");
                var flatten = args.TryGetProperty("flatten", out var flProp) && flProp.ValueKind == JsonValueKind.True;
                var author = McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp");
                var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");

                var batchReq = new PdfBatchFillFormsRequest(
                    Records: records,
                    CsvContent: csvContent,
                    FieldMapping: fieldMapping,
                    OutputPrefix: outputPrefix,
                    FileNameField: fileNameField,
                    Flatten: flatten,
                    Author: author);

                var batchResult = await _pdfStore.BatchFillFormsAsync(
                    workspaceId,
                    branchId,
                    documentId,
                    batchReq,
                    commitMessage,
                    ct);

                return McpToolResultHelper.OkResult(batchResult);
            }

            default:
                return null;
        }
    }

    private Task<PdfSearchResult> ExecutePdfSearchTextAsync(string documentId, JsonElement args, CancellationToken ct)
    {
        var query = McpToolResultHelper.GetRequiredString(args, "query");
        var useRegex = args.TryGetProperty("use_regex", out var rx) && rx.ValueKind == JsonValueKind.True;
        var caseSensitive = args.TryGetProperty("case_sensitive", out var cs) && cs.ValueKind == JsonValueKind.True;
        var maxResults = args.TryGetProperty("max_results", out var mr) && mr.TryGetInt32(out var mv) ? mv : 30;
        return _pdfStore.SearchTextAsync(documentId, query, useRegex, caseSensitive, maxResults, ct);
    }

    private Task<PdfExtractTablesResult> ExecutePdfExtractTablesAsync(string documentId, JsonElement args, CancellationToken ct)
    {
        var startPage = args.TryGetProperty("start_page", out var sp) && sp.TryGetInt32(out var sv) ? sv : 1;
        int? endPage = args.TryGetProperty("end_page", out var ep) && ep.TryGetInt32(out var ev) ? ev : null;
        return _pdfStore.ExtractTablesAsync(documentId, startPage, endPage, ct);
    }

    private async Task<object> ExecutePdfReadPagesAsync(
        string workspaceId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var startPage = args.TryGetProperty("start_page", out var sp) && sp.TryGetInt32(out var spVal) ? spVal : 1;
        int? endPage = args.TryGetProperty("end_page", out var ep) && ep.TryGetInt32(out var epVal) ? epVal : null;
        var stripHidden = !args.TryGetProperty("strip_hidden_text", out var sh) || sh.ValueKind != JsonValueKind.False;

        var result = await _pdfStore.ReadPagesAsync(documentId, startPage, endPage, stripHidden, ct);

        if (result.Pages.Count > 0)
        {
            var firstPage = result.Pages[0];
            var boxes = firstPage.Blocks.Take(12).Select(b => b.BBox).ToList();
            await _bridge.TryPushEventAsync(
                workspaceId,
                "pdf_focus_highlight",
                new
                {
                    documentId,
                    pageNumber = firstPage.PageNumber,
                    bboxes = boxes,
                    statusLabel = $"Reading PDF page {result.StartPage}{(result.EndPage > result.StartPage ? $"-{result.EndPage}" : string.Empty)}"
                },
                ct);
        }

        return result;
    }

    private async Task<object> ExecutePdfAnnotateAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        if (!args.TryGetProperty("page_number", out var pageProp) || !pageProp.TryGetInt32(out var pageNumber))
        {
            throw new ArgumentException("Missing required integer argument 'page_number'.");
        }

        if (!args.TryGetProperty("bbox", out var bboxProp) || bboxProp.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Missing required object argument 'bbox'.");
        }

        var bbox = new NormalizedBBox(
            bboxProp.GetProperty("x0").GetDouble(),
            bboxProp.GetProperty("y0").GetDouble(),
            bboxProp.GetProperty("x1").GetDouble(),
            bboxProp.GetProperty("y1").GetDouble());

        var kind = McpToolResultHelper.GetOptionalString(args, "kind", "highlight");
        var color = McpToolResultHelper.GetOptionalString(args, "color", "#FACC15");
        var note = McpToolResultHelper.GetNullableString(args, "note");
        var author = McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");

        var (highlight, track) = await _pdfStore.AddHighlightOrAnnotationAsync(
            workspaceId,
            branchId,
            documentId,
            new PdfAnnotateRequest(pageNumber, kind, bbox, color, note, author),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "pdf_render_overlay",
            new { documentId, overlay = track.OverlayState, focusPage = pageNumber },
            ct);

        return new
        {
            highlight,
            commit_id = track.HotCommitId,
            total_highlights = track.OverlayState.Highlights.Count
        };
    }

    private async Task<object> ExecutePdfOrganizeAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var action = McpToolResultHelper.GetRequiredString(args, "action");
        var author = McpToolResultHelper.GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = McpToolResultHelper.GetNullableString(args, "commit_message");

        Dictionary<string, string>? formFields = null;
        if (args.TryGetProperty("form_fields", out var ffProp) && ffProp.ValueKind == JsonValueKind.Object)
        {
            formFields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in ffProp.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    formFields[prop.Name] = prop.Value.GetString() ?? string.Empty;
                }
            }
        }

        List<int>? pageOrder = null;
        if (args.TryGetProperty("page_order", out var poProp) && poProp.ValueKind == JsonValueKind.Array)
        {
            pageOrder = poProp.EnumerateArray()
                .Where(e => e.TryGetInt32(out _))
                .Select(e => e.GetInt32())
                .ToList();
        }

        var track = await _pdfStore.FillFormOrOrganizeAsync(
            workspaceId,
            branchId,
            documentId,
            new PdfFillOrOrganizeRequest(action, formFields, pageOrder, author),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "pdf_render_overlay",
            new { documentId, overlay = track.OverlayState },
            ct);

        return new
        {
            action,
            commit_id = track.HotCommitId,
            overlay = track.OverlayState
        };
    }

    private const string ToolsJson = """
    [
      {
        "name": "pdf_inspect_structure",
        "title": "Inspect PDF Structure and Security Alerts",
        "description": "Return PDF page count, metadata, bookmark outline, existing annotations, and hidden-text prompt injection alerts.",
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
        "name": "pdf_read_pages",
        "title": "Read PDF Pages with Normalized BBox",
        "description": "Extract structured text blocks with top-left normalized [x0, y0, x1, y1] coordinates (0.0-1.0), strip hidden prompt-injection text by default, and push live reading highlight boxes to the canvas.",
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
            "start_page": { "type": "integer", "minimum": 1, "default": 1 },
            "end_page": { "type": "integer", "minimum": 1 },
            "strip_hidden_text": { "type": "boolean", "default": true }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "pdf_annotate_and_highlight",
        "title": "Annotate and Highlight PDF Region",
        "description": "Add a persistent highlight, underline, or sticky note at a top-left normalized [x0, y0, x1, y1] bounding box on a PDF page, record a hot snapshot commit, and sync the visual overlay.",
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
            "page_number": { "type": "integer", "minimum": 1 },
            "kind": { "type": "string", "enum": ["highlight", "underline", "note"], "default": "highlight" },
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
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$", "default": "#FACC15" },
            "note": { "type": "string", "maxLength": 1000 },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "page_number", "bbox"],
          "additionalProperties": false
        }
      },
      {
        "name": "pdf_fill_form_or_organize",
        "title": "Fill PDF Form or Organize Pages",
        "description": "Fill interactive PDF form fields or reorder/extract pages (1-based indices) and record a hot snapshot commit. For heavy reflow editing, convert to Word instead.",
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
            "action": { "type": "string", "enum": ["fill_form", "reorder_pages", "extract_pages"] },
            "form_fields": {
              "type": "object",
              "additionalProperties": { "type": "string" }
            },
            "page_order": {
              "type": "array",
              "items": { "type": "integer", "minimum": 1 },
              "minItems": 1
            },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "action"],
          "additionalProperties": false
        }
      },
      {
        "name": "pdf_search_text",
        "title": "Search Text Across PDF Pages",
        "description": "Search keywords or regex across all PDF pages (skipping hidden prompt-injection text) and return page numbers, context snippets, and normalized [x0, y0, x1, y1] bounding boxes.",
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
            "query": { "type": "string", "minLength": 1 },
            "use_regex": { "type": "boolean", "default": false },
            "case_sensitive": { "type": "boolean", "default": false },
            "max_results": { "type": "integer", "minimum": 1, "maximum": 100, "default": 30 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "query"],
          "additionalProperties": false
        }
      },
      {
        "name": "pdf_extract_tables",
        "title": "Extract Structured Tables from PDF",
        "description": "Detect and extract tabular rows and columns from specified PDF pages using word coordinate clustering, returning structured 2D arrays and Markdown tables.",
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
            "start_page": { "type": "integer", "minimum": 1, "default": 1 },
            "end_page": { "type": "integer", "minimum": 1 }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "pdf_export_baked",
        "title": "Export Baked PDF with Overlays",
        "description": "Physically bake page order, highlights, underlines, sticky note badges, and matching AcroForm field values into a standalone {document_id}.baked.pdf file.",
        "annotations": {
          "readOnlyHint": false,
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
        "name": "pdf_manage_pages",
        "title": "Manage PDF Pages (Merge, Split, Rotate, Watermark, Redact)",
        "description": "Execute physical PDF operations via PDFsharp: merge multiple PDFs, split by page ranges (e.g. '1-2,3'), rotate pages, stamp diagonal watermark (supports CJK), or apply opaque redaction masks. Action 'redact' or overwrite=true triggers SEP-2322 human approval.",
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
            "action": { "type": "string", "enum": ["merge", "split", "rotate", "watermark", "redact"] },
            "source_document_ids": {
              "type": "array",
              "items": { "type": "string", "minLength": 1 },
              "description": "Document IDs to merge (in order) when action is 'merge'."
            },
            "pages": {
              "type": "array",
              "items": { "type": "integer", "minimum": 1 },
              "description": "1-based page numbers for rotate; omit to rotate all pages."
            },
            "split_ranges": { "type": "string", "description": "Comma-separated ranges like '1-2,3,4-5' for split; omit to split every page." },
            "rotate_degrees": { "type": "integer", "default": 90 },
            "watermark_text": { "type": "string", "maxLength": 120 },
            "watermark_opacity": { "type": "number", "minimum": 0.03, "maximum": 0.9, "default": 0.2 },
            "redact_regions": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "page_number": { "type": "integer", "minimum": 1 },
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
                  "label": { "type": "string", "maxLength": 40 }
                },
                "required": ["page_number", "bbox"],
                "additionalProperties": false
              }
            },
            "output_document_id": { "type": "string", "minLength": 1 },
            "overwrite": { "type": "boolean", "default": false },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id", "action"],
          "additionalProperties": false
        }
      },
      {
        "name": "pdf_inspect_forms",
        "title": "Inspect PDF AcroForm Fields",
        "description": "Inspect real interactive PDF AcroForm fields, returning field names, types, current values, options, 1-based page numbers, top-left normalized bounding boxes, and readonly flags.",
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
        "name": "pdf_render_page_image",
        "title": "Render PDF Page Image via Studio Canvas",
        "description": "Request a PNG base64 render of a PDF page (optionally cropped to a normalized bbox) from the attached Studio browser PDFium canvas. Gracefully returns status='canvas_unavailable' if no browser canvas is connected.",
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
            "page_number": { "type": "integer", "minimum": 1, "default": 1 },
            "scale": { "type": "number", "minimum": 0.5, "maximum": 3.0, "default": 1.5 },
            "crop_bbox": {
              "type": "object",
              "properties": {
                "x0": { "type": "number", "minimum": 0, "maximum": 1 },
                "y0": { "type": "number", "minimum": 0, "maximum": 1 },
                "x1": { "type": "number", "minimum": 0, "maximum": 1 },
                "y1": { "type": "number", "minimum": 0, "maximum": 1 }
              },
              "required": ["x0", "y0", "x1", "y1"],
              "additionalProperties": false
            }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "pdf_compare_documents",
        "title": "Compare Two PDF Documents (Diff Highlight & Summary)",
        "description": "Compare a baseline PDF against a revised PDF page-by-page, returning added/removed/modified change statistics, structured diff summaries, and normalized [x0, y0, x1, y1] bounding boxes for canvas highlight positioning.",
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
            "baseline_document_id": { "type": "string", "minLength": 1, "description": "Optional baseline PDF document ID; defaults to document_id." },
            "revised_document_id": { "type": "string", "minLength": 1, "description": "Revised PDF document ID to compare against the baseline." },
            "start_page": { "type": "integer", "minimum": 1, "default": 1 },
            "end_page": { "type": "integer", "minimum": 1 },
            "ignore_whitespace": { "type": "boolean", "default": true },
            "ignore_case": { "type": "boolean", "default": false }
          },
          "required": ["workspace_id", "branch_id", "document_id", "revised_document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "pdf_analyze_layout_and_vision",
        "title": "Analyze Scanned Pages, Layout Regions & Visual Reading Hints",
        "description": "Detect scanned or image-heavy PDF pages (text density, embedded image coverage, scan confidence), segment page layout regions (title, body, table, image, stamp, signature, header_footer) with XY-Cut reading order, and return visual reading enhancement hints and crop regions for multimodal models.",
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
            "start_page": { "type": "integer", "minimum": 1, "default": 1 },
            "end_page": { "type": "integer", "minimum": 1 },
            "strip_hidden_text": { "type": "boolean", "default": true }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "pdf_batch_fill_forms",
        "title": "Batch Auto-Fill PDF AcroForm Template",
        "description": "Batch fill an AcroForm PDF template from JSON record arrays or CSV text, supporting automatic/explicit field mapping, required/readonly/option validation reporting, CJK font rendering, and optional form flattening.",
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
            "records": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": { "type": ["string", "number", "boolean", "null"] }
              },
              "description": "Array of key-value record objects to fill into separate output PDFs."
            },
            "csv_content": { "type": "string", "description": "Optional RFC-4180 CSV text with header row and one record per line." },
            "field_mapping": {
              "type": "object",
              "additionalProperties": { "type": "string" },
              "description": "Optional mapping from input column names to AcroForm field names."
            },
            "output_prefix": { "type": "string", "maxLength": 80 },
            "filename_field": { "type": "string", "maxLength": 80 },
            "flatten": { "type": "boolean", "default": false },
            "author": { "type": "string", "default": "agent:mcp" },
            "commit_message": { "type": "string", "maxLength": 200 }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      }
    ]
    """;
}
