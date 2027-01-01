using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Workspace;

namespace Studio.Host.Mcp.Modules;

/// <summary>
/// Shared MCP tool module exposing workspace listing and Office-Git checkpoint/branch/diff/rollback tools.
/// </summary>
public sealed class WorkspaceGitMcpToolModule : IMcpToolModule
{
    private static readonly Lazy<IReadOnlyList<JsonObject>> CachedTools = new(() => McpToolHelpers.ParseToolDefinitions(ToolSchemasJson));

    private readonly WorkspaceDocumentCatalog _catalog;
    private readonly SqliteHotSnapshotEngine _hotEngine;
    private readonly WordDocumentStore _wordStore;
    private readonly PdfDocumentStore _pdfStore;
    private readonly PptDocumentStore _pptStore;
    private readonly ColdWorkbookExporter _coldExporter;
    private readonly CanvasRpcBridge _bridge;
    private readonly ApprovalGateService _approvalGate;

    public WorkspaceGitMcpToolModule(
        WorkspaceDocumentCatalog catalog,
        SqliteHotSnapshotEngine hotEngine,
        WordDocumentStore wordStore,
        PdfDocumentStore pdfStore,
        PptDocumentStore pptStore,
        ColdWorkbookExporter coldExporter,
        CanvasRpcBridge bridge,
        ApprovalGateService approvalGate)
    {
        _catalog = catalog;
        _hotEngine = hotEngine;
        _wordStore = wordStore;
        _pdfStore = pdfStore;
        _pptStore = pptStore;
        _coldExporter = coldExporter;
        _bridge = bridge;
        _approvalGate = approvalGate;
    }

    public string ModuleId => "workspace-git";

    public IReadOnlyCollection<string> SuiteKinds => ["*"];

    public int Order => 0;

    public static IReadOnlyList<JsonObject> ToolDefinitions => CachedTools.Value;

    public IReadOnlyList<JsonObject> GetToolDefinitions() => CachedTools.Value;

    public bool CanHandle(string toolName) =>
        toolName is "workspace_list_documents" or "git_checkpoint_or_branch" or "git_diff_and_rollback";

    public async Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
    {
        var toolName = context.ToolName;
        var workspaceId = context.WorkspaceId;
        var branchId = context.BranchId;
        var documentId = context.DocumentId;
        var args = context.Arguments;
        var approvalId = context.ApprovalId;

        if (toolName == "workspace_list_documents")
        {
            var docs = await _catalog.ListDocumentsAsync(ct);
            var headCommitId = await _hotEngine.GetBranchHeadCommitIdAsync(workspaceId, branchId, ct, documentId);
            return McpToolHelpers.OkResult(new
            {
                workspace_id = workspaceId,
                branch_id = branchId,
                head_commit_id = headCommitId,
                document_count = docs.Count,
                documents = docs
            });
        }

        if (toolName == "git_checkpoint_or_branch")
        {
            var action = McpToolHelpers.GetRequiredString(args, "action").ToLowerInvariant();
            var message = McpToolHelpers.GetOptionalString(args, "message", $"MCP {action}");
            var targetBranch = McpToolHelpers.GetNullableString(args, "target_branch");

            if (action == "create_branch")
            {
                if (string.IsNullOrWhiteSpace(targetBranch))
                {
                    throw new ArgumentException("target_branch is required when action is 'create_branch'.");
                }
                var fromCommit = McpToolHelpers.GetNullableString(args, "from_commit_id")
                    ?? await _hotEngine.GetBranchHeadCommitIdAsync(workspaceId, branchId, ct, documentId)
                    ?? throw new KeyNotFoundException($"Branch '{branchId}' has no commits yet.");

                var branch = await _hotEngine.CreateBranchAsync(workspaceId, targetBranch, fromCommit, ct);
                return McpToolHelpers.OkResult(new { action, branch });
            }

            if (action == "switch_branch")
            {
                if (string.IsNullOrWhiteSpace(targetBranch))
                {
                    throw new ArgumentException("target_branch is required when action is 'switch_branch'.");
                }
                var targetHead = await _hotEngine.GetBranchHeadCommitIdAsync(workspaceId, targetBranch, ct, documentId)
                    ?? throw new KeyNotFoundException($"Branch '{targetBranch}' does not exist in workspace '{workspaceId}'.");

                var rawArgs = args.GetRawText();
                var hasApproval = !string.IsNullOrWhiteSpace(approvalId) &&
                                  _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                if (!hasApproval)
                {
                    var ticket = _approvalGate.CreatePending(
                        workspaceId,
                        documentId,
                        toolName,
                        "destructive_branch_switch",
                        $"Switch branch to '{targetBranch}' (HEAD {targetHead}) on '{documentId}'",
                        rawArgs);
                    await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                    return McpToolHelpers.ApprovalRequiredResult(ticket);
                }

                var receipt = await WorkspaceGitMcpHandler.ExecuteUnifiedRollbackAsync(
                    workspaceId, targetBranch, targetHead,
                    _hotEngine, _catalog, _wordStore, _pdfStore, _pptStore, _coldExporter, _bridge, ct);
                return McpToolHelpers.OkResult(new { action, branch_id = targetBranch, head_commit_id = targetHead, receipt });
            }

            if (action == "checkpoint")
            {
                var docEntry = await _catalog.GetDocumentAsync(documentId, ct);
                string snapshotJson;
                string? coldCommitHash = null;
                if (docEntry?.Kind == "word")
                {
                    var track = await _wordStore.CheckpointAndTrackAsync(workspaceId, branchId, documentId, "agent:mcp", message, ct);
                    return McpToolHelpers.OkResult(new
                    {
                        action,
                        commit_id = track.HotCommitId,
                        cold_commit_hash = track.ColdCommitHash,
                        is_keyframe = true
                    });
                }
                else if (docEntry?.Kind == "ppt")
                {
                    var track = await _pptStore.CheckpointAndTrackAsync(workspaceId, branchId, documentId, "agent:mcp", message, ct);
                    return McpToolHelpers.OkResult(new
                    {
                        action,
                        commit_id = track.HotCommitId,
                        cold_commit_hash = track.ColdCommitHash,
                        is_keyframe = true
                    });
                }
                else if (docEntry?.Kind == "pdf")
                {
                    snapshotJson = JsonSerializer.Serialize(await _pdfStore.GetOverlayStateAsync(documentId, ct), McpToolHelpers.JsonOptions);
                }
                else
                {
                    var rpcRes = await _bridge.InvokeAsync(
                        workspaceId,
                        "excel_capture_snapshot",
                        JsonSerializer.SerializeToElement(new { document_id = documentId }),
                        TimeSpan.FromSeconds(10),
                        ct);
                    if (!rpcRes.Ok || !rpcRes.Result.HasValue)
                    {
                        throw new InvalidOperationException(rpcRes.Error ?? "Failed to capture Excel canvas snapshot.");
                    }
                    snapshotJson = rpcRes.Result.Value.GetProperty("snapshot_json").GetString() ?? "{}";
                }

                var commit = await _hotEngine.CommitAsync(
                    workspaceId,
                    branchId,
                    documentId,
                    snapshotJson,
                    author: "agent:mcp",
                    message: message,
                    toolTraceJson: JsonSerializer.Serialize(new { tool = toolName, action, kind = docEntry?.Kind ?? "excel", coldCommitHash }, McpToolHelpers.JsonOptions),
                    forceKeyframe: true,
                    ct: ct);

                return McpToolHelpers.OkResult(new { action, commit_id = commit.Commit.CommitId, is_keyframe = commit.Commit.IsKeyframe });
            }

            throw new ArgumentException($"Unsupported git_checkpoint_or_branch action '{action}'.");
        }

        if (toolName == "git_diff_and_rollback")
        {
            var mode = McpToolHelpers.GetRequiredString(args, "mode").ToLowerInvariant();
            var baseCommitId = McpToolHelpers.GetRequiredString(args, "base_commit_id");

            if (mode == "diff")
            {
                var targetCommitId = McpToolHelpers.GetNullableString(args, "target_commit_id")
                    ?? await _hotEngine.GetBranchHeadCommitIdAsync(workspaceId, branchId, ct, documentId)
                    ?? throw new KeyNotFoundException($"Branch '{branchId}' has no HEAD commit.");

                var diff = await _hotEngine.ComputeCommitDiffAsync(workspaceId, baseCommitId, targetCommitId, ct);
                return McpToolHelpers.OkResult(new
                {
                    mode = "diff",
                    base_commit_id = diff.BaseCommitId,
                    target_commit_id = diff.TargetCommitId,
                    change_count = diff.Ops.Count,
                    ops = diff.Ops.Take(200).ToList(),
                    truncated = diff.Ops.Count > 200
                });
            }

            if (mode == "rollback")
            {
                var rawArgs = args.GetRawText();
                var hasApproval = !string.IsNullOrWhiteSpace(approvalId) &&
                                  _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);

                if (!hasApproval)
                {
                    var ticket = _approvalGate.CreatePending(
                        workspaceId,
                        documentId,
                        toolName,
                        "destructive_rollback",
                        $"Roll back branch '{branchId}' to commit '{baseCommitId}'",
                        rawArgs);

                    await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                    return McpToolHelpers.ApprovalRequiredResult(ticket);
                }

                var receipt = await WorkspaceGitMcpHandler.ExecuteUnifiedRollbackAsync(
                    workspaceId, branchId, baseCommitId,
                    _hotEngine, _catalog, _wordStore, _pdfStore, _pptStore, _coldExporter, _bridge, ct);
                return McpToolHelpers.OkResult(new { mode = "rollback", receipt });
            }

            throw new ArgumentException($"Unsupported git_diff_and_rollback mode '{mode}'.");
        }

        throw new InvalidOperationException($"Unsupported workspace/git tool '{toolName}'.");
    }

    private const string ToolSchemasJson = """
    [
      {
        "name": "workspace_list_documents",
        "title": "List Workspace Documents",
        "description": "List all open documents, active Office-Git branch, HEAD commit ID, and readonly lock status in a workspace.",
        "annotations": {
          "readOnlyHint": true,
          "destructiveHint": false,
          "idempotentHint": true,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1, "description": "Explicit workspace identifier (stateless MCP 2026-07-28)." },
            "branch_id": { "type": "string", "minLength": 1, "description": "Optional branch override; defaults to workspace active branch." }
          },
          "required": ["workspace_id"],
          "additionalProperties": false
        }
      },
      {
        "name": "git_checkpoint_or_branch",
        "title": "Create Checkpoint or Branch",
        "description": "Create a named Office-Git checkpoint commit, fork a new branch from any historical commit, or switch active branches.",
        "annotations": {
          "readOnlyHint": false,
          "destructiveHint": false,
          "idempotentHint": false,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "action": { "type": "string", "enum": ["checkpoint", "create_branch", "switch_branch"] },
            "message": { "type": "string", "maxLength": 200 },
            "target_branch": { "type": "string", "pattern": "^[a-zA-Z0-9._/-]{1,64}$" },
            "from_commit_id": { "type": "string" }
          },
          "required": ["workspace_id", "branch_id", "action"],
          "additionalProperties": false
        }
      },
      {
        "name": "git_diff_and_rollback",
        "title": "Semantic Diff and Rollback",
        "description": "Compute a structured semantic diff between two commits, or roll back the active branch HEAD to base_commit_id when mode is rollback and confirm_rollback is true.",
        "annotations": {
          "readOnlyHint": false,
          "destructiveHint": true,
          "idempotentHint": false,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "mode": { "type": "string", "enum": ["diff", "rollback"] },
            "base_commit_id": { "type": "string", "minLength": 1 },
            "target_commit_id": { "type": "string" },
            "confirm_rollback": { "type": "boolean", "default": false }
          },
          "required": ["workspace_id", "branch_id", "mode", "base_commit_id"],
          "additionalProperties": false
        }
      }
    ]
    """;
}
