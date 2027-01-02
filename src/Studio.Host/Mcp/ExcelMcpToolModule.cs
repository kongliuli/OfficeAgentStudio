using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Host.Adapters.Excel;
using Studio.Host.Workspace;

namespace Studio.Host.Mcp;

/// <summary>
/// Excel MCP tool module providing all 13 spreadsheet tools for the <c>/mcp/excel</c> suite.
/// </summary>
public sealed class ExcelMcpToolModule : IMcpToolModule
{
    private static readonly Lazy<JsonArray> CachedTools = new(() => McpToolResultHelper.ParseToolArray(ToolsJson, "excel"));

    private static readonly HashSet<string> SupportedTools = new(StringComparer.Ordinal)
    {
        "excel_inspect_workbook",
        "excel_read_range",
        "excel_apply_edits",
        "excel_modify_structure",
        "excel_manage_visuals",
        "excel_audit_formulas",
        "excel_query_and_aggregate",
        "excel_search_and_replace",
        "excel_write_table",
        "excel_transform_range",
        "excel_analyze_cross_sheet_refs",
        "excel_debug_formula",
        "excel_create_pivot_summary"
    };

    private readonly WorkspaceDocumentCatalog _catalog;
    private readonly SqliteHotSnapshotEngine _hotEngine;
    private readonly CanvasRpcBridge _bridge;
    private readonly CanvasCursorRegistry _cursors;
    private readonly ApprovalGateService _approvalGate;
    private readonly ExcelWorkbookAnalyzer _analyzer;

    public ExcelMcpToolModule(
        WorkspaceDocumentCatalog catalog,
        SqliteHotSnapshotEngine hotEngine,
        CanvasRpcBridge bridge,
        CanvasCursorRegistry cursors,
        ApprovalGateService approvalGate,
        ExcelWorkbookAnalyzer? analyzer = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _hotEngine = hotEngine ?? throw new ArgumentNullException(nameof(hotEngine));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _cursors = cursors ?? throw new ArgumentNullException(nameof(cursors));
        _approvalGate = approvalGate ?? throw new ArgumentNullException(nameof(approvalGate));
        _analyzer = analyzer ?? new ExcelWorkbookAnalyzer();
    }

    public string ModuleName => "excel";
    public int Order => 30;
    public bool IsCore => false;
    public IReadOnlyCollection<string> SuiteKinds => ["excel"];
    public IReadOnlyCollection<string> KindAliases => ["excel", "xlsx", "sheets"];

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
        var deferCommit = context.DeferCommit;

        if (!SupportedTools.Contains(toolName))
        {
            return McpToolResultHelper.ErrorResult($"Unknown or disallowed Excel MCP tool '{toolName}'.");
        }

        var (cursorId, agentName, cursorColor) = CanvasViewportMcpToolModule.ResolveCursorIdentity(args, context.HttpContext);

        var isMutatingSearch = toolName == "excel_search_and_replace" &&
                               args.TryGetProperty("dry_run", out var drProp) &&
                               drProp.ValueKind == JsonValueKind.False;
        var requiresApprovalCheck = toolName is "excel_apply_edits" or "excel_modify_structure" or "excel_manage_visuals" or "excel_write_table" or "excel_transform_range" or "excel_create_pivot_summary" ||
                                    isMutatingSearch;

        if (requiresApprovalCheck)
        {
            var docEntry = await _catalog.GetDocumentAsync(documentId, ct);
            var structureAction = McpToolResultHelper.GetOptionalString(args, "action", string.Empty).ToLowerInvariant();
            var isDestructiveStructure = toolName == "excel_modify_structure" &&
                structureAction is "delete_rows" or "delete_columns" or "delete_sheet";

            if (docEntry?.ReadOnlyLocked == true || isDestructiveStructure)
            {
                var rawArgs = args.GetRawText();
                var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                               _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                if (!approved)
                {
                    var reason = docEntry?.ReadOnlyLocked == true ? "readonly_locked_workbook" : "destructive_structure_change";
                    var summary = docEntry?.ReadOnlyLocked == true
                        ? $"Write '{toolName}' on complexity-locked workbook '{documentId}'"
                        : $"Execute '{McpToolResultHelper.GetOptionalString(args, "action", "delete")}' on '{documentId}'";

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
        }

        // Enrich RPC args with resolved multi-cursor identity and broadcast presence update.
        var enrichedObj = JsonNode.Parse(args.GetRawText())?.AsObject() ?? new JsonObject();
        enrichedObj["cursor_id"] = cursorId;
        enrichedObj["agent_name"] = agentName;
        enrichedObj["color"] = cursorColor;

        var sheetName = McpToolResultHelper.GetNullableString(args, "sheet_name") ?? McpToolResultHelper.GetNullableString(args, "new_sheet_name");
        var anchor = ResolveExcelCursorAnchor(toolName, args);
        var phase = McpToolResultHelper.GetOptionalString(args, "phase", InferExcelCursorPhase(toolName, isMutatingSearch));
        var statusLabel = McpToolResultHelper.GetOptionalString(args, "status_label", BuildFriendlyExcelCursorLabel(toolName, args));
        var ttlMs = args.TryGetProperty("ttl_ms", out var ttlProp) && ttlProp.TryGetInt32(out var ttlVal)
            ? ttlVal
            : CanvasCursorRegistry.DefaultTtlMs;

        _cursors.Upsert(workspaceId, cursorId, documentId, agentName, cursorColor, sheetName, anchor, phase, statusLabel, ttlMs);
        await _bridge.TryPushEventAsync(
            workspaceId,
            "canvas_cursors_sync",
            new { workspaceId, cursors = _cursors.ListActive(workspaceId) },
            ct);

        using var enrichedDoc = JsonDocument.Parse(enrichedObj.ToJsonString());
        JsonNode? structuredNode = null;
        var isBackendCapableTool = toolName is "excel_analyze_cross_sheet_refs" or "excel_debug_formula" or "excel_create_pivot_summary";

        CanvasRpcResponse? rpcResult = null;
        string? rpcError = null;
        try
        {
            rpcResult = await _bridge.InvokeAsync(workspaceId, toolName, enrichedDoc.RootElement, TimeSpan.FromSeconds(15), ct);
            if (!rpcResult.Ok)
            {
                rpcError = rpcResult.Error;
            }
        }
        catch (InvalidOperationException ex) when (isBackendCapableTool)
        {
            rpcError = ex.Message;
        }

        if (rpcResult is { Ok: true })
        {
            structuredNode = rpcResult.Result.HasValue
                ? JsonNode.Parse(rpcResult.Result.Value.GetRawText())
                : null;
        }
        else if (isBackendCapableTool)
        {
            // Headless / disconnected-canvas fallback: execute directly on the persisted Univer snapshot.
            var persistedSnapshotJson = await LoadSnapshotForBackendAsync(workspaceId, branchId, documentId, ct);
            if (string.IsNullOrWhiteSpace(persistedSnapshotJson))
            {
                return McpToolResultHelper.ErrorResult(rpcError ?? $"No active canvas or persisted snapshot found for '{documentId}'.");
            }

            try
            {
                var backendResult = ExecuteBackendAnalysisOrPivot(toolName, persistedSnapshotJson, args);
                backendResult["execution_mode"] = "backend_snapshot";
                structuredNode = backendResult;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or JsonException)
            {
                return McpToolResultHelper.ErrorResult(ex.Message);
            }
        }
        else
        {
            return McpToolResultHelper.ErrorResult(rpcError ?? "Canvas execution failed.");
        }

        if (structuredNode is JsonObject visualResult)
        {
            await PushVisualEventsIfPresentAsync(workspaceId, toolName, visualResult, ct);
        }

        var isHotCommitTool = toolName is "excel_apply_edits" or "excel_modify_structure" or "excel_manage_visuals" or "excel_write_table" or "excel_transform_range" or "excel_create_pivot_summary" ||
                              isMutatingSearch;

        if (isHotCommitTool &&
            structuredNode is JsonObject resultObj &&
            resultObj.TryGetPropertyValue("snapshot_json", out var snapshotNode) &&
            snapshotNode?.GetValue<string>() is { Length: > 0 } snapshotJson)
        {
            if (!deferCommit)
            {
                var commitMessage = McpToolResultHelper.GetOptionalString(
                    args,
                    "commit_message",
                    BuildFriendlyExcelCommitSummary(toolName, args));

                var toolTraceJson = JsonSerializer.Serialize(new
                {
                    tool = toolName,
                    cursorId,
                    agentName,
                    status = resultObj["status"]?.GetValue<string>(),
                    appliedCount = resultObj["applied_count"]?.GetValue<int?>()
                });

                var commitResult = await _hotEngine.CommitAsync(
                    workspaceId,
                    branchId,
                    documentId,
                    snapshotJson,
                    author: agentName,
                    message: commitMessage,
                    toolTraceJson: toolTraceJson,
                    ct: ct);

                resultObj.Remove("snapshot_json");
                resultObj["commit_id"] = commitResult.Commit.CommitId;
            }
        }

        var text = structuredNode?.ToJsonString() ?? "{}";
        JsonElement? structuredElement = null;
        if (structuredNode is not null)
        {
            using var parsed = JsonDocument.Parse(text);
            structuredElement = parsed.RootElement.Clone();
        }

        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = text }],
            StructuredContent = structuredElement
        };
    }

    private async Task<string?> LoadSnapshotForBackendAsync(string workspaceId, string branchId, string documentId, CancellationToken ct)
    {
        var headCommitId = await _hotEngine.GetBranchHeadCommitIdAsync(workspaceId, branchId, ct, documentId);
        if (!string.IsNullOrWhiteSpace(headCommitId))
        {
            var restored = await _hotEngine.ReconstructStateAsync(workspaceId, headCommitId, ct);
            if (!string.IsNullOrWhiteSpace(restored.SnapshotJson))
            {
                return restored.SnapshotJson;
            }
        }

        return await _catalog.GetExcelUniverJsonAsync(documentId, ct);
    }

    private JsonObject ExecuteBackendAnalysisOrPivot(string toolName, string snapshotJson, JsonElement args)
    {
        if (toolName == "excel_analyze_cross_sheet_refs")
        {
            var sheetName = McpToolResultHelper.GetNullableString(args, "sheet_name");
            var cellA1 = McpToolResultHelper.GetNullableString(args, "cell_a1");
            var rangeA1 = McpToolResultHelper.GetNullableString(args, "range_a1");
            var includeCellGraph = args.TryGetProperty("include_cell_graph", out var icg) && icg.ValueKind == JsonValueKind.True;
            var maxEdges = args.TryGetProperty("max_edges", out var me) && me.TryGetInt32(out var mev) ? mev : 200;
            return _analyzer.AnalyzeCrossSheetReferences(snapshotJson, sheetName, cellA1, rangeA1, includeCellGraph, maxEdges);
        }

        if (toolName == "excel_debug_formula")
        {
            var sheetName = McpToolResultHelper.GetNullableString(args, "sheet_name");
            var cellA1 = McpToolResultHelper.GetNullableString(args, "cell_a1");
            var maxDepth = args.TryGetProperty("max_depth", out var md) && md.TryGetInt32(out var mdv) ? mdv : 12;
            return _analyzer.DebugFormulas(snapshotJson, sheetName, cellA1, maxDepth);
        }

        if (toolName == "excel_create_pivot_summary")
        {
            var sourceSheet = McpToolResultHelper.GetOptionalString(args, "source_sheet_name", string.Empty);
            var rowField = McpToolResultHelper.GetOptionalString(args, "row_field", string.Empty);
            var sourceRange = McpToolResultHelper.GetNullableString(args, "source_range_a1");
            var targetSheet = McpToolResultHelper.GetNullableString(args, "target_sheet_name");
            var targetStart = McpToolResultHelper.GetOptionalString(args, "target_start_a1", "A1");
            var columnField = McpToolResultHelper.GetNullableString(args, "column_field");
            var includeGrandRow = !args.TryGetProperty("include_grand_total_row", out var gr) || gr.ValueKind != JsonValueKind.False;
            var includeGrandCol = !args.TryGetProperty("include_grand_total_column", out var gc) || gc.ValueKind != JsonValueKind.False;
            var useDynamic = !args.TryGetProperty("use_dynamic_formulas", out var df) || df.ValueKind != JsonValueKind.False;

            var valueFields = new List<ExcelWorkbookAnalyzer.PivotValueFieldSpec>();
            if (args.TryGetProperty("value_fields", out var vfArr) && vfArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in vfArr.EnumerateArray())
                {
                    var col = McpToolResultHelper.GetOptionalString(item, "column", string.Empty);
                    var func = McpToolResultHelper.GetOptionalString(item, "func", "sum");
                    var label = McpToolResultHelper.GetNullableString(item, "label");
                    if (!string.IsNullOrWhiteSpace(col))
                    {
                        valueFields.Add(new ExcelWorkbookAnalyzer.PivotValueFieldSpec(col, func, label));
                    }
                }
            }

            return _analyzer.CreatePivotSummary(
                snapshotJson,
                sourceSheet,
                rowField,
                valueFields,
                sourceRange,
                targetSheet,
                targetStart,
                columnField,
                includeGrandRow,
                includeGrandCol,
                useDynamic);
        }

        throw new InvalidOperationException($"Unsupported backend Excel tool '{toolName}'.");
    }

    private async Task PushVisualEventsIfPresentAsync(string workspaceId, string toolName, JsonObject resultObj, CancellationToken ct)
    {
        if (resultObj["highlight_regions"] is JsonArray highlights && highlights.Count > 0)
        {
            await _bridge.TryPushEventAsync(workspaceId, "excel_visual_highlight", new
            {
                tool = toolName,
                regions = highlights
            }, ct);
        }

        var traceNode = resultObj["visual_trace"] ?? resultObj["focus_trace"];
        if (traceNode is JsonObject traceObj)
        {
            await _bridge.TryPushEventAsync(workspaceId, "excel_formula_trace", new
            {
                tool = toolName,
                trace = traceObj
            }, ct);
        }
    }

    private static string ResolveExcelCursorAnchor(string toolName, JsonElement args)
    {
        if (McpToolResultHelper.GetNullableString(args, "anchor") is { } anchor) return anchor;
        if (McpToolResultHelper.GetNullableString(args, "range_a1") is { } rangeA1) return rangeA1;
        if (McpToolResultHelper.GetNullableString(args, "cell_a1") is { } cellA1) return cellA1;
        if (McpToolResultHelper.GetNullableString(args, "trace_cell_a1") is { } traceCell) return traceCell;
        if (McpToolResultHelper.GetNullableString(args, "target_start_a1") is { } targetStart) return targetStart;
        if (McpToolResultHelper.GetNullableString(args, "start_a1") is { } startA1) return startA1;
        if (args.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array && edits.GetArrayLength() > 0)
        {
            var first = edits[0].TryGetProperty("a1", out var f) ? f.GetString() : null;
            var last = edits[edits.GetArrayLength() - 1].TryGetProperty("a1", out var l) ? l.GetString() : null;
            if (!string.IsNullOrWhiteSpace(first))
            {
                return !string.IsNullOrWhiteSpace(last) && last != first ? $"{first}:{last}" : first;
            }
        }
        if (args.TryGetProperty("range_writes", out var rw) && rw.ValueKind == JsonValueKind.Array && rw.GetArrayLength() > 0)
        {
            var rwStart = rw[0].TryGetProperty("start_a1", out var s) ? s.GetString() : null;
            if (!string.IsNullOrWhiteSpace(rwStart)) return rwStart;
        }
        return toolName == "excel_inspect_workbook" ? "A1:D6" : "A1";
    }

    private static string InferExcelCursorPhase(string toolName, bool isMutatingSearch) =>
        toolName switch
        {
            "excel_inspect_workbook" or "excel_read_range" or "excel_audit_formulas" or "excel_query_and_aggregate" or "excel_analyze_cross_sheet_refs" or "excel_debug_formula" => "reading",
            "excel_search_and_replace" => isMutatingSearch ? "executing" : "reading",
            _ => "executing"
        };

    private static string BuildFriendlyExcelCursorLabel(string toolName, JsonElement args) =>
        toolName switch
        {
            "excel_inspect_workbook" => "正在检视工作簿结构",
            "excel_read_range" => $"正在读取 {McpToolResultHelper.GetOptionalString(args, "range_a1", "选区")}",
            "excel_apply_edits" => "正在批量写入单元格",
            "excel_modify_structure" => $"正在调整结构：{McpToolResultHelper.GetOptionalString(args, "action", "")}",
            "excel_manage_visuals" => "正在更新条件格式/校验",
            "excel_audit_formulas" => McpToolResultHelper.GetNullableString(args, "trace_cell_a1") is { } tc ? $"正在追踪 {tc} 依赖" : "正在审计公式错误",
            "excel_query_and_aggregate" => "正在筛选聚合分析",
            "excel_search_and_replace" => args.TryGetProperty("dry_run", out var d) && d.ValueKind == JsonValueKind.False ? "正在批量查找替换" : "正在检索匹配项",
            "excel_write_table" => "正在写入结构化数据表",
            "excel_transform_range" => $"正在执行区域转换：{McpToolResultHelper.GetOptionalString(args, "operation", "")}",
            "excel_analyze_cross_sheet_refs" => "正在分析跨工作表引用图谱",
            "excel_debug_formula" => McpToolResultHelper.GetNullableString(args, "cell_a1") is { } dc ? $"正在溯源调试 {dc} 公式" : "正在扫描并溯源公式错误",
            "excel_create_pivot_summary" => $"正在生成动态透视汇总表：{McpToolResultHelper.GetOptionalString(args, "target_sheet_name", "透视汇总")}",
            _ => "正在操作表格"
        };

    private static string BuildFriendlyExcelCommitSummary(string toolName, JsonElement args)
    {
        var sheetName = McpToolResultHelper.GetOptionalString(args, "sheet_name", "当前工作表");
        if (toolName == "excel_apply_edits")
        {
            if (args.TryGetProperty("edits", out var editsProp) && editsProp.ValueKind == JsonValueKind.Array)
            {
                var count = editsProp.GetArrayLength();
                var firstA1 = count > 0 && editsProp[0].TryGetProperty("a1", out var a1) ? a1.GetString() : null;
                var lastA1 = count > 1 && editsProp[count - 1].TryGetProperty("a1", out var a2) ? a2.GetString() : null;
                var span = !string.IsNullOrWhiteSpace(firstA1)
                    ? (!string.IsNullOrWhiteSpace(lastA1) && lastA1 != firstA1 ? $"{firstA1}~{lastA1}" : firstA1)
                    : string.Empty;
                return count == 1 && !string.IsNullOrWhiteSpace(span)
                    ? $"更新「{sheetName}」单元格 {span}"
                    : $"更新「{sheetName}」{count} 处单元格{(string.IsNullOrWhiteSpace(span) ? "" : $"（{span}）")}";
            }
            if (args.TryGetProperty("range_writes", out var rwProp) && rwProp.ValueKind == JsonValueKind.Array)
            {
                return $"批量写入「{sheetName}」{rwProp.GetArrayLength()} 个二维区域";
            }
            return $"更新「{sheetName}」表格内容";
        }

        if (toolName == "excel_write_table")
        {
            var rowCount = args.TryGetProperty("rows", out var rp) && rp.ValueKind == JsonValueKind.Array ? rp.GetArrayLength() : 0;
            return $"向「{sheetName}」写入数据表（{rowCount} 行）";
        }

        if (toolName == "excel_transform_range")
        {
            var op = McpToolResultHelper.GetOptionalString(args, "operation", string.Empty).ToLowerInvariant();
            var range = McpToolResultHelper.GetOptionalString(args, "range_a1", string.Empty);
            return op switch
            {
                "sort" => $"对「{sheetName}」{range} 排序",
                "deduplicate" => $"对「{sheetName}」{range} 去重",
                "fill_down" => $"对「{sheetName}」{range} 向下填充",
                "clear_contents" => $"清空「{sheetName}」{range} 内容",
                "auto_fit_columns" => $"自适应「{sheetName}」{range} 列宽",
                _ => $"转换「{sheetName}」{range} 数据"
            };
        }

        if (toolName == "excel_search_and_replace")
        {
            var q = McpToolResultHelper.GetOptionalString(args, "query", string.Empty);
            return $"在「{sheetName}」批量替换「{q}」";
        }

        if (toolName == "excel_modify_structure")
        {
            var action = McpToolResultHelper.GetOptionalString(args, "action", string.Empty).ToLowerInvariant();
            var count = args.TryGetProperty("count", out var c) && c.TryGetInt32(out var cv) ? cv : 1;
            return action switch
            {
                "insert_rows" => $"在「{sheetName}」插入 {count} 行",
                "delete_rows" => $"在「{sheetName}」删除 {count} 行",
                "insert_columns" => $"在「{sheetName}」插入 {count} 列",
                "delete_columns" => $"在「{sheetName}」删除 {count} 列",
                "add_sheet" => $"新建工作表「{McpToolResultHelper.GetOptionalString(args, "new_sheet_name", sheetName)}」",
                "copy_sheet" => $"复制工作表「{sheetName}」为「{McpToolResultHelper.GetOptionalString(args, "target_sheet_name", McpToolResultHelper.GetOptionalString(args, "new_sheet_name", "副本"))}」",
                "delete_sheet" => $"删除工作表「{sheetName}」",
                "rename_sheet" => $"重命名工作表为「{McpToolResultHelper.GetOptionalString(args, "new_sheet_name", sheetName)}」",
                "merge_cells" => $"合并「{sheetName}」单元格 {McpToolResultHelper.GetOptionalString(args, "range_a1", "")}",
                "unmerge_cells" => $"拆分「{sheetName}」合并单元格 {McpToolResultHelper.GetOptionalString(args, "range_a1", "")}",
                "freeze_panes" => $"设置「{sheetName}」冻结窗格",
                _ => $"调整「{sheetName}」表格结构"
            };
        }

        if (toolName == "excel_manage_visuals")
        {
            var op = McpToolResultHelper.GetOptionalString(args, "operation", string.Empty).ToLowerInvariant();
            var range = McpToolResultHelper.GetOptionalString(args, "range_a1", string.Empty);
            var rangeText = string.IsNullOrWhiteSpace(range) ? "" : $" {range}";
            return op switch
            {
                "set_conditional_format" => $"为「{sheetName}」{rangeText} 设置条件格式",
                "set_data_validation" => $"为「{sheetName}」{rangeText} 设置数据校验",
                "clear_rules" => $"清除「{sheetName}」{rangeText} 格式规则",
                _ => $"调整「{sheetName}」样式与规则"
            };
        }

        if (toolName == "excel_create_pivot_summary")
        {
            var srcSheet = McpToolResultHelper.GetOptionalString(args, "source_sheet_name", sheetName);
            var targetSheet = McpToolResultHelper.GetOptionalString(args, "target_sheet_name", $"{srcSheet}_透视汇总");
            return $"基于「{srcSheet}」生成动态透视汇总表「{targetSheet}」";
        }

        return $"更新「{sheetName}」内容";
    }

    private const string ToolsJson = """
    [
      {
        "name": "excel_inspect_workbook",
        "title": "Inspect Excel Workbook Skeleton",
        "description": "Return worksheet list, named ranges, formula counts, merged ranges, column profiles, complexity warnings, and SheetCompressor-compressed layout skeletons.",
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
            "detail": { "type": "string", "enum": ["skeleton", "sample"], "default": "skeleton" },
            "sheet_names": { "type": "array", "items": { "type": "string", "minLength": 1 } },
            "max_sample_rows": { "type": "integer", "minimum": 1, "maximum": 30, "default": 5 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "detail"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_read_range",
        "title": "Read Excel Range",
        "description": "Read values, formulas, and number/style formats from an A1 range with cursor pagination while highlighting the region with a live reading cursor.",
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
            "sheet_name": { "type": "string", "minLength": 1 },
            "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
            "include_formulas": { "type": "boolean", "default": true },
            "include_formats": { "type": "boolean", "default": false },
            "cursor": { "type": "string" },
            "page_size": { "type": "integer", "minimum": 1, "maximum": 500, "default": 200 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "sheet_name", "range_a1"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_apply_edits",
        "title": "Apply Batch Excel Edits",
        "description": "Atomically write single-cell edits and/or 2D range_writes with formulas, cell styles, and column widths in one batch. Forces full formula recalculation and returns evaluated values plus any #REF!/#DIV/0! diagnostics for self-healing.",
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
            "sheet_name": { "type": "string", "minLength": 1 },
            "edits": {
              "type": "array",
              "minItems": 1,
              "maxItems": 500,
              "items": {
                "type": "object",
                "properties": {
                  "a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$" },
                  "value": { "type": ["string", "number", "boolean", "null"] },
                  "formula": { "type": "string", "pattern": "^=.*$" },
                  "style": {
                    "type": "object",
                    "properties": {
                      "bold": { "type": "boolean" },
                      "italic": { "type": "boolean" },
                      "font_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                      "fill_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                      "number_format": { "type": "string" },
                      "horizontal_align": { "type": "string", "enum": ["left", "center", "right"] },
                      "wrap_text": { "type": "boolean" },
                      "font_size": { "type": "integer", "minimum": 8, "maximum": 72 }
                    },
                    "additionalProperties": false
                  }
                },
                "required": ["a1"],
                "additionalProperties": false
              }
            },
            "range_writes": {
              "type": "array",
              "minItems": 1,
              "maxItems": 50,
              "items": {
                "type": "object",
                "properties": {
                  "start_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$" },
                  "values": {
                    "type": "array",
                    "minItems": 1,
                    "items": {
                      "type": "array",
                      "items": { "type": ["string", "number", "boolean", "null"] }
                    }
                  },
                  "style": {
                    "type": "object",
                    "properties": {
                      "bold": { "type": "boolean" },
                      "italic": { "type": "boolean" },
                      "font_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                      "fill_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                      "number_format": { "type": "string" },
                      "horizontal_align": { "type": "string", "enum": ["left", "center", "right"] },
                      "wrap_text": { "type": "boolean" },
                      "font_size": { "type": "integer", "minimum": 8, "maximum": 72 }
                    },
                    "additionalProperties": false
                  }
                },
                "required": ["start_a1", "values"],
                "additionalProperties": false
              }
            },
            "column_widths": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "column_letter": { "type": "string", "pattern": "^[A-Za-z]{1,3}$" },
                  "width_px": { "type": "integer", "minimum": 24, "maximum": 600 }
                },
                "required": ["column_letter", "width_px"],
                "additionalProperties": false
              }
            },
            "commit_message": { "type": "string", "maxLength": 200 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "sheet_name"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_modify_structure",
        "title": "Modify Worksheet Structure",
        "description": "Insert or delete rows/columns (using 1-based indices), manage sheets (including copy_sheet), merge/unmerge cells, or freeze panes. Automatically checks adjacent SUM/aggregation formulas for unexpanded ranges.",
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
              "enum": ["insert_rows", "delete_rows", "insert_columns", "delete_columns", "add_sheet", "delete_sheet", "rename_sheet", "copy_sheet", "merge_cells", "unmerge_cells", "freeze_panes"]
            },
            "sheet_name": { "type": "string", "minLength": 1 },
            "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
            "index_1based": { "type": "integer", "minimum": 1 },
            "count": { "type": "integer", "minimum": 1, "maximum": 200, "default": 1 },
            "new_sheet_name": { "type": "string", "minLength": 1, "maxLength": 31 },
            "target_sheet_name": { "type": "string", "minLength": 1, "maxLength": 31 },
            "freeze_rows": { "type": "integer", "minimum": 0, "maximum": 50 },
            "freeze_columns": { "type": "integer", "minimum": 0, "maximum": 20 },
            "commit_message": { "type": "string", "maxLength": 200 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "action", "sheet_name"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_manage_visuals",
        "title": "Manage Conditional Formatting and Validation",
        "description": "Apply or clear conditional formatting rules and cell data validation rules on an A1 range.",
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
            "document_id": { "type": "string", "minLength": 1 },
            "sheet_name": { "type": "string", "minLength": 1 },
            "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
            "operation": { "type": "string", "enum": ["set_conditional_format", "set_data_validation", "clear_rules"] },
            "conditional_rule": {
              "type": "object",
              "properties": {
                "kind": { "type": "string", "enum": ["highlight_errors", "greater_than", "less_than", "color_scale", "data_bar"] },
                "threshold": { "type": "number" },
                "fill_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                "font_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["kind"],
              "additionalProperties": false
            },
            "validation_rule": {
              "type": "object",
              "properties": {
                "kind": { "type": "string", "enum": ["list", "number_range"] },
                "allowed_values": { "type": "array", "items": { "type": "string" }, "minItems": 1 },
                "min": { "type": "number" },
                "max": { "type": "number" }
              },
              "required": ["kind"],
              "additionalProperties": false
            },
            "commit_message": { "type": "string", "maxLength": 200 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "sheet_name", "range_a1", "operation"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_audit_formulas",
        "title": "Audit Formulas and Dependencies",
        "description": "Scan the workbook or range for formula errors (#REF!, #DIV/0!, #VALUE!, #NAME?, #N/A) and circular references, and optionally trace precedents and dependents.",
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
            "sheet_name": { "type": "string" },
            "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
            "trace_cell_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$" },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_query_and_aggregate",
        "title": "Query, Filter, and Aggregate Excel Table",
        "description": "Filter rows by column conditions, sort, or group-by aggregate (sum/avg/count/min/max) on a worksheet range without dumping thousands of rows into context.",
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
            "sheet_name": { "type": "string", "minLength": 1 },
            "header_row": { "type": "integer", "minimum": 1, "default": 1 },
            "where": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "column": { "type": "string", "minLength": 1 },
                  "op": { "type": "string", "enum": ["eq", "neq", "gt", "gte", "lt", "lte", "contains"] },
                  "value": { "type": ["string", "number", "boolean"] }
                },
                "required": ["column", "op", "value"],
                "additionalProperties": false
              }
            },
            "group_by": { "type": "string" },
            "aggregations": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "column": { "type": "string", "minLength": 1 },
                  "func": { "type": "string", "enum": ["sum", "avg", "count", "min", "max"] }
                },
                "required": ["column", "func"],
                "additionalProperties": false
              }
            },
            "sort_by": { "type": "string" },
            "sort_desc": { "type": "boolean", "default": false },
            "limit": { "type": "integer", "minimum": 1, "maximum": 100, "default": 30 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "sheet_name"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_search_and_replace",
        "title": "Search and Replace Across Excel Workbook",
        "description": "Search text or regex across values, formulas, or both in one or all worksheets and optionally replace atomically. Set dry_run=true to search only.",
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
            "sheet_name": { "type": "string", "description": "Optional sheet filter; omit to search all sheets." },
            "query": { "type": "string", "minLength": 1 },
            "replace_with": { "type": "string" },
            "search_in": { "type": "string", "enum": ["values", "formulas", "both"], "default": "values" },
            "use_regex": { "type": "boolean", "default": false },
            "case_sensitive": { "type": "boolean", "default": false },
            "dry_run": { "type": "boolean", "default": true },
            "commit_message": { "type": "string", "maxLength": 200 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "query"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_write_table",
        "title": "Write Structured Table with Optional Summary Row",
        "description": "Write headers, 2D rows, optional formula summary row (SUM/AVG/COUNT/MIN/MAX), header styling, and auto-fit column widths in a single atomic batch.",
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
            "sheet_name": { "type": "string", "minLength": 1 },
            "start_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$", "default": "A1" },
            "headers": {
              "type": "array",
              "minItems": 1,
              "items": { "type": "string" }
            },
            "rows": {
              "type": "array",
              "items": {
                "type": "array",
                "items": { "type": ["string", "number", "boolean", "null"] }
              }
            },
            "summary_row": {
              "type": "object",
              "properties": {
                "label": { "type": "string" },
                "metrics": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "column": { "type": "string", "minLength": 1 },
                      "func": { "type": "string", "enum": ["sum", "avg", "count", "min", "max"] }
                    },
                    "required": ["column", "func"],
                    "additionalProperties": false
                  }
                }
              },
              "additionalProperties": false
            },
            "style_header": { "type": "boolean", "default": true },
            "auto_fit_columns": { "type": "boolean", "default": true },
            "create_sheet_if_missing": { "type": "boolean", "default": true },
            "commit_message": { "type": "string", "maxLength": 200 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "sheet_name", "headers", "rows"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_transform_range",
        "title": "Transform Excel Range (Sort, Dedupe, Fill Down, Clear, Auto-Fit)",
        "description": "Perform common range transformations atomically: sort rows, deduplicate rows, fill down first row values/formulas with relative reference shifting, clear contents, or auto-fit column widths.",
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
            "sheet_name": { "type": "string", "minLength": 1 },
            "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
            "operation": {
              "type": "string",
              "enum": ["sort", "deduplicate", "fill_down", "clear_contents", "auto_fit_columns"]
            },
            "has_header": { "type": "boolean", "default": true },
            "sort_by": { "type": "string" },
            "sort_desc": { "type": "boolean", "default": false },
            "dedupe_columns": { "type": "array", "items": { "type": "string", "minLength": 1 } },
            "commit_message": { "type": "string", "maxLength": 200 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "sheet_name", "range_a1", "operation"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_analyze_cross_sheet_refs",
        "title": "Analyze Cross-Sheet References and Dependency Graph",
        "description": "Parse cross-worksheet precedents and dependents, compute sheet-level dependency graph statistics, detect broken sheet references (#REF! / missing sheets) and cross-sheet circular references, and emit visual highlight/trace metadata.",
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
            "sheet_name": { "type": "string", "description": "Optional worksheet filter." },
            "cell_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$", "description": "Optional focus cell to trace cross-sheet precedents & dependents." },
            "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
            "include_cell_graph": { "type": "boolean", "default": false },
            "max_edges": { "type": "integer", "minimum": 10, "maximum": 1000, "default": 200 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_debug_formula",
        "title": "Debug Formula Errors with Root-Cause Dependency Chain",
        "description": "Trace formula errors (#REF!, #DIV/0!, #VALUE!, #NAME?, #N/A, #NUM!, circular references) backward through precedents to pinpoint root-cause cells, return ordered dependency chains, fix suggestions, and formula-trace animation steps.",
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
            "sheet_name": { "type": "string", "description": "Optional worksheet name; omit to scan entire workbook." },
            "cell_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$", "description": "Optional target cell to debug and trace." },
            "max_depth": { "type": "integer", "minimum": 1, "maximum": 32, "default": 12 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "excel_create_pivot_summary",
        "title": "Create Dynamic Formula-Backed Pivot / Summary Table",
        "description": "Generate a structured 1D or 2D dynamic pivot/summary table from a source worksheet using native recalculable Excel formulas (SUMIFS/COUNTIFS/AVERAGEIFS/MINIFS/MAXIFS), styled headers, grand total row/column, and auto-fit column widths.",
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
            "source_sheet_name": { "type": "string", "minLength": 1 },
            "source_range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
            "target_sheet_name": { "type": "string", "minLength": 1, "maxLength": 31 },
            "target_start_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$", "default": "A1" },
            "row_field": { "type": "string", "minLength": 1 },
            "column_field": { "type": "string", "minLength": 1 },
            "value_fields": {
              "type": "array",
              "minItems": 1,
              "maxItems": 12,
              "items": {
                "type": "object",
                "properties": {
                  "column": { "type": "string", "minLength": 1 },
                  "func": { "type": "string", "enum": ["sum", "count", "average", "avg", "min", "max"], "default": "sum" },
                  "label": { "type": "string", "maxLength": 64 }
                },
                "required": ["column"],
                "additionalProperties": false
              }
            },
            "include_grand_total_row": { "type": "boolean", "default": true },
            "include_grand_total_column": { "type": "boolean", "default": true },
            "use_dynamic_formulas": { "type": "boolean", "default": true },
            "commit_message": { "type": "string", "maxLength": 200 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
          },
          "required": ["workspace_id", "branch_id", "document_id", "source_sheet_name", "row_field", "value_fields"],
          "additionalProperties": false
        }
      }
    ]
    """;
}
