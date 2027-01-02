using System.Text.Json;
using Studio.Core.Agent;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Core.Workspace;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Mcp;
using Studio.Host.Workspace;

namespace Studio.Host.Endpoints;

public static class WorkspaceAndGitEndpoints
{
    public static IEndpointRouteBuilder MapWorkspaceAndGitEndpoints(this IEndpointRouteBuilder app)
    {
        app.Map("/ws/canvas/{workspaceId}", async (
            HttpContext ctx,
            string workspaceId,
            CanvasRpcBridge bridge) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var origin = ctx.Request.Headers.Origin.ToString();
            if (!string.IsNullOrWhiteSpace(origin) && !IsAllowedLocalOrigin(origin, ctx.Request.Host))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
            await bridge.AttachCanvasAsync(workspaceId, socket, ctx.RequestAborted);
        });

        app.MapGet("/api/canvas/cursors", (
            string? workspaceId,
            WorkspaceStateRegistry state,
            CanvasCursorRegistry cursorRegistry) =>
        {
            var wsId = string.IsNullOrWhiteSpace(workspaceId) ? state.DefaultWorkspaceId : workspaceId.Trim();
            var cursors = cursorRegistry.ListActive(wsId);
            return Results.Ok(new { workspaceId = wsId, cursors });
        });

        app.MapPost("/api/canvas/cursors", async (
            CanvasCursorsUpsertRequest req,
            WorkspaceStateRegistry state,
            CanvasCursorRegistry cursorRegistry,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            var wsId = string.IsNullOrWhiteSpace(req.WorkspaceId) ? state.DefaultWorkspaceId : req.WorkspaceId.Trim();

            if (req.Cursors is { Count: > 0 })
            {
                foreach (var item in req.Cursors)
                {
                    if (string.IsNullOrWhiteSpace(item.CursorId)) continue;
                    cursorRegistry.Upsert(
                        wsId,
                        item.CursorId,
                        item.DocumentId,
                        item.AgentName,
                        item.Color,
                        item.SheetName,
                        item.Anchor ?? "A1",
                        item.Phase ?? "reading",
                        item.StatusLabel ?? item.AgentName ?? item.CursorId,
                        item.TtlMs ?? CanvasCursorRegistry.DefaultTtlMs);
                }
            }
            else if (!string.IsNullOrWhiteSpace(req.CursorId))
            {
                cursorRegistry.Upsert(
                    wsId,
                    req.CursorId,
                    req.DocumentId,
                    req.AgentName,
                    req.Color,
                    req.SheetName,
                    req.Anchor ?? "A1",
                    req.Phase ?? "reading",
                    req.StatusLabel ?? req.AgentName ?? req.CursorId,
                    req.TtlMs ?? CanvasCursorRegistry.DefaultTtlMs);
            }
            else
            {
                return Results.BadRequest(new { error = "Provide 'cursorId' or a non-empty 'cursors' list." });
            }

            var active = cursorRegistry.ListActive(wsId);
            await bridge.TryPushEventAsync(wsId, "canvas_cursors_sync", new { workspaceId = wsId, cursors = active }, ct);
            return Results.Ok(new { workspaceId = wsId, cursors = active });
        });

        app.MapDelete("/api/canvas/cursors", async (
            string? workspaceId,
            string? cursorId,
            WorkspaceStateRegistry state,
            CanvasCursorRegistry cursorRegistry,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            var wsId = string.IsNullOrWhiteSpace(workspaceId) ? state.DefaultWorkspaceId : workspaceId.Trim();
            int removed;
            if (!string.IsNullOrWhiteSpace(cursorId))
            {
                removed = cursorRegistry.Remove(wsId, cursorId) ? 1 : 0;
            }
            else
            {
                removed = cursorRegistry.ClearWorkspace(wsId);
            }

            var active = cursorRegistry.ListActive(wsId);
            await bridge.TryPushEventAsync(wsId, "canvas_cursors_sync", new { workspaceId = wsId, cursors = active }, ct);
            return Results.Ok(new { workspaceId = wsId, removed, cursors = active });
        });

        app.MapGet("/api/git/graph", async (
            string? workspaceId,
            string? documentId,
            int? limit,
            WorkspaceStateRegistry state,
            SqliteHotSnapshotEngine hotEngine,
            CancellationToken ct) =>
        {
            var graph = await hotEngine.GetCommitGraphAsync(
                workspaceId ?? state.DefaultWorkspaceId,
                documentId ?? state.DefaultDocumentId,
                Math.Clamp(limit ?? 100, 1, 500),
                ct);

            return Results.Ok(graph);
        });

        app.MapPost("/api/git/checkpoint", async (
            ManualCheckpointRequest req,
            SqliteHotSnapshotEngine hotEngine,
            CancellationToken ct) =>
        {
            var result = await hotEngine.CommitAsync(
                req.WorkspaceId,
                req.BranchId,
                req.DocumentId,
                req.SnapshotJson,
                author: req.Author ?? "human:studio",
                message: req.Message,
                forceKeyframe: req.ForceKeyframe,
                ct: ct);

            return Results.Ok(result);
        });

        app.MapPost("/api/git/rollback", async (
            RollbackRequest req,
            SqliteHotSnapshotEngine hotEngine,
            WorkspaceDocumentCatalog catalog,
            ColdWorkbookExporter coldExporter,
            CanvasRpcBridge bridge,
            IServiceProvider serviceProvider,
            CancellationToken ct) =>
        {
            try
            {
                var wordStore = serviceProvider.GetService<WordDocumentStore>();
                var pdfStore = serviceProvider.GetService<PdfDocumentStore>();
                var pptStore = serviceProvider.GetService<PptDocumentStore>();

                var receipt = await WorkspaceGitMcpHandler.ExecuteUnifiedRollbackAsync(
                    req.WorkspaceId,
                    req.BranchId,
                    req.TargetCommitId,
                    hotEngine,
                    catalog,
                    wordStore,
                    pdfStore,
                    pptStore,
                    coldExporter,
                    bridge,
                    ct);

                return Results.Ok(receipt);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/git/branch", async (
            CreateBranchHttpRequest req,
            WorkspaceStateRegistry state,
            SqliteHotSnapshotEngine hotEngine,
            CancellationToken ct) =>
        {
            try
            {
                var wsId = string.IsNullOrWhiteSpace(req.WorkspaceId) ? state.DefaultWorkspaceId : req.WorkspaceId.Trim();
                var baseCommit = !string.IsNullOrWhiteSpace(req.FromCommitId)
                    ? req.FromCommitId.Trim()
                    : await hotEngine.GetBranchHeadCommitIdAsync(wsId, req.SourceBranchId ?? "main", ct, req.DocumentId);

                if (string.IsNullOrWhiteSpace(baseCommit))
                {
                    return Results.BadRequest(new { error = "No base commit found to branch from." });
                }

                var branch = await hotEngine.CreateBranchAsync(wsId, req.NewBranchId.Trim(), baseCommit, ct);
                return Results.Ok(new { branch });
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/git/snapshot", async (
            string? workspaceId,
            string commitId,
            WorkspaceStateRegistry state,
            SqliteHotSnapshotEngine hotEngine,
            CancellationToken ct) =>
        {
            try
            {
                var wsId = string.IsNullOrWhiteSpace(workspaceId) ? state.DefaultWorkspaceId : workspaceId.Trim();
                var restored = await hotEngine.ReconstructStateAsync(wsId, commitId, ct);
                return Results.Ok(new
                {
                    commitId = restored.CommitId,
                    snapshotJson = restored.SnapshotJson,
                    deltasReplayed = restored.DeltasReplayed
                });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        app.MapGet("/api/git/diff", async (
            string? workspaceId,
            string baseCommitId,
            string targetCommitId,
            WorkspaceStateRegistry state,
            SqliteHotSnapshotEngine hotEngine,
            CancellationToken ct) =>
        {
            try
            {
                var wsId = string.IsNullOrWhiteSpace(workspaceId) ? state.DefaultWorkspaceId : workspaceId.Trim();
                var diff = await hotEngine.ComputeCommitDiffAsync(wsId, baseCommitId, targetCommitId, ct);
                return Results.Ok(new
                {
                    baseCommitId = diff.BaseCommitId,
                    targetCommitId = diff.TargetCommitId,
                    changeCount = diff.Ops.Count,
                    ops = diff.Ops.Take(200).ToList(),
                    truncated = diff.Ops.Count > 200
                });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        app.MapPost("/api/git/cold-commit", async (
            ColdCommitRequest req,
            WorkspaceDocumentCatalog catalog,
            NativeGitColdRepository coldRepo,
            CancellationToken ct) =>
        {
            try
            {
                DocumentIdGuard.Validate(req.DocumentId, nameof(req.DocumentId));
                var doc = await catalog.GetDocumentAsync(req.DocumentId, ct);
                if (doc is null || !File.Exists(doc.FilePath))
                {
                    return Results.NotFound(new { error = $"Managed document '{req.DocumentId}' not found in workspace catalog." });
                }

                var result = await coldRepo.CommitDocumentAsync(
                    req.DocumentId,
                    doc.FilePath,
                    req.Message,
                    req.AuthorName ?? "Office Agent Studio",
                    req.AuthorEmail ?? "studio@local.officegit",
                    ct);

                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is FileNotFoundException or ArgumentException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/git/cold-export", async (
            string documentId,
            string? gitRef,
            string? fileName,
            ColdWorkbookExporter exporter,
            CancellationToken ct) =>
        {
            try
            {
                var bytes = await exporter.ExportOoxmlAsync(documentId, gitRef, ct);
                var downloadName = string.IsNullOrWhiteSpace(fileName)
                    ? $"{documentId}-{(string.IsNullOrWhiteSpace(gitRef) ? "HEAD" : gitRef)}.xlsx"
                    : fileName.Trim();

                return Results.File(
                    bytes,
                    contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileDownloadName: downloadName);
            }
            catch (Exception ex) when (ex is ArgumentException or DirectoryNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/workspace/documents", async (
            WorkspaceDocumentCatalog catalog,
            CancellationToken ct) =>
        {
            var docs = await catalog.ListDocumentsAsync(ct);
            return Results.Ok(new { documents = docs });
        });

        app.MapPost("/api/workspace/documents/upload", async (
            HttpRequest request,
            WorkspaceStateRegistry state,
            WorkspaceDocumentCatalog catalog,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Expected multipart/form-data upload." });
            }

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "Missing non-empty 'file' field in multipart form." });
            }

            var workspaceId = form["workspaceId"].FirstOrDefault();
            var branchId = form["branchId"].FirstOrDefault();
            var requestedDocId = form["documentId"].FirstOrDefault();
            var wsId = string.IsNullOrWhiteSpace(workspaceId) ? state.DefaultWorkspaceId : workspaceId.Trim();
            var brId = string.IsNullOrWhiteSpace(branchId) ? "main" : branchId.Trim();

            await using var uploadStream = file.OpenReadStream();

            try
            {
                var receipt = await catalog.ImportFileStreamAsync(
                    wsId,
                    brId,
                    file.FileName,
                    uploadStream,
                    requestedDocId,
                    deferColdCommit: true,
                    ct);
                if (receipt.Document.Kind == "excel" && !string.IsNullOrWhiteSpace(receipt.UniverSnapshotJson))
                {
                    try
                    {
                        await bridge.InvokeAsync(
                            wsId,
                            "git_apply_snapshot",
                            JsonSerializer.SerializeToElement(new { snapshot_json = receipt.UniverSnapshotJson }),
                            TimeSpan.FromSeconds(10),
                            ct);
                    }
                    catch (InvalidOperationException)
                    {
                        // Canvas not attached yet; frontend can fetch via /api/excel/snapshot
                    }
                }
                return Results.Ok(receipt);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).DisableAntiforgery();

        app.MapPost("/api/workspace/active-kinds", (
            WorkspaceActiveKindsRequest req,
            WorkspaceStateRegistry state,
            McpToolRegistry toolRegistry,
            IServiceProvider serviceProvider) =>
        {
            var wsId = string.IsNullOrWhiteSpace(req.WorkspaceId) ? state.DefaultWorkspaceId : req.WorkspaceId.Trim();
            var productScope = serviceProvider.GetService<ProductHostScope>();
            var requestedKinds = productScope is not null
                ? [productScope.Kind]
                : req.DocumentKinds;
            var kinds = state.SetActiveKinds(wsId, requestedKinds);
            var activeTools = toolRegistry.GetToolsForKinds(kinds.Length == 0 ? null : kinds);
            return Results.Ok(new { workspaceId = wsId, documentKinds = kinds, activeToolCount = activeTools.Count });
        });

        app.MapGet("/api/approvals", (string? workspaceId, string? status, ApprovalGateService approvalGate) =>
        {
            return Results.Ok(new { tickets = approvalGate.ListTickets(workspaceId, status) });
        });

        app.MapPost("/api/approvals/{approvalId}/decide", (
            string approvalId,
            ApprovalDecisionRequest req,
            ApprovalGateService approvalGate) =>
        {
            try
            {
                var ticket = approvalGate.Decide(approvalId, req.Approve, req.Note);
                return Results.Ok(new { ticket });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/chat", async (
            ChatRequest req,
            OpenAiAgentService agentService,
            CancellationToken ct) =>
        {
            try
            {
                var resp = await agentService.RunChatAsync(req, ct);
                return Results.Ok(resp);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        return app;
    }

    private static bool IsAllowedLocalOrigin(string origin, HostString requestHost)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https")) return false;
        var isLocalHost = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                          uri.Host.Equals("127.0.0.1", StringComparison.Ordinal) ||
                          uri.Host.Equals("::1", StringComparison.Ordinal) ||
                          uri.Host.Equals("[::1]", StringComparison.Ordinal);
        if (!isLocalHost) return false;
        if (requestHost.Port.HasValue && uri.Port != requestHost.Port.Value) return false;
        return true;
    }
}
