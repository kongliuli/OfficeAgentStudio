using Studio.Core.Bridge;
using Studio.Core.Handoff;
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

public sealed record PptManageThemeHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string? Action = "apply_preset",
    string? PresetId = null,
    string? ThemeName = null,
    IReadOnlyDictionary<string, string>? CustomColorScheme = null,
    string? MajorFont = null,
    string? MinorFont = null,
    bool ApplyToSlides = true,
    string? Author = null,
    string? CommitMessage = null);

public sealed record PptGenerateFromOutlineHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string SourceText,
    string? DeckTitle = null,
    string? Subtitle = null,
    string? ThemePresetId = null,
    bool IncludeAgenda = true,
    bool IncludeSummary = true,
    bool GenerateNotes = true,
    bool ReplaceExisting = true,
    int MaxSlides = 12,
    string? Author = null,
    string? CommitMessage = null,
    HandoffArtifact? Handoff = null);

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

        app.MapGet("/api/ppt/theme", async (
            string? documentId,
            PptDocumentStore pptStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "deck-q4-01" : documentId;
                var result = await pptStore.GetThemeAsync(docId, ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/ppt/theme", async (
            PptManageThemeHttpRequest req,
            PptDocumentStore pptStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await pptStore.ManageThemeAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PptManageThemeRequest(
                        string.IsNullOrWhiteSpace(req.Action) ? "apply_preset" : req.Action!,
                        req.PresetId,
                        req.ThemeName,
                        req.CustomColorScheme,
                        req.MajorFont,
                        req.MinorFont,
                        req.ApplyToSlides,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                if (track is not null)
                {
                    await bridge.TryPushEventAsync(
                        req.WorkspaceId,
                        "ppt_render_deck",
                        new { documentId = req.DocumentId, projection = track.Projection },
                        ct);
                }

                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/ppt/generate-from-outline", async (
            PptGenerateFromOutlineHttpRequest req,
            PptDocumentStore pptStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var effectiveSource = req.SourceText;
                var effectiveTitle = req.DeckTitle;
                var effectiveSubtitle = req.Subtitle;

                HandoffArtifact? resolvedHandoff = req.Handoff;
                string? handoffErr = null;
                if (resolvedHandoff is null && HandoffSerializer.TryParseHandoffJson(req.SourceText, out var parsedHandoff, out handoffErr))
                {
                    resolvedHandoff = parsedHandoff;
                }
                else if (resolvedHandoff is null && !string.IsNullOrWhiteSpace(handoffErr))
                {
                    return Results.BadRequest(new { error = handoffErr });
                }

                if (resolvedHandoff is not null)
                {
                    var validation = HandoffSerializer.Validate(resolvedHandoff);
                    if (!validation.IsValid)
                    {
                        return Results.BadRequest(new { error = $"Invalid Handoff artifact: {string.Join("; ", validation.Errors)}" });
                    }
                    effectiveSource = HandoffSerializer.ToMarkdown(resolvedHandoff);
                    effectiveTitle ??= resolvedHandoff.Title;
                    effectiveSubtitle ??= resolvedHandoff.Subtitle ?? resolvedHandoff.Summary;
                }

                var (result, track) = await pptStore.GenerateDeckFromOutlineAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PptGenerateDeckFromOutlineRequest(
                        effectiveSource,
                        effectiveTitle,
                        effectiveSubtitle,
                        req.ThemePresetId,
                        req.IncludeAgenda,
                        req.IncludeSummary,
                        req.GenerateNotes,
                        req.ReplaceExisting,
                        req.MaxSlides,
                        req.Author ?? (resolvedHandoff is not null ? $"handoff:{resolvedHandoff.SourceProduct}" : "human:studio")),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "ppt_render_deck",
                    new { documentId = req.DocumentId, projection = track.Projection, focusSlide = 1 },
                    ct);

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
