using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Bridge;
using Studio.Host.GitEngine;
using Studio.Host.Observability;
using Studio.Host.Products;
using Studio.Host.Security;
using Studio.Host.Skills;
using Studio.Host.Workspace;

namespace Studio.Host.Mcp;

public sealed partial class StudioMcpToolExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly WorkspaceStateRegistry _state;
    private readonly WorkspaceDocumentCatalog _catalog;
    private readonly SqliteHotSnapshotEngine _hotEngine;
    private readonly WordDocumentStore? _wordStore;
    private readonly PdfDocumentStore? _pdfStore;
    private readonly PptDocumentStore? _pptStore;
    private readonly ColdWorkbookExporter _coldExporter;
    private readonly CanvasRpcBridge _bridge;
    private readonly CanvasCursorRegistry _cursors;
    private readonly ApprovalGateService _approvalGate;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ProductHostScope? _productScope;

    public StudioMcpToolExecutor(
        WorkspaceStateRegistry state,
        WorkspaceDocumentCatalog catalog,
        SqliteHotSnapshotEngine hotEngine,
        WordDocumentStore? wordStore,
        PdfDocumentStore? pdfStore,
        PptDocumentStore? pptStore,
        ColdWorkbookExporter coldExporter,
        CanvasRpcBridge bridge,
        CanvasCursorRegistry cursors,
        ApprovalGateService approvalGate,
        IHttpContextAccessor httpContextAccessor,
        SkillCatalogService? skillCatalog = null,
        ProductHostScope? productScope = null)
    {
        _state = state;
        _catalog = catalog;
        _hotEngine = hotEngine;
        _wordStore = wordStore;
        _pdfStore = pdfStore;
        _pptStore = pptStore;
        _coldExporter = coldExporter;
        _bridge = bridge;
        _cursors = cursors;
        _approvalGate = approvalGate;
        _httpContextAccessor = httpContextAccessor;
        _skillCatalog = skillCatalog;
        _productScope = productScope;
    }

    private WordDocumentStore RequireWordStore() =>
        _wordStore ?? throw new InvalidOperationException("WordDocumentStore is not configured on this host.");

    private PdfDocumentStore RequirePdfStore() =>
        _pdfStore ?? throw new InvalidOperationException("PdfDocumentStore is not configured on this host.");

    private PptDocumentStore RequirePptStore() =>
        _pptStore ?? throw new InvalidOperationException("PptDocumentStore is not configured on this host.");

    public ValueTask<ListToolsResult> ListToolsAsync(
        RequestContext<ListToolsRequestParams> context,
        CancellationToken ct)
    {
        var httpContext = _httpContextAccessor.HttpContext;
        var routeSuite = _productScope?.Kind ?? ResolveRouteSuiteKind(httpContext);
        var activeKinds = routeSuite is not null
            ? [routeSuite]
            : _state.ResolveActiveKinds(httpContext);
        var jsonTools = McpToolRegistry.GetToolsForKinds(activeKinds);

        var tools = new List<Tool>(jsonTools.Count);
        foreach (var node in jsonTools)
        {
            if (node is null) continue;
            var tool = node.Deserialize<Tool>(JsonOptions);
            if (tool is not null)
            {
                tools.Add(tool);
            }
        }

        return ValueTask.FromResult(new ListToolsResult
        {
            Tools = tools,
            TimeToLive = TimeSpan.FromSeconds(15),
            CacheScope = CacheScope.Private
        });
    }

    public async ValueTask<CallToolResult> CallToolAsync(
        RequestContext<CallToolRequestParams> context,
        CancellationToken ct)
    {
        var toolName = context.Params?.Name;
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return ErrorResult("Missing required MCP tool name.");
        }

        var argsObj = new JsonObject();
        if (context.Params?.Arguments is not null)
        {
            foreach (var kv in context.Params.Arguments)
            {
                argsObj[kv.Key] = JsonNode.Parse(kv.Value.GetRawText());
            }
        }

        using var argsDoc = JsonDocument.Parse(argsObj.ToJsonString());
        var args = argsDoc.RootElement;

        var httpContext = _httpContextAccessor.HttpContext;
        var routeSuite = _productScope?.Kind ?? ResolveRouteSuiteKind(httpContext);
        if (routeSuite is not null && !IsToolAllowedForSuite(toolName, routeSuite))
        {
            return ErrorResult($"Tool '{toolName}' is not enabled on suite endpoint '/mcp/{routeSuite}'.");
        }

        var approvalId = httpContext?.Request.Headers["Mcp-Approval-Id"].ToString();
        if (string.IsNullOrWhiteSpace(approvalId))
        {
            approvalId = GetNullableString(args, "approval_id") ?? string.Empty;
        }

        var traceParent = context.Params?.Meta?["traceparent"]?.GetValue<string>()
            ?? httpContext?.Request.Headers["traceparent"].ToString();
        var traceState = context.Params?.Meta?["tracestate"]?.GetValue<string>()
            ?? httpContext?.Request.Headers["tracestate"].ToString();

        return await ExecuteParsedToolAsync(toolName, args, approvalId, traceParent, traceState, ct);
    }

    public async Task<CallToolResult> ExecuteToolDirectAsync(
        string toolName,
        JsonObject argsObj,
        string? approvalId = null,
        CancellationToken ct = default,
        bool deferCommit = false)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return ErrorResult("Missing required tool name.");
        }

        if (_productScope is not null && !IsToolAllowedForSuite(toolName, _productScope.Kind))
        {
            return ErrorResult($"Tool '{toolName}' is not enabled on product host '{_productScope.Kind}'.");
        }

        using var argsDoc = JsonDocument.Parse(argsObj.ToJsonString());
        var args = argsDoc.RootElement;
        var resolvedApprovalId = !string.IsNullOrWhiteSpace(approvalId)
            ? approvalId.Trim()
            : GetNullableString(args, "approval_id") ?? string.Empty;

        return await ExecuteParsedToolAsync(toolName, args, resolvedApprovalId, traceParent: null, traceState: null, ct, deferCommit);
    }

    private async Task<CallToolResult> ExecuteParsedToolAsync(
        string toolName,
        JsonElement args,
        string approvalId,
        string? traceParent,
        string? traceState,
        CancellationToken ct,
        bool deferCommit = false)
    {
        var workspaceId = GetOptionalString(args, "workspace_id", _state.DefaultWorkspaceId);
        var branchId = GetOptionalString(args, "branch_id", "main");
        var documentId = GetOptionalString(args, "document_id", _state.DefaultDocumentId);

        using var activity = StudioTelemetry.StartMcpToolActivity(
            toolName,
            workspaceId,
            documentId,
            traceParent,
            traceState);

        try
        {
            CallToolResult result;
            if (toolName is "workspace_list_documents" or "git_checkpoint_or_branch" or "git_diff_and_rollback")
            {
                result = await ExecuteWorkspaceOrGitAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
            }
            else if (toolName.StartsWith("skill_", StringComparison.Ordinal))
            {
                result = await ExecuteSkillToolAsync(toolName, args, ct);
            }
            else if (toolName.StartsWith("word_", StringComparison.Ordinal))
            {
                result = await ExecuteWordAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
            }
            else if (toolName.StartsWith("pdf_", StringComparison.Ordinal))
            {
                result = await ExecutePdfAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
            }
            else if (toolName.StartsWith("ppt_", StringComparison.Ordinal))
            {
                result = await ExecutePptAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
            }
            else
            {
                result = await ExecuteExcelAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct, deferCommit);
            }

            if (result.IsError == true)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
            }
            return result;
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            return ErrorResult(ex.Message);
        }
    }

    private async Task<CallToolResult> ExecuteWorkspaceOrGitAsync(
        string toolName,
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        string approvalId,
        CancellationToken ct)
    {
        if (toolName == "workspace_list_documents")
        {
            var docs = await _catalog.ListDocumentsAsync(ct);
            var headCommitId = await _hotEngine.GetBranchHeadCommitIdAsync(workspaceId, branchId, ct, documentId);
            return OkResult(new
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
            var action = GetRequiredString(args, "action").ToLowerInvariant();
            var message = GetOptionalString(args, "message", $"MCP {action}");
            var targetBranch = GetNullableString(args, "target_branch");

            if (action == "create_branch")
            {
                if (string.IsNullOrWhiteSpace(targetBranch))
                {
                    throw new ArgumentException("target_branch is required when action is 'create_branch'.");
                }
                var fromCommit = GetNullableString(args, "from_commit_id")
                    ?? await _hotEngine.GetBranchHeadCommitIdAsync(workspaceId, branchId, ct, documentId)
                    ?? throw new KeyNotFoundException($"Branch '{branchId}' has no commits yet.");

                var branch = await _hotEngine.CreateBranchAsync(workspaceId, targetBranch, fromCommit, ct);
                return OkResult(new { action, branch });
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
                    return ApprovalRequiredResult(ticket);
                }

                var receipt = await WorkspaceGitMcpHandler.ExecuteUnifiedRollbackAsync(
                    workspaceId, targetBranch, targetHead,
                    _hotEngine, _catalog, _wordStore, _pdfStore, _pptStore, _coldExporter, _bridge, ct);
                return OkResult(new { action, branch_id = targetBranch, head_commit_id = targetHead, receipt });
            }

            if (action == "checkpoint")
            {
                var docEntry = await _catalog.GetDocumentAsync(documentId, ct);
                string snapshotJson;
                string? coldCommitHash = null;
                if (docEntry?.Kind == "word")
                {
                    var track = await RequireWordStore().CheckpointAndTrackAsync(workspaceId, branchId, documentId, "agent:mcp", message, ct);
                    return OkResult(new
                    {
                        action,
                        commit_id = track.HotCommitId,
                        cold_commit_hash = track.ColdCommitHash,
                        is_keyframe = true
                    });
                }
                else if (docEntry?.Kind == "ppt")
                {
                    var track = await RequirePptStore().CheckpointAndTrackAsync(workspaceId, branchId, documentId, "agent:mcp", message, ct);
                    return OkResult(new
                    {
                        action,
                        commit_id = track.HotCommitId,
                        cold_commit_hash = track.ColdCommitHash,
                        is_keyframe = true
                    });
                }
                else if (docEntry?.Kind == "pdf")
                {
                    snapshotJson = JsonSerializer.Serialize(await RequirePdfStore().GetOverlayStateAsync(documentId, ct), JsonOptions);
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
                    toolTraceJson: JsonSerializer.Serialize(new { tool = toolName, action, kind = docEntry?.Kind ?? "excel", coldCommitHash }, JsonOptions),
                    forceKeyframe: true,
                    ct: ct);

                return OkResult(new { action, commit_id = commit.Commit.CommitId, is_keyframe = commit.Commit.IsKeyframe });
            }

            throw new ArgumentException($"Unsupported git_checkpoint_or_branch action '{action}'.");
        }

        if (toolName == "git_diff_and_rollback")
        {
            var mode = GetRequiredString(args, "mode").ToLowerInvariant();
            var baseCommitId = GetRequiredString(args, "base_commit_id");

            if (mode == "diff")
            {
                var targetCommitId = GetNullableString(args, "target_commit_id")
                    ?? await _hotEngine.GetBranchHeadCommitIdAsync(workspaceId, branchId, ct, documentId)
                    ?? throw new KeyNotFoundException($"Branch '{branchId}' has no HEAD commit.");

                var diff = await _hotEngine.ComputeCommitDiffAsync(workspaceId, baseCommitId, targetCommitId, ct);
                return OkResult(new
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
                    return ApprovalRequiredResult(ticket);
                }

                var receipt = await WorkspaceGitMcpHandler.ExecuteUnifiedRollbackAsync(
                    workspaceId, branchId, baseCommitId,
                    _hotEngine, _catalog, _wordStore, _pdfStore, _pptStore, _coldExporter, _bridge, ct);
                return OkResult(new { mode = "rollback", receipt });
            }

            throw new ArgumentException($"Unsupported git_diff_and_rollback mode '{mode}'.");
        }

        throw new InvalidOperationException($"Unsupported workspace/git tool '{toolName}'.");
    }

    private async Task<CallToolResult> ExecuteWordAsync(
        string toolName,
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        string approvalId,
        CancellationToken ct)
    {
        var deepResult = await TryExecuteWordDeepToolAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
        if (deepResult is not null)
        {
            return deepResult;
        }

        var wordStore = RequireWordStore();
        object structured = toolName switch
        {
            "word_inspect_outline" => await wordStore.InspectOutlineAsync(documentId, ct),
            "word_read_blocks" => await wordStore.ReadBlocksAsync(
                documentId,
                GetNullableString(args, "start_block_id"),
                args.TryGetProperty("max_blocks", out var maxProp) && maxProp.TryGetInt32(out var maxVal) ? maxVal : 50,
                ct),
            "word_propose_edit" => await ExecuteWordProposeEditAsync(workspaceId, branchId, documentId, args, ct),
            "word_manage_comments" => await ExecuteWordCommentAsync(workspaceId, branchId, documentId, args, ct),
            "word_resolve_revisions" => await ExecuteWordResolveAsync(workspaceId, branchId, documentId, args, ct),
            "word_search_and_replace" => await ExecuteWordSearchAndReplaceAsync(workspaceId, branchId, documentId, args, ct),
            "word_insert_structure" => await ExecuteWordInsertStructureAsync(workspaceId, branchId, documentId, args, ct),
            _ => throw new InvalidOperationException($"Unknown Word MCP tool '{toolName}'.")
        };

        return OkResult(structured);
    }

    private async Task<object> ExecuteWordSearchAndReplaceAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var query = GetRequiredString(args, "query");
        var replaceWith = GetNullableString(args, "replace_with");
        var caseSensitive = args.TryGetProperty("case_sensitive", out var cs) && cs.ValueKind == JsonValueKind.True;
        var dryRun = !args.TryGetProperty("dry_run", out var dr) || dr.ValueKind != JsonValueKind.False;
        var author = GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = GetNullableString(args, "commit_message");

        var (result, track) = await RequireWordStore().SearchAndReplaceAndTrackAsync(
            workspaceId, branchId, documentId, query, replaceWith, caseSensitive, dryRun, author, commitMessage, ct);

        if (track is not null)
        {
            await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);
        }

        return new
        {
            result,
            commit_id = track?.HotCommitId,
            cold_commit_hash = track?.ColdCommitHash,
            cold_committed = track?.ColdCommitted ?? false
        };
    }

    private async Task<object> ExecuteWordInsertStructureAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var kind = GetRequiredString(args, "kind");
        var anchorBlockId = GetNullableString(args, "anchor_block_id");
        var position = GetOptionalString(args, "position", "after");
        var text = GetNullableString(args, "text");
        var author = GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = GetNullableString(args, "commit_message");

        List<string>? items = null;
        if (args.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
        {
            items = itemsProp.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .ToList();
        }

        List<IReadOnlyList<string>>? tableRows = null;
        if (args.TryGetProperty("table_rows", out var rowsProp) && rowsProp.ValueKind == JsonValueKind.Array)
        {
            tableRows = rowsProp.EnumerateArray()
                .Where(r => r.ValueKind == JsonValueKind.Array)
                .Select(r => (IReadOnlyList<string>)r.EnumerateArray()
                    .Select(c => c.ValueKind == JsonValueKind.String ? c.GetString()! : c.ToString())
                    .ToList())
                .ToList();
        }

        var (result, track) = await RequireWordStore().InsertStructureAndTrackAsync(
            workspaceId,
            branchId,
            documentId,
            new WordInsertStructureRequest(kind, anchorBlockId, position, text, items, tableRows, author),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(workspaceId, "word_render_projection", new { documentId, projection = track.Projection }, ct);

        return new
        {
            result,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private async Task<object> ExecuteWordProposeEditAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var blockId = GetRequiredString(args, "block_id");
        var findText = args.TryGetProperty("find_text", out var fProp) && fProp.ValueKind == JsonValueKind.String ? fProp.GetString()! : string.Empty;
        var replaceText = args.TryGetProperty("replace_text", out var rProp) && rProp.ValueKind == JsonValueKind.String ? rProp.GetString()! : string.Empty;
        var expectedHash = GetNullableString(args, "expected_content_hash");
        var author = GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = GetNullableString(args, "commit_message");

        var (edit, track) = await RequireWordStore().ProposeEditAndTrackAsync(
            workspaceId,
            branchId,
            documentId,
            new WordProposeEditRequest(blockId, findText, replaceText, author, expectedHash),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "word_render_projection",
            new { documentId, projection = track.Projection },
            ct);

        return new
        {
            edit,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private async Task<object> ExecuteWordCommentAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var blockId = GetRequiredString(args, "block_id");
        var commentText = GetRequiredString(args, "comment_text");
        var anchorText = GetNullableString(args, "anchor_text");
        var author = GetOptionalString(args, "author", "agent:mcp");
        var initials = GetNullableString(args, "initials");
        var commitMessage = GetNullableString(args, "commit_message");

        var (comment, track) = await RequireWordStore().AddCommentAndTrackAsync(
            workspaceId,
            branchId,
            documentId,
            new WordAddCommentRequest(blockId, commentText, anchorText, author, initials),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "word_render_projection",
            new { documentId, projection = track.Projection },
            ct);

        return new
        {
            comment,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private async Task<object> ExecuteWordResolveAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var accept = args.TryGetProperty("accept", out var acceptProp) && acceptProp.ValueKind == JsonValueKind.True;
        var author = GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = GetNullableString(args, "commit_message");
        List<string>? revisionIds = null;

        if (args.TryGetProperty("revision_ids", out var idsProp) && idsProp.ValueKind == JsonValueKind.Array)
        {
            revisionIds = idsProp.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString()))
                .Select(e => e.GetString()!)
                .ToList();
        }

        var (resolved, track) = await RequireWordStore().ResolveRevisionsAndTrackAsync(
            workspaceId,
            branchId,
            documentId,
            revisionIds,
            accept,
            author,
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "word_render_projection",
            new { documentId, projection = track.Projection },
            ct);

        return new
        {
            resolved,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private async Task<CallToolResult> ExecutePdfAsync(
        string toolName,
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        string approvalId,
        CancellationToken ct)
    {
        var deepResult = await TryExecutePdfDeepToolAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
        if (deepResult is not null) return deepResult;

        object structured = toolName switch
        {
            "pdf_inspect_structure" => await RequirePdfStore().InspectStructureAsync(documentId, ct),
            "pdf_read_pages" => await ExecutePdfReadPagesAsync(workspaceId, documentId, args, ct),
            "pdf_annotate_and_highlight" => await ExecutePdfAnnotateAsync(workspaceId, branchId, documentId, args, ct),
            "pdf_fill_form_or_organize" => await ExecutePdfOrganizeAsync(workspaceId, branchId, documentId, args, ct),
            "pdf_search_text" => await ExecutePdfSearchTextAsync(documentId, args, ct),
            "pdf_extract_tables" => await ExecutePdfExtractTablesAsync(documentId, args, ct),
            _ => throw new InvalidOperationException($"Unknown PDF MCP tool '{toolName}'.")
        };

        return OkResult(structured);
    }

    private Task<PdfSearchResult> ExecutePdfSearchTextAsync(string documentId, JsonElement args, CancellationToken ct)
    {
        var query = GetRequiredString(args, "query");
        var useRegex = args.TryGetProperty("use_regex", out var rx) && rx.ValueKind == JsonValueKind.True;
        var caseSensitive = args.TryGetProperty("case_sensitive", out var cs) && cs.ValueKind == JsonValueKind.True;
        var maxResults = args.TryGetProperty("max_results", out var mr) && mr.TryGetInt32(out var mv) ? mv : 30;
        return RequirePdfStore().SearchTextAsync(documentId, query, useRegex, caseSensitive, maxResults, ct);
    }

    private Task<PdfExtractTablesResult> ExecutePdfExtractTablesAsync(string documentId, JsonElement args, CancellationToken ct)
    {
        var startPage = args.TryGetProperty("start_page", out var sp) && sp.TryGetInt32(out var sv) ? sv : 1;
        int? endPage = args.TryGetProperty("end_page", out var ep) && ep.TryGetInt32(out var ev) ? ev : null;
        return RequirePdfStore().ExtractTablesAsync(documentId, startPage, endPage, ct);
    }

    private async Task<object> ExecutePdfReadPagesAsync(
        string workspaceId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var startPage = args.TryGetProperty("start_page", out var sp) && sp.TryGetInt32(out var spVal) ? spVal : 1;
        int? endPage = args.TryGetProperty("end_page", out var ep) && ep.TryGetInt32(out var epVal) ? epVal : null;
        var stripHidden = !args.TryGetProperty("strip_hidden_text", out var sh) || sh.ValueKind != JsonValueKind.False;

        var result = await RequirePdfStore().ReadPagesAsync(documentId, startPage, endPage, stripHidden, ct);

        if (result.Pages.Count > 0)
        {
            var firstPage = result.Pages[0];
            var boxes = firstPage.Blocks.Take(12).Select(b => b.BBox).ToList();
            await _bridge.TryPushEventAsync(
                workspaceId,
                "pdf_focus_highlight",
                new
                {
                    documentId,
                    pageNumber = firstPage.PageNumber,
                    bboxes = boxes,
                    statusLabel = $"Reading PDF page {result.StartPage}{(result.EndPage > result.StartPage ? $"-{result.EndPage}" : string.Empty)}"
                },
                ct);
        }

        return result;
    }

    private async Task<object> ExecutePdfAnnotateAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        if (!args.TryGetProperty("page_number", out var pageProp) || !pageProp.TryGetInt32(out var pageNumber))
        {
            throw new ArgumentException("Missing required integer argument 'page_number'.");
        }

        if (!args.TryGetProperty("bbox", out var bboxProp) || bboxProp.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Missing required object argument 'bbox'.");
        }

        var bbox = new NormalizedBBox(
            bboxProp.GetProperty("x0").GetDouble(),
            bboxProp.GetProperty("y0").GetDouble(),
            bboxProp.GetProperty("x1").GetDouble(),
            bboxProp.GetProperty("y1").GetDouble());

        var kind = GetOptionalString(args, "kind", "highlight");
        var color = GetOptionalString(args, "color", "#FACC15");
        var note = GetNullableString(args, "note");
        var author = GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = GetNullableString(args, "commit_message");

        var (highlight, track) = await RequirePdfStore().AddHighlightOrAnnotationAsync(
            workspaceId,
            branchId,
            documentId,
            new PdfAnnotateRequest(pageNumber, kind, bbox, color, note, author),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "pdf_render_overlay",
            new { documentId, overlay = track.OverlayState, focusPage = pageNumber },
            ct);

        return new
        {
            highlight,
            commit_id = track.HotCommitId,
            total_highlights = track.OverlayState.Highlights.Count
        };
    }

    private async Task<object> ExecutePdfOrganizeAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var action = GetRequiredString(args, "action");
        var author = GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = GetNullableString(args, "commit_message");

        Dictionary<string, string>? formFields = null;
        if (args.TryGetProperty("form_fields", out var ffProp) && ffProp.ValueKind == JsonValueKind.Object)
        {
            formFields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in ffProp.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    formFields[prop.Name] = prop.Value.GetString() ?? string.Empty;
                }
            }
        }

        List<int>? pageOrder = null;
        if (args.TryGetProperty("page_order", out var poProp) && poProp.ValueKind == JsonValueKind.Array)
        {
            pageOrder = poProp.EnumerateArray()
                .Where(e => e.TryGetInt32(out _))
                .Select(e => e.GetInt32())
                .ToList();
        }

        var track = await RequirePdfStore().FillFormOrOrganizeAsync(
            workspaceId,
            branchId,
            documentId,
            new PdfFillOrOrganizeRequest(action, formFields, pageOrder, author),
            commitMessage,
            ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "pdf_render_overlay",
            new { documentId, overlay = track.OverlayState },
            ct);

        return new
        {
            action,
            commit_id = track.HotCommitId,
            overlay = track.OverlayState
        };
    }

    private async Task<CallToolResult> ExecutePptAsync(
        string toolName,
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        string approvalId,
        CancellationToken ct)
    {
        var deepResult = await TryExecutePptDeepToolAsync(toolName, workspaceId, branchId, documentId, args, approvalId, ct);
        if (deepResult is not null) return deepResult;

        if (toolName == "ppt_manage_slides")
        {
            var action = GetRequiredString(args, "action");
            if (action.Equals("delete_slide", StringComparison.OrdinalIgnoreCase))
            {
                var rawArgs = args.GetRawText();
                var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                               _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                if (!approved)
                {
                    var delNum = args.TryGetProperty("delete_slide_number", out var dp) && dp.TryGetInt32(out var dn) ? dn : 0;
                    var ticket = _approvalGate.CreatePending(
                        workspaceId,
                        documentId,
                        toolName,
                        "destructive_slide_delete",
                        $"Delete slide #{delNum} from presentation '{documentId}'",
                        rawArgs);

                    await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                    return ApprovalRequiredResult(ticket);
                }
            }
        }

        var pptStore = RequirePptStore();
        object structured = toolName switch
        {
            "ppt_inspect_deck" => await pptStore.InspectDeckAsync(documentId, ct),
            "ppt_read_slide" => await ExecutePptReadSlideAsync(workspaceId, documentId, args, ct),
            "ppt_edit_slide_content" => await ExecutePptEditSlideAsync(workspaceId, branchId, documentId, args, ct),
            "ppt_manage_slides" => await ExecutePptManageSlidesAsync(workspaceId, branchId, documentId, args, ct),
            "ppt_audit_layout" => await pptStore.AuditLayoutAsync(documentId, ct),
            "ppt_read_slides_batch" => await ExecutePptReadSlidesBatchAsync(documentId, args, ct),
            "ppt_search_and_replace" => await ExecutePptSearchAndReplaceAsync(workspaceId, branchId, documentId, args, ct),
            _ => throw new InvalidOperationException($"Unknown PPT MCP tool '{toolName}'.")
        };

        return OkResult(structured);
    }

    private Task<PptReadSlidesBatchResult> ExecutePptReadSlidesBatchAsync(string documentId, JsonElement args, CancellationToken ct)
    {
        List<int>? slideNumbers = null;
        if (args.TryGetProperty("slide_numbers", out var snProp) && snProp.ValueKind == JsonValueKind.Array)
        {
            slideNumbers = snProp.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out _))
                .Select(e => e.GetInt32())
                .ToList();
        }
        var startSlide = args.TryGetProperty("start_slide", out var ss) && ss.TryGetInt32(out var ssv) ? ssv : 1;
        int? endSlide = args.TryGetProperty("end_slide", out var es) && es.TryGetInt32(out var esv) ? esv : null;
        var includeNotes = !args.TryGetProperty("include_notes", out var inc) || inc.ValueKind != JsonValueKind.False;
        return RequirePptStore().ReadSlidesBatchAsync(documentId, slideNumbers, startSlide, endSlide, includeNotes, ct);
    }

    private async Task<object> ExecutePptSearchAndReplaceAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var query = GetRequiredString(args, "query");
        var replaceWith = GetNullableString(args, "replace_with");
        var caseSensitive = args.TryGetProperty("case_sensitive", out var cs) && cs.ValueKind == JsonValueKind.True;
        var dryRun = !args.TryGetProperty("dry_run", out var dr) || dr.ValueKind != JsonValueKind.False;
        var author = GetOptionalString(args, "author", "agent:mcp");
        var commitMessage = GetNullableString(args, "commit_message");

        var (result, track) = await RequirePptStore().SearchAndReplaceAndTrackAsync(
            workspaceId, branchId, documentId, query, replaceWith, caseSensitive, dryRun, author, commitMessage, ct);

        if (track is not null)
        {
            await _bridge.TryPushEventAsync(workspaceId, "ppt_render_deck", new { documentId, projection = track.Projection }, ct);
        }

        return new
        {
            result,
            commit_id = track?.HotCommitId,
            cold_commit_hash = track?.ColdCommitHash,
            cold_committed = track?.ColdCommitted ?? false
        };
    }

    private async Task<object> ExecutePptReadSlideAsync(
        string workspaceId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var slideNum = args.TryGetProperty("slide_number", out var sp) && sp.TryGetInt32(out var sv) ? sv : 1;
        var detail = await RequirePptStore().ReadSlideAsync(documentId, slideNum, ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "ppt_focus_shape",
            new
            {
                documentId,
                slideNumber = detail.SlideNumber,
                shapeId = detail.Shapes.FirstOrDefault()?.ShapeId,
                statusLabel = $"Reading PPT slide {detail.SlideNumber}"
            },
            ct);

        return detail;
    }

    private async Task<object> ExecutePptEditSlideAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var slideNum = args.TryGetProperty("slide_number", out var sp) && sp.TryGetInt32(out var sv)
            ? sv
            : throw new ArgumentException("Missing required integer argument 'slide_number'.");

        NormalizedBBox? insertBox = null;
        if (args.TryGetProperty("insert_box", out var bp) && bp.ValueKind == JsonValueKind.Object)
        {
            insertBox = new NormalizedBBox(
                bp.GetProperty("x0").GetDouble(),
                bp.GetProperty("y0").GetDouble(),
                bp.GetProperty("x1").GetDouble(),
                bp.GetProperty("y1").GetDouble());
        }

        var req = new PptEditSlideRequest(
            SlideNumber: slideNum,
            ShapeId: GetNullableString(args, "shape_id"),
            NewText: GetNullableString(args, "new_text"),
            NotesText: GetNullableString(args, "notes_text"),
            FontSizePt: args.TryGetProperty("font_size_pt", out var fp) && fp.TryGetDouble(out var fv) ? fv : null,
            Bold: args.TryGetProperty("bold", out var boldProp) && boldProp.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? boldProp.GetBoolean()
                : null,
            ExpectedContentHash: GetNullableString(args, "expected_content_hash"),
            InsertBox: insertBox,
            InsertName: GetNullableString(args, "insert_name"),
            Author: GetOptionalString(args, "author", "agent:mcp"));

        var commitMessage = GetNullableString(args, "commit_message");
        var (edit, track) = await RequirePptStore().EditSlideAndTrackAsync(workspaceId, branchId, documentId, req, commitMessage, ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "ppt_render_deck",
            new { documentId, projection = track.Projection, focusSlide = slideNum, focusShapeId = edit.TargetId },
            ct);

        return new
        {
            edit,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    private async Task<object> ExecutePptManageSlidesAsync(
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        CancellationToken ct)
    {
        var action = GetRequiredString(args, "action");
        List<int>? slideOrder = null;
        if (args.TryGetProperty("slide_order", out var so) && so.ValueKind == JsonValueKind.Array)
        {
            slideOrder = so.EnumerateArray()
                .Where(e => e.TryGetInt32(out _))
                .Select(e => e.GetInt32())
                .ToList();
        }

        var req = new PptManageSlidesRequest(
            Action: action,
            SourceSlideNumber: args.TryGetProperty("source_slide_number", out var ssn) && ssn.TryGetInt32(out var ssv) ? ssv : null,
            InsertAtSlideNumber: args.TryGetProperty("insert_at_slide_number", out var ian) && ian.TryGetInt32(out var iav) ? iav : null,
            DeleteSlideNumber: args.TryGetProperty("delete_slide_number", out var dsn) && dsn.TryGetInt32(out var dsv) ? dsv : null,
            SlideOrder: slideOrder,
            NewTitle: GetNullableString(args, "new_title"),
            Author: GetOptionalString(args, "author", "agent:mcp"));

        var commitMessage = GetNullableString(args, "commit_message");
        var (result, track) = await RequirePptStore().ManageSlidesAndTrackAsync(workspaceId, branchId, documentId, req, commitMessage, ct);

        await _bridge.TryPushEventAsync(
            workspaceId,
            "ppt_render_deck",
            new { documentId, projection = track.Projection },
            ct);

        return new
        {
            result,
            commit_id = track.HotCommitId,
            cold_commit_hash = track.ColdCommitHash,
            cold_committed = track.ColdCommitted
        };
    }

    public static string? ResolveRouteSuiteKind(HttpContext? httpContext)
    {
        var path = httpContext?.Request.Path.Value;
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (path.StartsWith("/mcp/excel", StringComparison.OrdinalIgnoreCase)) return "excel";
        if (path.StartsWith("/mcp/word", StringComparison.OrdinalIgnoreCase)) return "word";
        if (path.StartsWith("/mcp/pdf", StringComparison.OrdinalIgnoreCase)) return "pdf";
        if (path.StartsWith("/mcp/ppt", StringComparison.OrdinalIgnoreCase)) return "ppt";
        return null;
    }

    public static bool IsToolAllowedForSuite(string toolName, string suiteKind)
    {
        if (toolName.StartsWith("workspace_", StringComparison.Ordinal) ||
            toolName.StartsWith("git_", StringComparison.Ordinal) ||
            toolName.StartsWith("skill_", StringComparison.Ordinal))
        {
            return true;
        }
        return toolName.StartsWith($"{suiteKind}_", StringComparison.Ordinal);
    }

    private static readonly HashSet<string> AllowedExcelAndCanvasTools = new(StringComparer.Ordinal)
    {
        "workspace_focus_viewport",
        "excel_inspect_workbook",
        "excel_read_range",
        "excel_apply_edits",
        "excel_modify_structure",
        "excel_manage_visuals",
        "excel_audit_formulas",
        "excel_query_and_aggregate",
        "excel_search_and_replace",
        "excel_write_table",
        "excel_transform_range"
    };

    private async Task<CallToolResult> ExecuteExcelAsync(
        string toolName,
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        string approvalId,
        CancellationToken ct,
        bool deferCommit = false)
    {
        if (!AllowedExcelAndCanvasTools.Contains(toolName))
        {
            return ErrorResult($"Unknown or disallowed MCP tool '{toolName}'.");
        }

        var (cursorId, agentName, cursorColor) = ResolveCursorIdentity(args, _httpContextAccessor.HttpContext);

        // Handle viewport cursor clear actions directly without requiring an active canvas RPC.
        if (toolName == "workspace_focus_viewport")
        {
            var vpAction = GetOptionalString(args, "action", "focus").ToLowerInvariant();
            if (vpAction is "clear" or "clear_all")
            {
                var removed = vpAction == "clear_all"
                    ? _cursors.ClearWorkspace(workspaceId)
                    : (_cursors.Remove(workspaceId, cursorId) ? 1 : 0);
                var remaining = _cursors.ListActive(workspaceId);
                await _bridge.TryPushEventAsync(workspaceId, "canvas_cursors_sync", new { workspaceId, cursors = remaining }, ct);
                return OkResult(new { action = vpAction, cursor_id = vpAction == "clear" ? cursorId : null, removed, active_cursors = remaining.Count });
            }
        }

        var isMutatingSearch = toolName == "excel_search_and_replace" &&
                               args.TryGetProperty("dry_run", out var drProp) &&
                               drProp.ValueKind == JsonValueKind.False;
        var requiresApprovalCheck = toolName is "excel_apply_edits" or "excel_modify_structure" or "excel_manage_visuals" or "excel_write_table" or "excel_transform_range" ||
                                    isMutatingSearch;

        if (requiresApprovalCheck)
        {
            var docEntry = await _catalog.GetDocumentAsync(documentId, ct);
            var structureAction = GetOptionalString(args, "action", string.Empty).ToLowerInvariant();
            var isDestructiveStructure = toolName == "excel_modify_structure" &&
                structureAction is "delete_rows" or "delete_columns" or "delete_sheet";

            if (docEntry?.ReadOnlyLocked == true || isDestructiveStructure)
            {
                var rawArgs = args.GetRawText();
                var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                               _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                if (!approved)
                {
                    var reason = docEntry?.ReadOnlyLocked == true ? "readonly_locked_workbook" : "destructive_structure_change";
                    var summary = docEntry?.ReadOnlyLocked == true
                        ? $"Write '{toolName}' on complexity-locked workbook '{documentId}'"
                        : $"Execute '{GetOptionalString(args, "action", "delete")}' on '{documentId}'";

                    var ticket = _approvalGate.CreatePending(
                        workspaceId,
                        documentId,
                        toolName,
                        reason,
                        summary,
                        rawArgs);

                    await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                    return ApprovalRequiredResult(ticket);
                }
            }
        }

        // Enrich RPC args with resolved multi-cursor identity and broadcast presence update.
        var enrichedObj = JsonNode.Parse(args.GetRawText())?.AsObject() ?? new JsonObject();
        enrichedObj["cursor_id"] = cursorId;
        enrichedObj["agent_name"] = agentName;
        enrichedObj["color"] = cursorColor;

        var sheetName = GetNullableString(args, "sheet_name") ?? GetNullableString(args, "new_sheet_name");
        var anchor = ResolveExcelCursorAnchor(toolName, args);
        var phase = GetOptionalString(args, "phase", InferExcelCursorPhase(toolName, isMutatingSearch));
        var statusLabel = GetOptionalString(args, "status_label", BuildFriendlyExcelCursorLabel(toolName, args));
        var ttlMs = args.TryGetProperty("ttl_ms", out var ttlProp) && ttlProp.TryGetInt32(out var ttlVal)
            ? ttlVal
            : CanvasCursorRegistry.DefaultTtlMs;

        _cursors.Upsert(workspaceId, cursorId, documentId, agentName, cursorColor, sheetName, anchor, phase, statusLabel, ttlMs);
        await _bridge.TryPushEventAsync(
            workspaceId,
            "canvas_cursors_sync",
            new { workspaceId, cursors = _cursors.ListActive(workspaceId) },
            ct);

        using var enrichedDoc = JsonDocument.Parse(enrichedObj.ToJsonString());
        var rpcResult = await _bridge.InvokeAsync(workspaceId, toolName, enrichedDoc.RootElement, TimeSpan.FromSeconds(15), ct);
        if (!rpcResult.Ok)
        {
            return ErrorResult(rpcResult.Error ?? "Canvas execution failed.");
        }

        JsonNode? structuredNode = rpcResult.Result.HasValue
            ? JsonNode.Parse(rpcResult.Result.Value.GetRawText())
            : null;

        var isHotCommitTool = toolName is "excel_apply_edits" or "excel_modify_structure" or "excel_manage_visuals" or "excel_write_table" or "excel_transform_range" ||
                              isMutatingSearch;

        if (isHotCommitTool &&
            structuredNode is JsonObject resultObj &&
            resultObj.TryGetPropertyValue("snapshot_json", out var snapshotNode) &&
            snapshotNode?.GetValue<string>() is { Length: > 0 } snapshotJson)
        {
            if (!deferCommit)
            {
                var commitMessage = GetOptionalString(
                    args,
                    "commit_message",
                    BuildFriendlyExcelCommitSummary(toolName, args));

                var toolTraceJson = JsonSerializer.Serialize(new
                {
                    tool = toolName,
                    cursorId,
                    agentName,
                    status = resultObj["status"]?.GetValue<string>(),
                    appliedCount = resultObj["applied_count"]?.GetValue<int?>()
                });

                var commitResult = await _hotEngine.CommitAsync(
                    workspaceId,
                    branchId,
                    documentId,
                    snapshotJson,
                    author: agentName,
                    message: commitMessage,
                    toolTraceJson: toolTraceJson,
                    ct: ct);

                resultObj.Remove("snapshot_json");
                resultObj["commit_id"] = commitResult.Commit.CommitId;
            }
        }

        var text = structuredNode?.ToJsonString() ?? "{}";
        JsonElement? structuredElement = null;
        if (structuredNode is not null)
        {
            using var parsed = JsonDocument.Parse(text);
            structuredElement = parsed.RootElement.Clone();
        }

        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = text }],
            StructuredContent = structuredElement
        };
    }

    private (string CursorId, string AgentName, string Color) ResolveCursorIdentity(JsonElement args, HttpContext? httpContext)
    {
        var cursorId = GetNullableString(args, "cursor_id")
            ?? NullIfBlank(httpContext?.Request.Headers["X-Agent-Id"].ToString())
            ?? NullIfBlank(httpContext?.Request.Headers["Mcp-Session-Id"].ToString())
            ?? "agent:mcp";

        var agentName = GetNullableString(args, "agent_name")
            ?? NullIfBlank(httpContext?.Request.Headers["X-Agent-Name"].ToString())
            ?? (string.Equals(cursorId, "agent:mcp", StringComparison.OrdinalIgnoreCase)
                ? "MCP Agent"
                : (cursorId.Length <= 24 ? cursorId : cursorId[..24]));

        var preferredColor = GetNullableString(args, "color")
            ?? NullIfBlank(httpContext?.Request.Headers["X-Agent-Color"].ToString());
        var color = CanvasCursorRegistry.ResolveColor(cursorId, preferredColor);

        return (cursorId.Trim(), agentName.Trim(), color);
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string ResolveExcelCursorAnchor(string toolName, JsonElement args)
    {
        if (GetNullableString(args, "anchor") is { } anchor) return anchor;
        if (GetNullableString(args, "range_a1") is { } rangeA1) return rangeA1;
        if (GetNullableString(args, "trace_cell_a1") is { } traceCell) return traceCell;
        if (GetNullableString(args, "start_a1") is { } startA1) return startA1;
        if (args.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array && edits.GetArrayLength() > 0)
        {
            var first = edits[0].TryGetProperty("a1", out var f) ? f.GetString() : null;
            var last = edits[edits.GetArrayLength() - 1].TryGetProperty("a1", out var l) ? l.GetString() : null;
            if (!string.IsNullOrWhiteSpace(first))
            {
                return !string.IsNullOrWhiteSpace(last) && last != first ? $"{first}:{last}" : first;
            }
        }
        if (args.TryGetProperty("range_writes", out var rw) && rw.ValueKind == JsonValueKind.Array && rw.GetArrayLength() > 0)
        {
            var rwStart = rw[0].TryGetProperty("start_a1", out var s) ? s.GetString() : null;
            if (!string.IsNullOrWhiteSpace(rwStart)) return rwStart;
        }
        return toolName == "excel_inspect_workbook" ? "A1:D6" : "A1";
    }

    private static string InferExcelCursorPhase(string toolName, bool isMutatingSearch) =>
        toolName switch
        {
            "excel_inspect_workbook" or "excel_read_range" or "excel_audit_formulas" or "excel_query_and_aggregate" => "reading",
            "excel_search_and_replace" => isMutatingSearch ? "executing" : "reading",
            _ => "executing"
        };

    private static string BuildFriendlyExcelCursorLabel(string toolName, JsonElement args) =>
        toolName switch
        {
            "excel_inspect_workbook" => "正在检视工作簿结构",
            "excel_read_range" => $"正在读取 {GetOptionalString(args, "range_a1", "选区")}",
            "excel_apply_edits" => "正在批量写入单元格",
            "excel_modify_structure" => $"正在调整结构：{GetOptionalString(args, "action", "")}",
            "excel_manage_visuals" => "正在更新条件格式/校验",
            "excel_audit_formulas" => GetNullableString(args, "trace_cell_a1") is { } tc ? $"正在追踪 {tc} 依赖" : "正在审计公式错误",
            "excel_query_and_aggregate" => "正在筛选聚合分析",
            "excel_search_and_replace" => args.TryGetProperty("dry_run", out var d) && d.ValueKind == JsonValueKind.False ? "正在批量查找替换" : "正在检索匹配项",
            "excel_write_table" => "正在写入结构化数据表",
            "excel_transform_range" => $"正在执行区域转换：{GetOptionalString(args, "operation", "")}",
            _ => "正在操作表格"
        };

    private static string BuildFriendlyExcelCommitSummary(string toolName, JsonElement args)
    {
        var sheetName = GetOptionalString(args, "sheet_name", "当前工作表");
        if (toolName == "excel_apply_edits")
        {
            if (args.TryGetProperty("edits", out var editsProp) && editsProp.ValueKind == JsonValueKind.Array)
            {
                var count = editsProp.GetArrayLength();
                var firstA1 = count > 0 && editsProp[0].TryGetProperty("a1", out var a1) ? a1.GetString() : null;
                var lastA1 = count > 1 && editsProp[count - 1].TryGetProperty("a1", out var a2) ? a2.GetString() : null;
                var span = !string.IsNullOrWhiteSpace(firstA1)
                    ? (!string.IsNullOrWhiteSpace(lastA1) && lastA1 != firstA1 ? $"{firstA1}~{lastA1}" : firstA1)
                    : string.Empty;
                return count == 1 && !string.IsNullOrWhiteSpace(span)
                    ? $"更新「{sheetName}」单元格 {span}"
                    : $"更新「{sheetName}」{count} 处单元格{(string.IsNullOrWhiteSpace(span) ? "" : $"（{span}）")}";
            }
            if (args.TryGetProperty("range_writes", out var rwProp) && rwProp.ValueKind == JsonValueKind.Array)
            {
                return $"批量写入「{sheetName}」{rwProp.GetArrayLength()} 个二维区域";
            }
            return $"更新「{sheetName}」表格内容";
        }

        if (toolName == "excel_write_table")
        {
            var rowCount = args.TryGetProperty("rows", out var rp) && rp.ValueKind == JsonValueKind.Array ? rp.GetArrayLength() : 0;
            return $"向「{sheetName}」写入数据表（{rowCount} 行）";
        }

        if (toolName == "excel_transform_range")
        {
            var op = GetOptionalString(args, "operation", string.Empty).ToLowerInvariant();
            var range = GetOptionalString(args, "range_a1", string.Empty);
            return op switch
            {
                "sort" => $"对「{sheetName}」{range} 排序",
                "deduplicate" => $"对「{sheetName}」{range} 去重",
                "fill_down" => $"对「{sheetName}」{range} 向下填充",
                "clear_contents" => $"清空「{sheetName}」{range} 内容",
                "auto_fit_columns" => $"自适应「{sheetName}」{range} 列宽",
                _ => $"转换「{sheetName}」{range} 数据"
            };
        }

        if (toolName == "excel_search_and_replace")
        {
            var q = GetOptionalString(args, "query", string.Empty);
            return $"在「{sheetName}」批量替换「{q}」";
        }

        if (toolName == "excel_modify_structure")
        {
            var action = GetOptionalString(args, "action", string.Empty).ToLowerInvariant();
            var count = args.TryGetProperty("count", out var c) && c.TryGetInt32(out var cv) ? cv : 1;
            return action switch
            {
                "insert_rows" => $"在「{sheetName}」插入 {count} 行",
                "delete_rows" => $"在「{sheetName}」删除 {count} 行",
                "insert_columns" => $"在「{sheetName}」插入 {count} 列",
                "delete_columns" => $"在「{sheetName}」删除 {count} 列",
                "add_sheet" => $"新建工作表「{GetOptionalString(args, "new_sheet_name", sheetName)}」",
                "copy_sheet" => $"复制工作表「{sheetName}」为「{GetOptionalString(args, "target_sheet_name", GetOptionalString(args, "new_sheet_name", "副本"))}」",
                "delete_sheet" => $"删除工作表「{sheetName}」",
                "rename_sheet" => $"重命名工作表为「{GetOptionalString(args, "new_sheet_name", sheetName)}」",
                "merge_cells" => $"合并「{sheetName}」单元格 {GetOptionalString(args, "range_a1", "")}",
                "unmerge_cells" => $"拆分「{sheetName}」合并单元格 {GetOptionalString(args, "range_a1", "")}",
                "freeze_panes" => $"设置「{sheetName}」冻结窗格",
                _ => $"调整「{sheetName}」表格结构"
            };
        }

        if (toolName == "excel_manage_visuals")
        {
            var op = GetOptionalString(args, "operation", string.Empty).ToLowerInvariant();
            var range = GetOptionalString(args, "range_a1", string.Empty);
            var rangeText = string.IsNullOrWhiteSpace(range) ? "" : $" {range}";
            return op switch
            {
                "set_conditional_format" => $"为「{sheetName}」{rangeText} 设置条件格式",
                "set_data_validation" => $"为「{sheetName}」{rangeText} 设置数据校验",
                "clear_rules" => $"清除「{sheetName}」{rangeText} 格式规则",
                _ => $"调整「{sheetName}」样式与规则"
            };
        }

        return $"更新「{sheetName}」内容";
    }

    private static CallToolResult OkResult(object structured)
    {
        var element = JsonSerializer.SerializeToElement(structured, JsonOptions);
        var text = element.GetRawText();
        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = text }],
            StructuredContent = element
        };
    }

    private static CallToolResult ErrorResult(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }]
    };

    private static CallToolResult ApprovalRequiredResult(ApprovalTicket ticket)
    {
        var payload = new
        {
            status = "input_required",
            approval_id = ticket.ApprovalId,
            tool_name = ticket.ToolName,
            reason = ticket.Reason,
            summary = ticket.Summary,
            instruction = $"Approve ticket '{ticket.ApprovalId}' in Office Agent Studio UI, then retry with Mcp-Approval-Id header or arguments.approval_id."
        };

        var element = JsonSerializer.SerializeToElement(payload, JsonOptions);
        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = element.GetRawText() }],
            StructuredContent = element
        };
    }

    private static string GetRequiredString(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(prop.GetString()))
        {
            return prop.GetString()!;
        }
        throw new ArgumentException($"Missing required string argument '{propertyName}'.");
    }

    private static string GetOptionalString(JsonElement element, string propertyName, string fallback) =>
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(prop.GetString())
            ? prop.GetString()!
            : fallback;

    private static string? GetNullableString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(prop.GetString())
            ? prop.GetString()
            : null;
}
