using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Studio.Core.Agent;
using Studio.Core.GitEngine;
using Studio.Core.Security;

namespace Studio.Host.Adapters.Word;

public sealed record WordMutationTrackReceipt(
    string DocumentId,
    string HotCommitId,
    string ColdCommitHash,
    bool ColdCommitted,
    WordProjectionResult Projection);

public sealed class WordDocumentStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _docsRoot;
    private readonly OpenXmlWordEngine _engine;
    private readonly WordDeepEngine _deepEngine;
    private readonly SqliteHotSnapshotEngine _hotEngine;
    private readonly NativeGitColdRepository _coldRepo;
    private readonly DocumentLockRegistry _locks;

    public WordDocumentStore(
        string docsRoot,
        OpenXmlWordEngine engine,
        SqliteHotSnapshotEngine hotEngine,
        NativeGitColdRepository coldRepo,
        DocumentLockRegistry? locks = null,
        WordDeepEngine? deepEngine = null)
    {
        _docsRoot = Path.GetFullPath(docsRoot);
        Directory.CreateDirectory(_docsRoot);
        _engine = engine;
        _deepEngine = deepEngine ?? new WordDeepEngine();
        _hotEngine = hotEngine;
        _coldRepo = coldRepo;
        _locks = locks ?? DocumentLockRegistry.Shared;
    }

    private Task<IDisposable> AcquireDocLockAsync(string documentId, CancellationToken ct) =>
        _locks.AcquireAsync($"word:{documentId}", ct);

    public string ResolveDocxPath(string documentId, bool createSampleIfMissing = true)
    {
        ValidateDocumentId(documentId);
        var path = DocumentIdGuard.ResolveSafePath(_docsRoot, $"{documentId}.docx");
        if (createSampleIfMissing && !File.Exists(path))
        {
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                CreateDefaultSampleDocument(tmp);
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                DocumentIdGuard.TryDeleteFile(tmp);
                throw;
            }
        }
        return path;
    }

    public async Task<byte[]> ReadBytesAsync(string documentId, bool createSampleIfMissing = true, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId, createSampleIfMissing);
        return await File.ReadAllBytesAsync(path, ct);
    }

    public async Task<WordOutlineResult> InspectOutlineAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        return _engine.InspectOutline(path);
    }

    public async Task<IReadOnlyList<WordBlockRecord>> ReadBlocksAsync(
        string documentId,
        string? startBlockId = null,
        int maxBlocks = 50,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        return _engine.ReadBlocks(path, startBlockId, maxBlocks);
    }

    public async Task<WordProjectionResult> GetProjectionAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        return _engine.BuildProjection(path);
    }

    public async Task<WordMutationTrackReceipt> CheckpointAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        string author,
        string message,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        return await RecordTracksLockedAsync(
            workspaceId,
            branchId,
            documentId,
            path,
            author,
            message,
            new { tool = "git_checkpoint_or_branch", action = "checkpoint" },
            forceKeyframe: true,
            ct);
    }

    public async Task<(WordProposeEditResult Edit, WordMutationTrackReceipt Track)> ProposeEditAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordProposeEditRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var edit = _engine.ProposeEdit(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? BuildEditSummary(request.FindText, request.ReplaceText)
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                request.Author,
                message,
                new { tool = "word_propose_edit", request.BlockId, edit.DeletedRevisionId, edit.InsertedRevisionId },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (edit, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(WordAddCommentResult Comment, WordMutationTrackReceipt Track)> AddCommentAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordAddCommentRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var comment = _engine.AddComment(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"添加审阅批注：{TruncateText(request.CommentText, 24)}"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                request.Author,
                message,
                new { tool = "word_manage_comments", request.BlockId, comment.CommentId },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (comment, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(WordResolveRevisionsResult Resolved, WordMutationTrackReceipt Track)> ResolveRevisionsAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        IReadOnlyCollection<string>? revisionIds,
        bool accept,
        string author = "human:studio",
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var resolved = _engine.ResolveRevisions(staging, revisionIds, accept);
            var verb = accept ? "接受" : "拒绝";
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"{verb} {resolved.ResolvedIds.Count} 处文档修订"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                author,
                message,
                new { tool = "word_resolve_revisions", accept, resolved.AcceptedCount, resolved.RejectedCount, resolved.ResolvedIds },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (resolved, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(WordSearchReplaceResult Result, WordMutationTrackReceipt? Track)> SearchAndReplaceAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        string query,
        string? replaceWith,
        bool caseSensitive,
        bool dryRun,
        string author,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);

        if (dryRun)
        {
            var found = _engine.SearchAndReplace(path, query, replaceWith, caseSensitive, dryRun: true, author);
            return (found, null);
        }

        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.SearchAndReplace(staging, query, replaceWith ?? string.Empty, caseSensitive, dryRun: false, author);
            if (result.TotalMatches == 0)
            {
                DocumentIdGuard.TryDeleteFile(staging);
                return (result, null);
            }

            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"修订模式批量替换「{query}」为「{replaceWith ?? ""}」（共 {result.TotalMatches} 处）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(author) ? "agent:mcp" : author,
                message,
                new { tool = "word_search_and_replace", query, replaceWith, result.TotalMatches, result.BlocksAffected },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(WordInsertStructureResult Result, WordMutationTrackReceipt Track)> InsertStructureAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordInsertStructureRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.InsertStructure(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"在文档中插入 {result.Kind} 结构（{result.InsertedElements} 项）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author,
                message,
                new { tool = "word_insert_structure", result.Kind, result.AnchorBlockId, result.Position, result.InsertedElements },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<WordProjectionResult> RestoreFromColdCommitAsync(
        string documentId,
        string coldCommitHash,
        ColdWorkbookExporter exporter,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId, createSampleIfMissing: false);
        var bytes = await exporter.ExportOoxmlAsync(documentId, coldCommitHash, ct);
        await DocumentIdGuard.WriteBytesAtomicallyAsync(path, bytes, ct);
        return _engine.BuildProjection(path);
    }

    public async Task<WordMarkdownExportResult> ExportMarkdownAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        return _deepEngine.ExportMarkdown(path, documentId);
    }

    public async Task<(WordFormatBlocksResult Result, WordMutationTrackReceipt Track)> FormatBlocksAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordFormatBlocksRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _deepEngine.FormatBlocks(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"调整 {result.UpdatedCount} 个段落的排版样式"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author,
                message,
                new { tool = "word_format_blocks", result.UpdatedBlockIds },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(WordManageTableResult Result, WordMutationTrackReceipt? Track)> ManageTableAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordManageTableRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);

        if (string.Equals(request.Action, "inspect", StringComparison.OrdinalIgnoreCase))
        {
            return (_deepEngine.ManageTable(path, request), null);
        }

        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _deepEngine.ManageTable(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"表格操作 {result.Action}：{result.TableId}"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author,
                message,
                new { tool = "word_manage_table", result.Action, result.TableId, result.RowCount, result.ColumnCount },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(WordManageSectionsResult Result, WordMutationTrackReceipt? Track)> ManageSectionsAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordManageSectionsRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);

        if (string.Equals(request.Action, "inspect", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(request.Action, "export_markdown", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(request.Action, "inspect_placeholders", StringComparison.OrdinalIgnoreCase))
        {
            return (_deepEngine.ManageSections(path, request), null);
        }

        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _deepEngine.ManageSections(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"文档版面与批注操作：{result.Action}"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author,
                message,
                new { tool = "word_manage_sections", result.Action, result.DeletedCount },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(WordInsertMediaResult Result, WordMutationTrackReceipt Track)> InsertMediaAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordInsertMediaRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _deepEngine.InsertMedia(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"插入文档图片（{result.WidthIn}×{result.HeightIn} in）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author,
                message,
                new { tool = "word_insert_media", result.BlockId, result.ContentType, result.WidthIn, result.HeightIn },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(WordReorderOutlineResult Result, WordMutationTrackReceipt Track)> ReorderOutlineSectionAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordReorderOutlineRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _deepEngine.ReorderOutlineSection(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"调整章节顺序：「{TruncateText(result.SourceHeadingText, 18)}」移至「{TruncateText(result.TargetHeadingText, 18)}」{(result.Position == "after" ? "之后" : "之前")}"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "human:studio" : request.Author,
                message,
                new { tool = "word_reorder_outline", result.SourceHeadingBlockId, result.TargetHeadingBlockId, result.Position, result.MovedElementCount },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(WordApplyCommentResult Result, WordMutationTrackReceipt Track)> ApplyCommentActionAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordApplyCommentRequest request,
        ChatModelConfig? modelConfig = null,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);

            string? llmText = null;
            var source = "deterministic";
            if (string.IsNullOrWhiteSpace(request.ReplacementText) &&
                modelConfig is not null &&
                !string.IsNullOrWhiteSpace(modelConfig.BaseUrl) &&
                !string.IsNullOrWhiteSpace(modelConfig.Model))
            {
                var ctx = _deepEngine.ExtractCommentContext(staging, request.CommentId);
                llmText = await TryGenerateLlmCommentRewriteAsync(ctx, request.Mode, modelConfig, ct);
                source = !string.IsNullOrWhiteSpace(llmText) ? "llm" : "deterministic-fallback";
            }

            var result = _deepEngine.ApplyCommentAction(staging, _engine, request, llmText, source);
            var modeLabel = result.Mode == "rewrite" ? "AI 改写" : "AI 采纳";
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"批注 #{result.CommentId} {modeLabel}（{result.BlockId}）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "agent:word-ai" : request.Author,
                message,
                new { tool = "word_apply_comment", result.CommentId, result.BlockId, result.Mode, result.Source, result.DeletedRevisionId, result.InsertedRevisionId },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<WordTemplatePlaceholdersResult> InspectTemplatePlaceholdersAsync(
        string documentId,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        return _deepEngine.InspectTemplatePlaceholders(path, documentId);
    }

    public async Task<(WordFillTemplateResult Result, WordMutationTrackReceipt Track)> FillTemplateAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        WordFillTemplateRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _deepEngine.FillTemplate(staging, documentId, request.Values);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"填充模板占位符（替换 {result.ReplacedCount} 处）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "human:studio" : request.Author,
                message,
                new { tool = "word_fill_template", result.ReplacedCount, result.ReplacedKeys },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(byte[] Bytes, WordFillTemplateResult Result)> ExportFilledTemplateAsync(
        string documentId,
        IReadOnlyDictionary<string, string> values,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        return _deepEngine.FillTemplateToBytes(path, documentId, values);
    }

    public async Task<WordMailMergeResult> BatchMailMergeAsync(
        string documentId,
        WordMailMergeRequest request,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolveDocxPath(documentId);
        return _deepEngine.BatchMailMergeToBytes(path, documentId, request);
    }

    private static async Task<string?> TryGenerateLlmCommentRewriteAsync(
        WordDeepEngine.CommentAnchorContext ctx,
        string mode,
        ChatModelConfig config,
        CancellationToken ct)
    {
        try
        {
            var baseUrl = config.BaseUrl.Trim().TrimEnd('/');
            var endpoint = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
                ? baseUrl
                : $"{baseUrl}/chat/completions";

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

            var systemPrompt = string.Equals(mode, "rewrite", StringComparison.OrdinalIgnoreCase)
                ? "You are a precise document editor. Rewrite the target text span to fulfill the reviewer's comment concisely and professionally. Return ONLY the replacement text with no quotes or explanations."
                : "You are a precise document editor. Apply the reviewer's comment directly to the target text span. Return ONLY the replacement text with no quotes or explanations.";

            var userPrompt = $"Target text: {ctx.AnchoredText}\nFull paragraph: {ctx.BlockPlainText}\nReview comment: {ctx.OriginalCommentLine}";

            var bodyObj = new JsonObject
            {
                ["model"] = config.Model.Trim(),
                ["temperature"] = 0.2,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
                    new JsonObject { ["role"] = "user", ["content"] = userPrompt }
                }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(bodyObj.ToJsonString(), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(config.ApiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
            }

            using var resp = await http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
            {
                var text = content.GetString()?.Trim();
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<WordMutationTrackReceipt> RecordTracksLockedAsync(
        string workspaceId,
        string branchId,
        string documentId,
        string docxPath,
        string author,
        string message,
        object toolTrace,
        bool forceKeyframe,
        CancellationToken ct)
    {
        var coldCommit = await _coldRepo.CommitDocumentAsync(
            documentId,
            docxPath,
            message,
            authorName: author,
            authorEmail: "studio@local.officegit",
            ct: ct);

        var projection = _engine.BuildProjection(docxPath);
        var projectionJson = JsonSerializer.Serialize(projection, JsonOptions);
        var enrichedTrace = new
        {
            kind = "word",
            coldCommitHash = coldCommit.CommitHash,
            coldCommitted = coldCommit.Committed,
            detail = toolTrace
        };
        var traceJson = JsonSerializer.Serialize(enrichedTrace, JsonOptions);

        var hotCommit = await _hotEngine.CommitAsync(
            workspaceId,
            branchId,
            documentId,
            projectionJson,
            author: author,
            message: message,
            toolTraceJson: traceJson,
            forceKeyframe: forceKeyframe,
            ct: ct);

        return new WordMutationTrackReceipt(
            documentId,
            hotCommit.Commit.CommitId,
            coldCommit.CommitHash,
            coldCommit.Committed,
            projection);
    }

    private static void CreateDefaultSampleDocument(string path)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = doc.AddMainDocumentPart();
        var body = new Body();

        body.AppendChild(new Paragraph(
            new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }),
            new Run(new Text("Q4 Financial Review & Commentary"))));

        body.AppendChild(new Paragraph(
            new Run(new Text("Total revenue grew ") { Space = SpaceProcessingModeValues.Preserve }),
            new Run(
                new RunProperties(new Bold()),
                new Text("15%") { Space = SpaceProcessingModeValues.Preserve }),
            new Run(new Text(" quarter-over-quarter driven by North region expansion.") { Space = SpaceProcessingModeValues.Preserve })));

        body.AppendChild(new Paragraph(
            new Run(new Text("Operating margin remains stable while cloud infrastructure spending is under review."))));

        var table = new Table(
            new TableProperties(),
            new TableGrid(new GridColumn { Width = "2400" }, new GridColumn { Width = "2400" }, new GridColumn { Width = "2400" }),
            new TableRow(
                new TableCell(new Paragraph(new Run(new RunProperties(new Bold()), new Text("Region")))),
                new TableCell(new Paragraph(new Run(new RunProperties(new Bold()), new Text("Q3")))),
                new TableCell(new Paragraph(new Run(new RunProperties(new Bold()), new Text("Q4"))))),
            new TableRow(
                new TableCell(new Paragraph(new Run(new Text("North")))),
                new TableCell(new Paragraph(new Run(new Text("1200")))),
                new TableCell(new Paragraph(new Run(new Text("1560"))))),
            new TableRow(
                new TableCell(new Paragraph(new Run(new Text("South")))),
                new TableCell(new Paragraph(new Run(new Text("980")))),
                new TableCell(new Paragraph(new Run(new Text("1120"))))));
        body.AppendChild(table);

        mainPart.Document = new Document(body);
        mainPart.Document.Save();
    }

    private static string BuildEditSummary(string? findText, string? replaceText)
    {
        if (string.IsNullOrEmpty(findText)) return $"补充段落内容：{TruncateText(replaceText, 20)}";
        if (string.IsNullOrEmpty(replaceText)) return $"删除文本“{TruncateText(findText, 16)}”";
        return $"修订“{TruncateText(findText, 12)}”为“{TruncateText(replaceText, 12)}”";
    }

    private static string TruncateText(string? s, int max)
    {
        var t = (s ?? string.Empty).Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }

    private static void ValidateDocumentId(string documentId) =>
        DocumentIdGuard.Validate(documentId, nameof(documentId));
}
