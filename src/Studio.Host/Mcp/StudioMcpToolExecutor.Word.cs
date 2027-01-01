using System.Text.Json;
using ModelContextProtocol.Protocol;
using Studio.Host.Adapters.Word;

namespace Studio.Host.Mcp;

public sealed partial class StudioMcpToolExecutor
{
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
                var blockIds = ParseStringArray(args, "block_ids")
                    ?? throw new ArgumentException("Missing required array argument 'block_ids'.");
                var req = new WordFormatBlocksRequest(
                    BlockIds: blockIds,
                    StyleId: GetNullableString(args, "style_id"),
                    Alignment: GetNullableString(args, "alignment"),
                    ListKind: GetNullableString(args, "list_kind"),
                    ListLevel: GetOptionalInt(args, "list_level"),
                    Bold: GetOptionalBool(args, "bold"),
                    Italic: GetOptionalBool(args, "italic"),
                    Underline: GetOptionalBool(args, "underline"),
                    Strike: GetOptionalBool(args, "strike"),
                    FontSizePt: GetOptionalDouble(args, "font_size_pt"),
                    ColorHex: GetNullableString(args, "color_hex"),
                    FontName: GetNullableString(args, "font_name"),
                    ShadingHex: GetNullableString(args, "shading_hex"),
                    SpaceBeforePt: GetOptionalDouble(args, "space_before_pt"),
                    SpaceAfterPt: GetOptionalDouble(args, "space_after_pt"),
                    LineSpacing: GetOptionalDouble(args, "line_spacing"),
                    Author: GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await RequireWordStore().FormatBlocksAndTrackAsync(
                    workspaceId, branchId, documentId, req, GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
                return OkResult(new
                {
                    result,
                    commit_id = track.HotCommitId,
                    cold_commit_hash = track.ColdCommitHash,
                    cold_committed = track.ColdCommitted
                });
            }
            case "word_manage_table":
            {
                var action = GetRequiredString(args, "action").Trim().ToLowerInvariant();
                if (action == "delete_table")
                {
                    var rawArgs = args.GetRawText();
                    var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                                   _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                    if (!approved)
                    {
                        var tblLabel = GetNullableString(args, "table_id") ?? "tbl_001";
                        var ticket = _approvalGate.CreatePending(
                            workspaceId,
                            documentId,
                            toolName,
                            "destructive_table_delete",
                            $"Delete table '{tblLabel}' from '{documentId}'",
                            rawArgs);

                        await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                        return ApprovalRequiredResult(ticket);
                    }
                }

                var req = new WordManageTableRequest(
                    Action: action,
                    TableId: GetNullableString(args, "table_id"),
                    RowIndex: GetOptionalInt(args, "row_index"),
                    ColumnIndex: GetOptionalInt(args, "column_index"),
                    EndRowIndex: GetOptionalInt(args, "end_row_index"),
                    EndColumnIndex: GetOptionalInt(args, "end_column_index"),
                    CellText: GetNullableString(args, "cell_text"),
                    RowValues: ParseStringArray(args, "row_values"),
                    ColumnValues: ParseStringArray(args, "column_values"),
                    BorderColorHex: GetNullableString(args, "border_color_hex"),
                    HeaderFillHex: GetNullableString(args, "header_fill_hex"),
                    BoldHeader: GetOptionalBool(args, "bold_header"),
                    ColumnWidthsIn: ParseDoubleArray(args, "column_widths_in"),
                    Author: GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await RequireWordStore().ManageTableAndTrackAsync(
                    workspaceId, branchId, documentId, req, GetNullableString(args, "commit_message"), ct);

                if (track is not null)
                {
                    await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
                }

                return OkResult(new
                {
                    result,
                    commit_id = track?.HotCommitId,
                    cold_commit_hash = track?.ColdCommitHash,
                    cold_committed = track?.ColdCommitted ?? false
                });
            }
            case "word_manage_sections":
            {
                var action = GetRequiredString(args, "action").Trim().ToLowerInvariant();
                if (action == "delete_blocks")
                {
                    var rawArgs = args.GetRawText();
                    var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                                   _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                    if (!approved)
                    {
                        var ids = ParseStringArray(args, "delete_block_ids") ?? [];
                        var ticket = _approvalGate.CreatePending(
                            workspaceId,
                            documentId,
                            toolName,
                            "destructive_block_delete",
                            $"Delete {ids.Count} block(s)/table(s) ({string.Join(", ", ids)}) from '{documentId}'",
                            rawArgs);

                        await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                        return ApprovalRequiredResult(ticket);
                    }
                }

                var req = new WordManageSectionsRequest(
                    Action: action,
                    HeaderText: GetNullableString(args, "header_text"),
                    FooterText: GetNullableString(args, "footer_text"),
                    IncludePageNumber: GetOptionalBool(args, "include_page_number"),
                    PageSize: GetNullableString(args, "page_size"),
                    Orientation: GetNullableString(args, "orientation"),
                    MarginTopIn: GetOptionalDouble(args, "margin_top_in"),
                    MarginBottomIn: GetOptionalDouble(args, "margin_bottom_in"),
                    MarginLeftIn: GetOptionalDouble(args, "margin_left_in"),
                    MarginRightIn: GetOptionalDouble(args, "margin_right_in"),
                    Title: GetNullableString(args, "title"),
                    Subject: GetNullableString(args, "subject"),
                    Creator: GetNullableString(args, "creator"),
                    Keywords: GetNullableString(args, "keywords"),
                    DeleteBlockIds: ParseStringArray(args, "delete_block_ids"),
                    CommentId: GetNullableString(args, "comment_id"),
                    ReplyText: GetNullableString(args, "reply_text"),
                    Author: GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await RequireWordStore().ManageSectionsAndTrackAsync(
                    workspaceId, branchId, documentId, req, GetNullableString(args, "commit_message"), ct);

                if (track is not null)
                {
                    await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
                }

                return OkResult(new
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
                    Base64Data: GetRequiredString(args, "base64_data"),
                    ContentType: GetNullableString(args, "content_type"),
                    AnchorBlockId: GetNullableString(args, "anchor_block_id"),
                    Position: GetOptionalString(args, "position", "after"),
                    WidthIn: GetOptionalDouble(args, "width_in"),
                    HeightIn: GetOptionalDouble(args, "height_in"),
                    AltText: GetNullableString(args, "alt_text"),
                    Caption: GetNullableString(args, "caption"),
                    Author: GetOptionalString(args, "author", "agent:mcp"));

                var (result, track) = await RequireWordStore().InsertMediaAndTrackAsync(
                    workspaceId, branchId, documentId, req, GetNullableString(args, "commit_message"), ct);

                await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
                return OkResult(new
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

    private static List<double>? ParseDoubleArray(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array) return null;
        return prop.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetDouble()).ToList();
    }
}
