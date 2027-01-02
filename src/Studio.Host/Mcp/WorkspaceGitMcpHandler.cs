using System.Text.Json;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Security;
using Studio.Host.Workspace;

namespace Studio.Host.Mcp;

public sealed record UnifiedRollbackReceipt(
    string CommitId,
    string BranchId,
    string DocumentId,
    string DocumentKind,
    int DeltasReplayed,
    bool CanvasSynced,
    string? CanvasError = null,
    string? RestoredColdCommitHash = null);

public static class WorkspaceGitMcpHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<UnifiedRollbackReceipt> ExecuteUnifiedRollbackAsync(
        string workspaceId,
        string branchId,
        string targetCommitId,
        SqliteHotSnapshotEngine hotEngine,
        WorkspaceDocumentCatalog catalog,
        WordDocumentStore? wordStore,
        PdfDocumentStore? pdfStore,
        PptDocumentStore? pptStore,
        ColdWorkbookExporter coldExporter,
        CanvasRpcBridge bridge,
        CancellationToken ct)
    {
        var meta = await hotEngine.GetCommitMetadataAsync(workspaceId, targetCommitId, ct)
            ?? throw new KeyNotFoundException($"Commit '{targetCommitId}' not found in workspace '{workspaceId}'.");

        var reconstructed = await hotEngine.ReconstructStateAsync(workspaceId, targetCommitId, ct);
        var docEntry = await catalog.GetDocumentAsync(meta.DocumentId, ct);
        var kind = InferDocumentKind(docEntry?.Kind, meta.ToolTraceJson, reconstructed.SnapshotJson);

        if (kind == "word")
        {
            if (wordStore is null)
            {
                throw new InvalidOperationException("WordDocumentStore is not configured on this host.");
            }
            var coldHash = ExtractColdCommitHash(meta.ToolTraceJson);
            WordProjectionResult projection;
            if (!string.IsNullOrWhiteSpace(coldHash))
            {
                projection = await wordStore.RestoreFromColdCommitAsync(meta.DocumentId, coldHash, coldExporter, ct);
            }
            else
            {
                throw new InvalidOperationException(
                    $"Word commit '{targetCommitId}' has no cold Git snapshot hash and cannot be safely restored on disk.");
            }

            var restored = await hotEngine.RollbackBranchAsync(workspaceId, branchId, targetCommitId, ct);

            var pushed = await bridge.TryPushEventAsync(
                workspaceId,
                "word_render_projection",
                new { documentId = meta.DocumentId, projection },
                ct);

            return new UnifiedRollbackReceipt(
                restored.CommitId,
                branchId,
                meta.DocumentId,
                "word",
                restored.DeltasReplayed,
                pushed,
                pushed ? null : "No active canvas attached (file restored on disk).",
                coldHash);
        }

        if (kind == "ppt")
        {
            if (pptStore is null)
            {
                throw new InvalidOperationException("PptDocumentStore is not configured on this host.");
            }
            var coldHash = ExtractColdCommitHash(meta.ToolTraceJson);
            PptDeckProjection projection;
            if (!string.IsNullOrWhiteSpace(coldHash))
            {
                projection = await pptStore.RestoreFromColdCommitAsync(meta.DocumentId, coldHash, coldExporter, ct);
            }
            else
            {
                throw new InvalidOperationException(
                    $"PPT commit '{targetCommitId}' has no cold Git snapshot hash and cannot be safely restored on disk.");
            }

            var restored = await hotEngine.RollbackBranchAsync(workspaceId, branchId, targetCommitId, ct);

            var pushed = await bridge.TryPushEventAsync(
                workspaceId,
                "ppt_render_deck",
                new { documentId = meta.DocumentId, projection },
                ct);

            return new UnifiedRollbackReceipt(
                restored.CommitId,
                branchId,
                meta.DocumentId,
                "ppt",
                restored.DeltasReplayed,
                pushed,
                pushed ? null : "No active canvas attached (deck restored on disk).",
                coldHash);
        }

        if (kind == "pdf")
        {
            if (pdfStore is null)
            {
                throw new InvalidOperationException("PdfDocumentStore is not configured on this host.");
            }
            var overlay = await pdfStore.RestoreOverlayFromJsonAsync(meta.DocumentId, reconstructed.SnapshotJson, ct);
            var restored = await hotEngine.RollbackBranchAsync(workspaceId, branchId, targetCommitId, ct);
            var pushed = await bridge.TryPushEventAsync(
                workspaceId,
                "pdf_render_overlay",
                new { documentId = meta.DocumentId, overlay },
                ct);

            return new UnifiedRollbackReceipt(
                restored.CommitId,
                branchId,
                meta.DocumentId,
                "pdf",
                restored.DeltasReplayed,
                pushed,
                pushed ? null : "No active canvas attached (overlay restored on disk).");
        }

        // Default: Excel canvas rollback
        var excelRestored = await hotEngine.RollbackBranchAsync(workspaceId, branchId, targetCommitId, ct);
        var rpcParams = JsonSerializer.SerializeToElement(new
        {
            snapshot_json = excelRestored.SnapshotJson
        });

        try
        {
            var canvasResult = await bridge.InvokeAsync(
                workspaceId,
                "git_apply_snapshot",
                rpcParams,
                TimeSpan.FromSeconds(10),
                ct);

            return new UnifiedRollbackReceipt(
                excelRestored.CommitId,
                branchId,
                meta.DocumentId,
                "excel",
                excelRestored.DeltasReplayed,
                canvasResult.Ok,
                canvasResult.Error);
        }
        catch (InvalidOperationException ex)
        {
            return new UnifiedRollbackReceipt(
                excelRestored.CommitId,
                branchId,
                meta.DocumentId,
                "excel",
                excelRestored.DeltasReplayed,
                false,
                ex.Message);
        }
    }

    private static string InferDocumentKind(string? catalogKind, string? toolTraceJson, string snapshotJson)
    {
        if (!string.IsNullOrWhiteSpace(catalogKind)) return catalogKind;

        if (!string.IsNullOrWhiteSpace(toolTraceJson))
        {
            if (toolTraceJson.Contains("\"kind\":\"word\"", StringComparison.OrdinalIgnoreCase) ||
                toolTraceJson.Contains("word_", StringComparison.OrdinalIgnoreCase))
            {
                return "word";
            }
            if (toolTraceJson.Contains("\"kind\":\"ppt\"", StringComparison.OrdinalIgnoreCase) ||
                toolTraceJson.Contains("ppt_", StringComparison.OrdinalIgnoreCase))
            {
                return "ppt";
            }
            if (toolTraceJson.Contains("pdf_", StringComparison.OrdinalIgnoreCase))
            {
                return "pdf";
            }
        }

        if (snapshotJson.Contains("\"pendingRevisions\"", StringComparison.Ordinal)) return "word";
        if (snapshotJson.Contains("\"slideCount\"", StringComparison.Ordinal) &&
            snapshotJson.Contains("\"aspectRatio\"", StringComparison.Ordinal)) return "ppt";
        if (snapshotJson.Contains("\"highlights\"", StringComparison.Ordinal) &&
            snapshotJson.Contains("\"pageOrder\"", StringComparison.Ordinal)) return "pdf";

        return "excel";
    }

    private static string? ExtractColdCommitHash(string? toolTraceJson)
    {
        if (string.IsNullOrWhiteSpace(toolTraceJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(toolTraceJson);
            if (doc.RootElement.TryGetProperty("coldCommitHash", out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
        }
        catch (JsonException)
        {
            // Ignore legacy non-JSON trace
        }
        return null;
    }
}
