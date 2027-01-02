using Studio.Core.Agent;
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

public sealed record WordReorderOutlineHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string SourceHeadingBlockId,
    string TargetHeadingBlockId,
    string? Position = "before",
    string? Author = null,
    string? CommitMessage = null);

public sealed record WordApplyCommentHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string CommentId,
    string? Mode = "adopt",
    string? ReplacementText = null,
    bool ResolveComment = false,
    ChatModelConfig? ModelConfig = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record WordFillTemplateHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    Dictionary<string, string> Values,
    bool ApplyToDocument = true,
    bool Download = false,
    string? Author = null,
    string? CommitMessage = null);

public sealed record WordMailMergeHttpRequest(
    string DocumentId,
    List<Dictionary<string, string>> Records,
    string? OutputFormat = "zip",
    string? FileNamePattern = null);

public sealed record WordInsertStructureHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string Kind,
    string? AnchorBlockId = null,
    string? Position = "after",
    string? Text = null,
    List<string>? Items = null,
    List<List<string>>? TableRows = null,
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

        app.MapPost("/api/word/outline/reorder", async (
            WordReorderOutlineHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await wordStore.ReorderOutlineSectionAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordReorderOutlineRequest(
                        req.SourceHeadingBlockId,
                        req.TargetHeadingBlockId,
                        string.IsNullOrWhiteSpace(req.Position) ? "before" : req.Position!,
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

        app.MapPost("/api/word/comments/apply", async (
            WordApplyCommentHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var (result, track) = await wordStore.ApplyCommentActionAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordApplyCommentRequest(
                        req.CommentId,
                        string.IsNullOrWhiteSpace(req.Mode) ? "adopt" : req.Mode!,
                        req.ReplacementText,
                        req.ResolveComment,
                        string.IsNullOrWhiteSpace(req.Author) ? "agent:word-ai" : req.Author!),
                    req.ModelConfig,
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

        app.MapGet("/api/word/template/placeholders", async (
            string? documentId,
            WordDocumentStore wordStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "report-q4-01" : documentId.Trim();
                var result = await wordStore.InspectTemplatePlaceholdersAsync(docId, ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/word/template/fill", async (
            WordFillTemplateHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            HttpResponse httpResponse,
            CancellationToken ct) =>
        {
            try
            {
                if (req.Download || !req.ApplyToDocument)
                {
                    var (bytes, fillRes) = await wordStore.ExportFilledTemplateAsync(req.DocumentId, req.Values ?? new Dictionary<string, string>(), ct);
                    httpResponse.Headers["X-Template-Replaced"] = fillRes.ReplacedCount.ToString();
                    return Results.File(
                        bytes,
                        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                        $"{req.DocumentId}-filled.docx");
                }

                var (result, track) = await wordStore.FillTemplateAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordFillTemplateRequest(
                        req.Values ?? new Dictionary<string, string>(),
                        ApplyToDocument: true,
                        Author: string.IsNullOrWhiteSpace(req.Author) ? "human:studio" : req.Author!),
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

        app.MapPost("/api/word/template/mail-merge", async (
            WordMailMergeHttpRequest req,
            WordDocumentStore wordStore,
            HttpResponse httpResponse,
            CancellationToken ct) =>
        {
            try
            {
                var records = (req.Records ?? [])
                    .Select(r => (IReadOnlyDictionary<string, string>)(r ?? new Dictionary<string, string>()))
                    .ToList();
                var result = await wordStore.BatchMailMergeAsync(
                    req.DocumentId,
                    new WordMailMergeRequest(
                        records,
                        string.IsNullOrWhiteSpace(req.OutputFormat) ? "zip" : req.OutputFormat!,
                        req.FileNamePattern),
                    ct);

                httpResponse.Headers["X-MailMerge-Records"] = result.RecordCount.ToString();
                httpResponse.Headers["X-MailMerge-Replacements"] = result.TotalReplacements.ToString();
                return Results.File(result.Bytes, result.ContentType, result.FileName);
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/word/insert-structure", async (
            WordInsertStructureHttpRequest req,
            WordDocumentStore wordStore,
            CancellationToken ct) =>
        {
            try
            {
                var tableRows = req.TableRows?
                    .Select(r => (IReadOnlyList<string>)(r ?? []))
                    .ToList();
                var (result, track) = await wordStore.InsertStructureAndTrackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.DocumentId,
                    new WordInsertStructureRequest(
                        Kind: req.Kind,
                        AnchorBlockId: req.AnchorBlockId,
                        Position: string.IsNullOrWhiteSpace(req.Position) ? "after" : req.Position!,
                        Text: req.Text,
                        Items: req.Items,
                        TableRows: tableRows,
                        Author: string.IsNullOrWhiteSpace(req.Author) ? "human:studio" : req.Author!),
                    req.CommitMessage,
                    ct);
                return Results.Ok(new { result, track });
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
    }
}
