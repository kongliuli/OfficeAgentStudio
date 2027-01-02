using System.Text.Json;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Workspace;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Workspace;

namespace Studio.Host.Endpoints;

public static class OfficeFormatEndpoints
{
    public static IEndpointRouteBuilder MapOfficeFormatEndpoints(this IEndpointRouteBuilder app)
    {
        MapExcelEndpoints(app);
        MapWordEndpoints(app);
        MapPdfEndpoints(app);
        MapPptEndpoints(app);
        return app;
    }

    public static IEndpointRouteBuilder MapExcelEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/excel/snapshot", async (
            string documentId,
            string? workspaceId,
            string? branchId,
            WorkspaceStateRegistry state,
            SqliteHotSnapshotEngine hotEngine,
            WorkspaceDocumentCatalog catalog,
            CancellationToken ct) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(branchId))
                {
                    var wsId = string.IsNullOrWhiteSpace(workspaceId) ? state.DefaultWorkspaceId : workspaceId.Trim();
                    var brId = branchId.Trim();
                    var headCommitId = await hotEngine.GetBranchHeadCommitIdAsync(wsId, brId, ct, documentId);
                    if (!string.IsNullOrWhiteSpace(headCommitId))
                    {
                        var restored = await hotEngine.ReconstructStateAsync(wsId, headCommitId, ct);
                        return Results.Ok(new
                        {
                            documentId,
                            branchId = brId,
                            commitId = restored.CommitId,
                            snapshotJson = restored.SnapshotJson
                        });
                    }
                }

                var json = await catalog.GetExcelUniverJsonAsync(documentId, ct);
                if (json is null) return Results.NotFound(new { error = $"Excel snapshot '{documentId}' not found." });
                return Results.Ok(new { documentId, branchId = branchId?.Trim(), snapshotJson = json });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/excel/export", async (
            ExcelExportHttpRequest req,
            WorkspaceDocumentCatalog catalog,
            CancellationToken ct) =>
        {
            try
            {
                var (outputPath, coldHash, committed) = await catalog.ExportExcelAndCommitColdAsync(
                    req.DocumentId,
                    req.SnapshotJson,
                    req.Message ?? $"Export Excel {req.DocumentId}",
                    ct);

                return Results.Ok(new
                {
                    documentId = req.DocumentId,
                    outputPath,
                    coldCommitHash = coldHash,
                    coldCommitted = committed,
                    downloadUrl = $"/api/excel/download?documentId={Uri.EscapeDataString(req.DocumentId)}"
                });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/excel/download", async (
            string documentId,
            WorkspaceDocumentCatalog catalog,
            CancellationToken ct) =>
        {
            try
            {
                var result = await catalog.ReadExcelBytesAsync(documentId, ct);
                if (result is null)
                {
                    return Results.NotFound(new { error = $"Excel file '{documentId}' not found." });
                }

                return Results.File(
                    result.Value.Bytes,
                    contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileDownloadName: result.Value.FileName);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
        return app;
    }

    public static IEndpointRouteBuilder MapWordEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/word/projection", async (
            string? documentId,
            string? workspaceId,
            string? branchId,
            WorkspaceStateRegistry state,
            SqliteHotSnapshotEngine hotEngine,
            WordDocumentStore wordStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "report-q4-01" : documentId.Trim();
                if (!string.IsNullOrWhiteSpace(branchId))
                {
                    var wsId = string.IsNullOrWhiteSpace(workspaceId) ? state.DefaultWorkspaceId : workspaceId.Trim();
                    var brId = branchId.Trim();
                    var headCommitId = await hotEngine.GetBranchHeadCommitIdAsync(wsId, brId, ct, docId);
                    if (!string.IsNullOrWhiteSpace(headCommitId))
                    {
                        var restored = await hotEngine.ReconstructStateAsync(wsId, headCommitId, ct);
                        var branchProjection = JsonSerializer.Deserialize<WordProjectionResult>(
                            restored.SnapshotJson,
                            new JsonSerializerOptions(JsonSerializerDefaults.Web));
                        if (branchProjection is not null)
                        {
                            return Results.Ok(new
                            {
                                documentId = docId,
                                branchId = brId,
                                commitId = restored.CommitId,
                                projection = branchProjection
                            });
                        }
                    }
                }

                var projection = await wordStore.GetProjectionAsync(docId, ct);
                return Results.Ok(new { documentId = docId, branchId = branchId?.Trim(), projection });
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/word/propose-edit", async (
            WordProposeEditHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (edit, track) = await wordStore.ProposeEditAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordProposeEditRequest(
                        req.BlockId,
                        req.FindText,
                        req.ReplaceText,
                        req.Author ?? "agent:studio",
                        req.ExpectedContentHash),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "word_render_projection",
                    new { documentId = req.DocumentId, projection = track.Projection },
                    ct);

                return Results.Ok(new { edit, track });
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/word/comments", async (
            WordAddCommentHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (comment, track) = await wordStore.AddCommentAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordAddCommentRequest(
                        req.BlockId,
                        req.CommentText,
                        req.AnchorText,
                        req.Author ?? "agent:studio",
                        req.Initials),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "word_render_projection",
                    new { documentId = req.DocumentId, projection = track.Projection },
                    ct);

                return Results.Ok(new { comment, track });
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/word/revisions/resolve", async (
            WordResolveRevisionsHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (resolved, track) = await wordStore.ResolveRevisionsAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    req.RevisionIds,
                    req.Accept,
                    req.Author ?? "human:studio",
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "word_render_projection",
                    new { documentId = req.DocumentId, projection = track.Projection },
                    ct);

                return Results.Ok(new { resolved, track });
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/word/export", async (string? documentId, WordDocumentStore wordStore, CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "report-q4-01" : documentId.Trim();
                var bytes = await wordStore.ReadBytesAsync(docId, createSampleIfMissing: true, ct);
                return Results.File(
                    bytes,
                    contentType: "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                    fileDownloadName: $"{docId}.docx");
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
        return app;
    }

    public static IEndpointRouteBuilder MapPdfEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/pdf/structure", async (
            string? documentId,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "filing-q4-01" : documentId.Trim();
                var structure = await pdfStore.InspectStructureAsync(docId, ct);
                return Results.Ok(new { documentId = docId, structure });
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/pdf/pages", async (
            string? documentId,
            int? startPage,
            int? endPage,
            bool? stripHiddenText,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "filing-q4-01" : documentId.Trim();
                var result = await pdfStore.ReadPagesAsync(
                    docId,
                    startPage ?? 1,
                    endPage,
                    stripHiddenText ?? true,
                    ct);
                return Results.Ok(new { documentId = docId, result });
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/pdf/overlay", async (
            string? documentId,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "filing-q4-01" : documentId.Trim();
                var overlay = await pdfStore.GetOverlayStateAsync(docId, ct);
                return Results.Ok(new { documentId = docId, overlay });
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/pdf/file", async (string? documentId, PdfDocumentStore pdfStore, CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "filing-q4-01" : documentId.Trim();
                var bytes = await pdfStore.ReadBytesAsync(docId, createSampleIfMissing: true, ct);
                return Results.File(bytes, contentType: "application/pdf", fileDownloadName: $"{docId}.pdf");
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/pdf/highlights", async (
            PdfAnnotateHttpRequest req,
            PdfDocumentStore pdfStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (highlight, track) = await pdfStore.AddHighlightOrAnnotationAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PdfAnnotateRequest(
                        req.PageNumber,
                        req.Kind ?? "highlight",
                        req.BBox,
                        req.Color ?? "#FACC15",
                        req.Note,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "pdf_render_overlay",
                    new { documentId = req.DocumentId, overlay = track.OverlayState, focusPage = req.PageNumber },
                    ct);

                return Results.Ok(new { highlight, track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/pdf/organize", async (
            PdfOrganizeHttpRequest req,
            PdfDocumentStore pdfStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var track = await pdfStore.FillFormOrOrganizeAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PdfFillOrOrganizeRequest(
                        req.Action,
                        req.FormFields,
                        req.PageOrder,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "pdf_render_overlay",
                    new { documentId = req.DocumentId, overlay = track.OverlayState },
                    ct);

                return Results.Ok(new { track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
        return app;
    }

    public static IEndpointRouteBuilder MapPptEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/ppt/projection", async (
            string? documentId,
            PptDocumentStore pptStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "deck-q4-01" : documentId.Trim();
                var projection = await pptStore.GetProjectionAsync(docId, ct);
                return Results.Ok(new { documentId = docId, projection });
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/ppt/edit", async (
            PptEditHttpRequest req,
            PptDocumentStore pptStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (edit, track) = await pptStore.EditSlideAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PptEditSlideRequest(
                        req.SlideNumber,
                        req.ShapeId,
                        req.NewText,
                        req.NotesText,
                        req.FontSizePt,
                        req.Bold,
                        req.ExpectedContentHash,
                        req.InsertBox,
                        req.InsertName,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "ppt_render_deck",
                    new { documentId = req.DocumentId, projection = track.Projection, focusSlide = req.SlideNumber, focusShapeId = edit.TargetId },
                    ct);

                return Results.Ok(new { edit, track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/ppt/slides", async (
            PptManageSlidesHttpRequest req,
            PptDocumentStore pptStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await pptStore.ManageSlidesAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PptManageSlidesRequest(
                        req.Action,
                        req.SourceSlideNumber,
                        req.InsertAtSlideNumber,
                        req.DeleteSlideNumber,
                        req.SlideOrder,
                        req.NewTitle,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                await bridge.TryPushEventAsync(
                    req.WorkspaceId,
                    "ppt_render_deck",
                    new { documentId = req.DocumentId, projection = track.Projection },
                    ct);

                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/ppt/audit", async (
            string? documentId,
            PptDocumentStore pptStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "deck-q4-01" : documentId.Trim();
                var audit = await pptStore.AuditLayoutAsync(docId, ct);
                return Results.Ok(new { documentId = docId, audit });
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/ppt/media", async (
            HttpContext ctx,
            string documentId,
            string part,
            PptDocumentStore pptStore,
            CancellationToken ct) =>
        {
            try
            {
                var media = await pptStore.TryResolveCachedMediaFileAsync(documentId.Trim(), part, ct);
                if (media is null) return Results.NotFound();
                ctx.Response.Headers.CacheControl = "public, max-age=86400, immutable";
                return Results.File(media.Value.FilePath, media.Value.ContentType);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/ppt/export", async (string? documentId, PptDocumentStore pptStore, CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "deck-q4-01" : documentId.Trim();
                var bytes = await pptStore.ReadBytesAsync(docId, createSampleIfMissing: true, ct);
                return Results.File(
                    bytes,
                    contentType: "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                    fileDownloadName: $"{docId}.pptx");
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
        return app;
    }
}
