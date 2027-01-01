using Studio.Core.Bridge;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;

namespace Studio.Host.Endpoints;

public sealed record PptCreateSlideHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string? LayoutName = null,
    int? InsertAtSlideNumber = null,
    string? Title = null,
    string? Body = null,
    string? Subtitle = null,
    string? NotesText = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record PptManageShapesHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    int SlideNumber,
    string Action,
    string? ShapeId = null,
    string? ShapeKind = null,
    string? Name = null,
    NormalizedBBox? BBox = null,
    string? Text = null,
    string? FillColorHex = null,
    string? BorderColorHex = null,
    double? BorderWidthPt = null,
    string? TextColorHex = null,
    double? FontSizePt = null,
    bool? Bold = null,
    string? Align = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record PptMediaUploadHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    int SlideNumber,
    string? Action = "insert",
    string Base64Data = "",
    string? ContentType = null,
    string? TargetShapeId = null,
    NormalizedBBox? BBox = null,
    string? Name = null,
    bool PreserveAspectRatio = true,
    string? Author = null,
    string? CommitMessage = null);

public sealed record PptTableOrChartHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    int SlideNumber,
    string Action,
    string? TargetId = null,
    string? Name = null,
    NormalizedBBox? BBox = null,
    IReadOnlyList<string>? Headers = null,
    IReadOnlyList<IReadOnlyList<string>>? Rows = null,
    string? HeaderFillHex = null,
    int? RowIndex = null,
    int? ColumnIndex = null,
    string? CellText = null,
    IReadOnlyList<string>? RowValues = null,
    IReadOnlyList<string>? ColumnValues = null,
    string? ChartType = null,
    string? ChartTitle = null,
    IReadOnlyList<string>? Categories = null,
    IReadOnlyList<PptChartSeriesData>? Series = null,
    string? Author = null,
    string? CommitMessage = null);

public static class PptDeepEndpoints
{
    public static IEndpointRouteBuilder MapPptDeepEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/ppt/create-slide", async (
            PptCreateSlideHttpRequest req,
            PptDocumentStore pptStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await pptStore.CreateSlideFromLayoutAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PptCreateSlideRequest(
                        req.LayoutName,
                        req.InsertAtSlideNumber,
                        req.Title,
                        req.Body,
                        req.Subtitle,
                        req.NotesText,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "ppt_render_deck",
                    new { documentId = req.DocumentId, projection = track.Projection, focusSlide = result.SlideNumber },
                    ct);

                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/ppt/shapes", async (
            PptManageShapesHttpRequest req,
            PptDocumentStore pptStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await pptStore.ManageShapesAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PptManageShapesRequest(
                        req.SlideNumber,
                        req.Action,
                        req.ShapeId,
                        req.ShapeKind,
                        req.Name,
                        req.BBox,
                        req.Text,
                        req.FillColorHex,
                        req.BorderColorHex,
                        req.BorderWidthPt,
                        req.TextColorHex,
                        req.FontSizePt,
                        req.Bold,
                        req.Align,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "ppt_render_deck",
                    new { documentId = req.DocumentId, projection = track.Projection, focusSlide = req.SlideNumber, focusShapeId = result.TargetShapeId },
                    ct);

                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/ppt/media/upload", async (
            PptMediaUploadHttpRequest req,
            PptDocumentStore pptStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await pptStore.ManageMediaAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PptManageMediaRequest(
                        req.SlideNumber,
                        string.IsNullOrWhiteSpace(req.Action) ? "insert" : req.Action!,
                        req.Base64Data,
                        req.ContentType,
                        req.TargetShapeId,
                        req.BBox,
                        req.Name,
                        req.PreserveAspectRatio,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "ppt_render_deck",
                    new { documentId = req.DocumentId, projection = track.Projection, focusSlide = req.SlideNumber, focusShapeId = result.ShapeId },
                    ct);

                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/ppt/tables-charts", async (
            PptTableOrChartHttpRequest req,
            PptDocumentStore pptStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await pptStore.ManageTableOrChartAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PptManageTableOrChartRequest(
                        req.SlideNumber,
                        req.Action,
                        req.TargetId,
                        req.Name,
                        req.BBox,
                        req.Headers,
                        req.Rows,
                        req.HeaderFillHex,
                        req.RowIndex,
                        req.ColumnIndex,
                        req.CellText,
                        req.RowValues,
                        req.ColumnValues,
                        req.ChartType,
                        req.ChartTitle,
                        req.Categories,
                        req.Series,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                if (track is not null)
                {
                    await bridge.TryPushEventAsync(
                        req.WorkspaceId,
                        "ppt_render_deck",
                        new { documentId = req.DocumentId, projection = track.Projection, focusSlide = req.SlideNumber, focusShapeId = result.TargetId },
                        ct);
                }

                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        return app;
    }
}
