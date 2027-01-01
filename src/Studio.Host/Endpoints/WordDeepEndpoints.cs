using Studio.Core.Bridge;
using Studio.Host.Adapters.Word;

namespace Studio.Host.Endpoints;

public sealed record WordFormatBlocksHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    IReadOnlyList<string> BlockIds,
    string? StyleId = null,
    string? Alignment = null,
    string? ListKind = null,
    int? ListLevel = null,
    bool? Bold = null,
    bool? Italic = null,
    bool? Underline = null,
    bool? Strike = null,
    double? FontSizePt = null,
    string? ColorHex = null,
    string? FontName = null,
    string? ShadingHex = null,
    double? SpaceBeforePt = null,
    double? SpaceAfterPt = null,
    double? LineSpacing = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record WordManageTableHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string Action,
    string? TableId = null,
    int? RowIndex = null,
    int? ColumnIndex = null,
    int? EndRowIndex = null,
    int? EndColumnIndex = null,
    string? CellText = null,
    IReadOnlyList<string>? RowValues = null,
    IReadOnlyList<string>? ColumnValues = null,
    string? BorderColorHex = null,
    string? HeaderFillHex = null,
    bool? BoldHeader = null,
    IReadOnlyList<double>? ColumnWidthsIn = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record WordManageSectionsHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string Action,
    string? HeaderText = null,
    string? FooterText = null,
    bool? IncludePageNumber = null,
    string? PageSize = null,
    string? Orientation = null,
    double? MarginTopIn = null,
    double? MarginBottomIn = null,
    double? MarginLeftIn = null,
    double? MarginRightIn = null,
    string? Title = null,
    string? Subject = null,
    string? Creator = null,
    string? Keywords = null,
    IReadOnlyList<string>? DeleteBlockIds = null,
    string? CommentId = null,
    string? ReplyText = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record WordInsertMediaHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string Base64Data,
    string? ContentType = null,
    string? AnchorBlockId = null,
    string? Position = "after",
    double? WidthIn = null,
    double? HeightIn = null,
    string? AltText = null,
    string? Caption = null,
    string? Author = null,
    string? CommitMessage = null);

public static class WordDeepEndpoints
{
    public static void MapWordDeepEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/word/format", async (
            WordFormatBlocksHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await wordStore.FormatBlocksAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordFormatBlocksRequest(
                        req.BlockIds,
                        req.StyleId,
                        req.Alignment,
                        req.ListKind,
                        req.ListLevel,
                        req.Bold,
                        req.Italic,
                        req.Underline,
                        req.Strike,
                        req.FontSizePt,
                        req.ColorHex,
                        req.FontName,
                        req.ShadingHex,
                        req.SpaceBeforePt,
                        req.SpaceAfterPt,
                        req.LineSpacing,
                        string.IsNullOrWhiteSpace(req.Author) ? "human:studio" : req.Author!),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(req.WorkspaceId, "word_render_projection", new { documentId = req.DocumentId, projection = track.Projection }, ct);
                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/word/table", async (
            WordManageTableHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await wordStore.ManageTableAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordManageTableRequest(
                        req.Action,
                        req.TableId,
                        req.RowIndex,
                        req.ColumnIndex,
                        req.EndRowIndex,
                        req.EndColumnIndex,
                        req.CellText,
                        req.RowValues,
                        req.ColumnValues,
                        req.BorderColorHex,
                        req.HeaderFillHex,
                        req.BoldHeader,
                        req.ColumnWidthsIn,
                        string.IsNullOrWhiteSpace(req.Author) ? "human:studio" : req.Author!),
                    req.CommitMessage,
                    ct);

                if (track is not null)
                {
                    await bridge.TryPushEventAsync(req.WorkspaceId, "word_render_projection", new { documentId = req.DocumentId, projection = track.Projection }, ct);
                }
                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/word/sections", async (
            WordManageSectionsHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await wordStore.ManageSectionsAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordManageSectionsRequest(
                        req.Action,
                        req.HeaderText,
                        req.FooterText,
                        req.IncludePageNumber,
                        req.PageSize,
                        req.Orientation,
                        req.MarginTopIn,
                        req.MarginBottomIn,
                        req.MarginLeftIn,
                        req.MarginRightIn,
                        req.Title,
                        req.Subject,
                        req.Creator,
                        req.Keywords,
                        req.DeleteBlockIds,
                        req.CommentId,
                        req.ReplyText,
                        string.IsNullOrWhiteSpace(req.Author) ? "human:studio" : req.Author!),
                    req.CommitMessage,
                    ct);

                if (track is not null)
                {
                    await bridge.TryPushEventAsync(req.WorkspaceId, "word_render_projection", new { documentId = req.DocumentId, projection = track.Projection }, ct);
                }
                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/word/media", async (
            WordInsertMediaHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await wordStore.InsertMediaAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordInsertMediaRequest(
                        req.Base64Data,
                        req.ContentType,
                        req.AnchorBlockId,
                        string.IsNullOrWhiteSpace(req.Position) ? "after" : req.Position!,
                        req.WidthIn,
                        req.HeightIn,
                        req.AltText,
                        req.Caption,
                        string.IsNullOrWhiteSpace(req.Author) ? "human:studio" : req.Author!),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(req.WorkspaceId, "word_render_projection", new { documentId = req.DocumentId, projection = track.Projection }, ct);
                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/word/markdown", async (
            string? documentId,
            WordDocumentStore wordStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "report-q4-01" : documentId.Trim();
                var result = await wordStore.ExportMarkdownAsync(docId, ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
    }
}
