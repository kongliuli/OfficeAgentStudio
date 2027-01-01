using System.Text.Json;
using ModelContextProtocol.Protocol;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;

namespace Studio.Host.Mcp;

public sealed partial class StudioMcpToolExecutor
{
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
                    LayoutName: GetNullableString(args, "layout_name"),
                    InsertAtSlideNumber: GetOptionalInt(args, "insert_at_slide_number"),
                    Title: GetNullableString(args, "title"),
                    Body: GetNullableString(args, "body"),
                    Subtitle: GetNullableString(args, "subtitle"),
                    NotesText: GetNullableString(args, "notes_text"),
                    Author: GetOptionalString(args, "author", "agent:mcp"));
                var (result, track) = await RequirePptStore().CreateSlideFromLayoutAndTrackAsync(
                    workspaceId, branchId, documentId, req, GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(
                    workspaceId,
                    "ppt_render_deck",
                    new { documentId, projection = track.Projection, focusSlide = result.SlideNumber },
                    ct);

                return OkResult(new
                {
                    result,
                    commit_id = track.HotCommitId,
                    cold_commit_hash = track.ColdCommitHash,
                    cold_committed = track.ColdCommitted
                });
            }
            case "ppt_manage_shapes":
            {
                var slideNum = GetOptionalInt(args, "slide_number")
                    ?? throw new ArgumentException("Missing required integer argument 'slide_number'.");
                var action = GetRequiredString(args, "action").Trim().ToLowerInvariant();

                if (action is "delete" or "clear_all")
                {
                    var rawArgs = args.GetRawText();
                    var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                                   _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                    if (!approved)
                    {
                        var shapeLabel = GetNullableString(args, "shape_id") ?? "all shapes";
                        var reason = action == "clear_all" ? "destructive_clear_slide" : "destructive_shape_delete";
                        var ticket = _approvalGate.CreatePending(
                            workspaceId,
                            documentId,
                            toolName,
                            reason,
                            $"Execute '{action}' ({shapeLabel}) on slide #{slideNum} of '{documentId}'",
                            rawArgs);

                        await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                        return ApprovalRequiredResult(ticket);
                    }
                }

                var req = new PptManageShapesRequest(
                    SlideNumber: slideNum,
                    Action: action,
                    ShapeId: GetNullableString(args, "shape_id"),
                    ShapeKind: GetNullableString(args, "shape_kind"),
                    Name: GetNullableString(args, "name"),
                    BBox: ParseOptionalBBox(args, "bbox"),
                    Text: GetNullableString(args, "text"),
                    FillColorHex: GetNullableString(args, "fill_color_hex"),
                    BorderColorHex: GetNullableString(args, "border_color_hex"),
                    BorderWidthPt: GetOptionalDouble(args, "border_width_pt"),
                    TextColorHex: GetNullableString(args, "text_color_hex"),
                    FontSizePt: GetOptionalDouble(args, "font_size_pt"),
                    Bold: GetOptionalBool(args, "bold"),
                    Align: GetNullableString(args, "align"),
                    Author: GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await RequirePptStore().ManageShapesAndTrackAsync(
                    workspaceId, branchId, documentId, req, GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(
                    workspaceId,
                    "ppt_render_deck",
                    new { documentId, projection = track.Projection, focusSlide = slideNum, focusShapeId = result.TargetShapeId },
                    ct);

                return OkResult(new
                {
                    result,
                    commit_id = track.HotCommitId,
                    cold_commit_hash = track.ColdCommitHash,
                    cold_committed = track.ColdCommitted
                });
            }
            case "ppt_manage_media":
            {
                var slideNum = GetOptionalInt(args, "slide_number")
                    ?? throw new ArgumentException("Missing required integer argument 'slide_number'.");
                var req = new PptManageMediaRequest(
                    SlideNumber: slideNum,
                    Action: GetRequiredString(args, "action"),
                    Base64Data: GetRequiredString(args, "base64_data"),
                    ContentType: GetNullableString(args, "content_type"),
                    TargetShapeId: GetNullableString(args, "target_shape_id"),
                    BBox: ParseOptionalBBox(args, "bbox"),
                    Name: GetNullableString(args, "name"),
                    PreserveAspectRatio: GetOptionalBool(args, "preserve_aspect_ratio") ?? true,
                    Author: GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await RequirePptStore().ManageMediaAndTrackAsync(
                    workspaceId, branchId, documentId, req, GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(
                    workspaceId,
                    "ppt_render_deck",
                    new { documentId, projection = track.Projection, focusSlide = slideNum, focusShapeId = result.ShapeId },
                    ct);

                return OkResult(new
                {
                    result,
                    commit_id = track.HotCommitId,
                    cold_commit_hash = track.ColdCommitHash,
                    cold_committed = track.ColdCommitted
                });
            }
            case "ppt_manage_tables_and_charts":
            {
                var slideNum = GetOptionalInt(args, "slide_number")
                    ?? throw new ArgumentException("Missing required integer argument 'slide_number'.");
                var req = new PptManageTableOrChartRequest(
                    SlideNumber: slideNum,
                    Action: GetRequiredString(args, "action"),
                    TargetId: GetNullableString(args, "target_id"),
                    Name: GetNullableString(args, "name"),
                    BBox: ParseOptionalBBox(args, "bbox"),
                    Headers: ParseStringArray(args, "headers"),
                    Rows: ParseStringMatrix(args, "rows"),
                    HeaderFillHex: GetNullableString(args, "header_fill_hex"),
                    RowIndex: GetOptionalInt(args, "row_index"),
                    ColumnIndex: GetOptionalInt(args, "column_index"),
                    CellText: GetNullableString(args, "cell_text"),
                    RowValues: ParseStringArray(args, "row_values"),
                    ColumnValues: ParseStringArray(args, "column_values"),
                    ChartType: GetNullableString(args, "chart_type"),
                    ChartTitle: GetNullableString(args, "chart_title"),
                    Categories: ParseStringArray(args, "categories"),
                    Series: ParseChartSeries(args, "series"),
                    Author: GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await RequirePptStore().ManageTableOrChartAndTrackAsync(
                    workspaceId, branchId, documentId, req, GetNullableString(args, "commit_message"), ct);

                if (track is not null)
                {
                    await _bridge.TryPushEventAsync(
                        workspaceId,
                        "ppt_render_deck",
                        new { documentId, projection = track.Projection, focusSlide = slideNum, focusShapeId = result.TargetId },
                        ct);
                }

                return OkResult(new
                {
                    result,
                    commit_id = track?.HotCommitId,
                    cold_commit_hash = track?.ColdCommitHash,
                    cold_committed = track?.ColdCommitted ?? false
                });
            }
            default:
                return null;
        }
    }

    private static int? GetOptionalInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.TryGetInt32(out var val) ? val : null;

    private static double? GetOptionalDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.TryGetDouble(out var val) ? val : null;

    private static bool? GetOptionalBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : null;

    private static NormalizedBBox? ParseOptionalBBox(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var bp) || bp.ValueKind != JsonValueKind.Object) return null;
        return new NormalizedBBox(
            bp.GetProperty("x0").GetDouble(),
            bp.GetProperty("y0").GetDouble(),
            bp.GetProperty("x1").GetDouble(),
            bp.GetProperty("y1").GetDouble());
    }

    private static List<string>? ParseStringArray(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array) return null;
        return prop.EnumerateArray().Select(e => e.ToString()).ToList();
    }

    private static List<IReadOnlyList<string>>? ParseStringMatrix(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array) return null;
        var rows = new List<IReadOnlyList<string>>();
        foreach (var row in prop.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array) continue;
            rows.Add(row.EnumerateArray().Select(e => e.ToString()).ToList());
        }
        return rows;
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
}
