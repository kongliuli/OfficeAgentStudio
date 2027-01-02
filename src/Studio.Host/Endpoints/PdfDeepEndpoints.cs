using Studio.Core.Bridge;
using Studio.Host.Adapters.Pdf;

namespace Studio.Host.Endpoints;

public sealed record PdfExportBakedHttpRequest(string DocumentId);

public sealed record PdfCompareHttpRequest(
    string BaselineDocumentId,
    string RevisedDocumentId,
    int? StartPage = null,
    int? EndPage = null,
    bool? IgnoreWhitespace = null,
    bool? IgnoreCase = null);

public sealed record PdfBatchFillFormsHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    IReadOnlyList<IReadOnlyDictionary<string, string>>? Records = null,
    string? CsvContent = null,
    IReadOnlyDictionary<string, string>? FieldMapping = null,
    string? OutputPrefix = null,
    string? FileNameField = null,
    bool Flatten = false,
    string? Author = null,
    string? CommitMessage = null);

public sealed record PdfManagePagesHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string Action,
    IReadOnlyList<string>? SourceDocumentIds = null,
    IReadOnlyList<int>? Pages = null,
    string? SplitRanges = null,
    int RotateDegrees = 90,
    string? WatermarkText = null,
    double WatermarkOpacity = 0.2,
    IReadOnlyList<PdfRedactRegion>? RedactRegions = null,
    string? OutputDocumentId = null,
    bool Overwrite = false,
    string? Author = null,
    string? CommitMessage = null);

public static class PdfDeepEndpoints
{
    public static IEndpointRouteBuilder MapPdfDeepEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/pdf/export-baked", async (
            PdfExportBakedHttpRequest req,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(req.DocumentId) ? "filing-q4-01" : req.DocumentId.Trim();
                var result = await pdfStore.ExportBakedAsync(docId, ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidDataException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/pdf/download-baked", async (
            string documentId,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                var bytes = await pdfStore.ReadBakedBytesAsync(documentId.Trim(), ct);
                if (bytes is null)
                {
                    return Results.NotFound(new { error = $"Baked PDF '{documentId}' not found. Call POST /api/pdf/export-baked first." });
                }

                return Results.File(
                    bytes,
                    contentType: "application/pdf",
                    fileDownloadName: $"{documentId.Trim()}.baked.pdf");
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/pdf/manage-pages", async (
            PdfManagePagesHttpRequest req,
            PdfDocumentStore pdfStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var result = await pdfStore.ManagePagesAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new PdfManagePagesRequest(
                        req.Action,
                        req.SourceDocumentIds,
                        req.Pages,
                        req.SplitRanges,
                        req.RotateDegrees,
                        req.WatermarkText,
                        req.WatermarkOpacity,
                        req.RedactRegions,
                        req.OutputDocumentId,
                        req.Overwrite,
                        req.Author ?? "human:studio"),
                    req.CommitMessage,
                    ct);

                if (!string.Equals(req.Action, "split", StringComparison.OrdinalIgnoreCase))
                {
                    var overlay = await pdfStore.GetOverlayStateAsync(result.DocumentId, ct);
                    await bridge.TryPushEventAsync(
                        req.WorkspaceId,
                        "pdf_render_overlay",
                        new { documentId = result.DocumentId, overlay },
                        ct);
                }

                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or FileNotFoundException or InvalidDataException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/pdf/forms", async (
            string? documentId,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "filing-q4-01" : documentId.Trim();
                var result = await pdfStore.InspectFormsAsync(docId, ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/pdf/markdown", async (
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
                var result = await pdfStore.ExtractMarkdownAsync(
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

        app.MapPost("/api/pdf/compare", async (
            PdfCompareHttpRequest req,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(req.BaselineDocumentId) || string.IsNullOrWhiteSpace(req.RevisedDocumentId))
                {
                    return Results.BadRequest(new { error = "Both baselineDocumentId and revisedDocumentId are required." });
                }

                var result = await pdfStore.CompareDocumentsAsync(
                    req.BaselineDocumentId.Trim(),
                    req.RevisedDocumentId.Trim(),
                    req.StartPage ?? 1,
                    req.EndPage,
                    req.IgnoreWhitespace ?? true,
                    req.IgnoreCase ?? false,
                    ct);
                return Results.Ok(result);
            }
            catch (FileNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or InvalidDataException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/pdf/layout-analysis", async (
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
                var result = await pdfStore.AnalyzeLayoutAndVisionAsync(
                    docId,
                    startPage ?? 1,
                    endPage,
                    stripHiddenText ?? true,
                    ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/pdf/forms/batch-fill", async (
            PdfBatchFillFormsHttpRequest req,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(req.DocumentId) ? "filing-q4-01" : req.DocumentId.Trim();
                var wsId = string.IsNullOrWhiteSpace(req.WorkspaceId) ? "pdf-main" : req.WorkspaceId.Trim();
                var brId = string.IsNullOrWhiteSpace(req.BranchId) ? "main" : req.BranchId.Trim();
                var result = await pdfStore.BatchFillFormsAsync(
                    wsId,
                    brId,
                    docId,
                    new PdfBatchFillFormsRequest(
                        Records: req.Records,
                        CsvContent: req.CsvContent,
                        FieldMapping: req.FieldMapping,
                        OutputPrefix: req.OutputPrefix,
                        FileNameField: req.FileNameField,
                        Flatten: req.Flatten,
                        Author: string.IsNullOrWhiteSpace(req.Author) ? "human:studio" : req.Author.Trim()),
                    req.CommitMessage,
                    ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidDataException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapDelete("/api/pdf/overlay/highlight", async (
            string workspaceId,
            string branchId,
            string documentId,
            string highlightId,
            PdfDocumentStore pdfStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var track = await pdfStore.DeleteHighlightAsync(workspaceId, branchId, documentId, highlightId, ct);
                await bridge.TryPushEventAsync(
                    workspaceId,
                    "pdf_render_overlay",
                    new { documentId, overlay = track.OverlayState },
                    ct);
                return Results.Ok(new { track });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        return app;
    }
}
