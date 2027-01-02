using System.Text.Json;
using Studio.Core.GitEngine;
using Studio.Core.Security;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Studio.Host.Adapters.Pdf;

public sealed class PdfDocumentStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _docsRoot;
    private readonly PdfPigInspector _inspector;
    private readonly SqliteHotSnapshotEngine _hotEngine;
    private readonly DocumentLockRegistry _locks;
    private readonly NativeGitColdRepository? _coldRepo;
    private readonly PdfPhysicalWriter _physicalWriter;
    private readonly PdfDiffEngine _diffEngine;
    private readonly PdfLayoutVisionEngine _layoutVisionEngine;
    private readonly PdfBatchFormEngine _batchFormEngine;

    public PdfDocumentStore(
        string docsRoot,
        PdfPigInspector inspector,
        SqliteHotSnapshotEngine hotEngine,
        DocumentLockRegistry? locks = null,
        NativeGitColdRepository? coldRepo = null,
        PdfPhysicalWriter? physicalWriter = null)
    {
        _docsRoot = Path.GetFullPath(docsRoot);
        Directory.CreateDirectory(_docsRoot);
        _inspector = inspector;
        _hotEngine = hotEngine;
        _locks = locks ?? DocumentLockRegistry.Shared;
        _coldRepo = coldRepo;
        _physicalWriter = physicalWriter ?? new PdfPhysicalWriter();
        _diffEngine = new PdfDiffEngine(_inspector);
        _layoutVisionEngine = new PdfLayoutVisionEngine();
        _batchFormEngine = new PdfBatchFormEngine(_physicalWriter);
    }

    private Task<IDisposable> AcquireDocLockAsync(string documentId, CancellationToken ct) =>
        _locks.AcquireAsync($"pdf:{documentId}", ct);

    public string ResolvePdfPath(string documentId, bool createSampleIfMissing = true)
    {
        ValidateDocumentId(documentId);
        var path = DocumentIdGuard.ResolveSafePath(_docsRoot, $"{documentId}.pdf");
        if (createSampleIfMissing && !File.Exists(path))
        {
            CreateDefaultSamplePdf(path);
        }
        return path;
    }

    public async Task<byte[]> ReadBytesAsync(string documentId, bool createSampleIfMissing = true, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId, createSampleIfMissing);
        return await File.ReadAllBytesAsync(path, ct);
    }

    public async Task<PdfStructureResult> InspectStructureAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        return _inspector.InspectStructure(path);
    }

    public async Task<PdfReadPagesResult> ReadPagesAsync(
        string documentId,
        int startPage = 1,
        int? endPage = null,
        bool stripHiddenText = true,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        return _inspector.ReadPages(path, startPage, endPage, stripHiddenText);
    }

    public async Task<PdfSearchResult> SearchTextAsync(
        string documentId,
        string query,
        bool useRegex = false,
        bool caseSensitive = false,
        int maxResults = 30,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        return _inspector.SearchText(path, query, useRegex, caseSensitive, maxResults);
    }

    public async Task<PdfExtractTablesResult> ExtractTablesAsync(
        string documentId,
        int startPage = 1,
        int? endPage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        return _inspector.ExtractTables(path, startPage, endPage);
    }

    public async Task<PdfMarkdownResult> ExtractMarkdownAsync(
        string documentId,
        int startPage = 1,
        int? endPage = null,
        bool stripHiddenText = true,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        return _inspector.ExtractPagesMarkdown(path, startPage, endPage, stripHiddenText);
    }

    public async Task<PdfInspectFormsResult> InspectFormsAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        var fields = _physicalWriter.InspectAcroForms(path);
        return new PdfInspectFormsResult(documentId, fields.Count, fields, PdfPigInspector.DefaultUntrustedNotice);
    }

    public async Task<PdfCompareResult> CompareDocumentsAsync(
        string baselineDocumentId,
        string revisedDocumentId,
        int startPage = 1,
        int? endPage = null,
        bool ignoreWhitespace = true,
        bool ignoreCase = false,
        CancellationToken ct = default)
    {
        ValidateDocumentId(baselineDocumentId);
        ValidateDocumentId(revisedDocumentId);

        var lockIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            baselineDocumentId,
            revisedDocumentId
        };
        var heldLocks = new List<IDisposable>(lockIds.Count);
        try
        {
            foreach (var id in lockIds)
            {
                heldLocks.Add(await AcquireDocLockAsync(id, ct));
            }

            var baselinePath = ResolvePdfPath(baselineDocumentId, createSampleIfMissing: true);
            var revisedPath = ResolvePdfPath(revisedDocumentId, createSampleIfMissing: false);
            return _diffEngine.Compare(
                baselineDocumentId,
                baselinePath,
                revisedDocumentId,
                revisedPath,
                startPage,
                endPage,
                ignoreWhitespace,
                ignoreCase);
        }
        finally
        {
            for (var i = heldLocks.Count - 1; i >= 0; i--)
            {
                heldLocks[i].Dispose();
            }
        }
    }

    public async Task<PdfLayoutVisionResult> AnalyzeLayoutAndVisionAsync(
        string documentId,
        int startPage = 1,
        int? endPage = null,
        bool stripHiddenText = true,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        return _layoutVisionEngine.Analyze(documentId, path, startPage, endPage, stripHiddenText);
    }

    public async Task<PdfBatchFillFormsResult> BatchFillFormsAsync(
        string workspaceId,
        string branchId,
        string templateDocumentId,
        PdfBatchFillFormsRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(templateDocumentId);
        using var _ = await AcquireDocLockAsync(templateDocumentId, ct);
        var templatePath = ResolvePdfPath(templateDocumentId);

        var result = _batchFormEngine.ExecuteBatchFill(templateDocumentId, templatePath, _docsRoot, request);

        var pageCount = GetPageCountFast(templatePath);
        var overlayState = await LoadOverlayLockedAsync(templateDocumentId, pageCount, ct);
        var author = string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author.Trim();
        var message = string.IsNullOrWhiteSpace(commitMessage)
            ? $"批量填报 AcroForm 表单：成功 {result.SucceededCount}/{result.TotalRecords} 份{(result.Flattened ? "（已扁平化）" : string.Empty)}"
            : commitMessage;

        var track = await CommitHotSnapshotLockedAsync(
            workspaceId,
            branchId,
            templateDocumentId,
            overlayState,
            author,
            message,
            new
            {
                tool = "pdf_batch_fill_forms",
                templateDocumentId,
                result.TotalRecords,
                result.SucceededCount,
                result.FailedCount,
                result.Flattened
            },
            ct);

        return result with { HotCommitId = track.HotCommitId };
    }

    public string ResolveBakedPdfPath(string documentId)
    {
        ValidateDocumentId(documentId);
        return DocumentIdGuard.ResolveSafePath(_docsRoot, $"{documentId}.baked.pdf");
    }

    public async Task<PdfBakedExportResult> ExportBakedAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var sourcePath = ResolvePdfPath(documentId);
        var pageCount = GetPageCountFast(sourcePath);
        var overlay = await LoadOverlayLockedAsync(documentId, pageCount, ct);
        var bakedPath = ResolveBakedPdfPath(documentId);

        var summary = _physicalWriter.ExportBakedPdf(sourcePath, bakedPath, overlay);
        var (coldHash, coldCommitted) = TrySkipColdCommitForBinaryPdf();

        return new PdfBakedExportResult(
            DocumentId: documentId,
            OutputPath: bakedPath,
            PageCount: summary.PageCount,
            AppliedHighlights: summary.AppliedHighlights,
            AppliedFormFields: summary.AppliedFormFields,
            ColdCommitHash: coldHash,
            ColdCommitted: coldCommitted,
            DownloadUrl: $"/api/pdf/download-baked?documentId={Uri.EscapeDataString(documentId)}");
    }

    public async Task<byte[]?> ReadBakedBytesAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var bakedPath = ResolveBakedPdfPath(documentId);
        if (!File.Exists(bakedPath)) return null;
        return await File.ReadAllBytesAsync(bakedPath, ct);
    }

    public async Task<PdfManagePagesResult> ManagePagesAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PdfManagePagesRequest req,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        var action = req.Action?.Trim().ToLowerInvariant()
            ?? throw new ArgumentException("Action is required.", nameof(req));

        if (!string.IsNullOrWhiteSpace(req.OutputDocumentId))
        {
            ValidateDocumentId(req.OutputDocumentId);
        }

        var sourceDocIds = req.SourceDocumentIds?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList() ?? [];
        foreach (var srcId in sourceDocIds)
        {
            ValidateDocumentId(srcId);
        }

        var targetDocId = req.Overwrite
            ? documentId
            : (!string.IsNullOrWhiteSpace(req.OutputDocumentId)
                ? req.OutputDocumentId.Trim()
                : DocumentIdGuard.Sanitize($"{documentId}-{action}"));
        ValidateDocumentId(targetDocId);

        // 按字典序获取去重文档锁，避免多文档 merge 死锁
        var lockIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { documentId, targetDocId };
        if (action == "merge")
        {
            foreach (var srcId in sourceDocIds) lockIds.Add(srcId);
        }

        var heldLocks = new List<IDisposable>(lockIds.Count);
        try
        {
            foreach (var id in lockIds)
            {
                heldLocks.Add(await AcquireDocLockAsync(id, ct));
            }

            var sourcePath = ResolvePdfPath(documentId);
            var targetPath = DocumentIdGuard.ResolveSafePath(_docsRoot, $"{targetDocId}.pdf");
            var outputFiles = new List<string>();
            int resultingPages;
            var snapshotDocId = targetDocId;

            switch (action)
            {
                case "merge":
                {
                    var mergeIds = sourceDocIds.Count > 0 ? sourceDocIds : [documentId];
                    var mergePaths = mergeIds.Select(id => ResolvePdfPath(id, createSampleIfMissing: false)).ToList();
                    resultingPages = _physicalWriter.MergePdfs(mergePaths, targetPath);
                    outputFiles.Add(targetPath);
                    break;
                }
                case "split":
                {
                    var splitOutDir = Path.Combine(_docsRoot, "splits");
                    var splitBase = DocumentIdGuard.Sanitize($"{targetDocId}");
                    var parts = _physicalWriter.SplitPdf(sourcePath, splitOutDir, splitBase, req.SplitRanges);
                    outputFiles.AddRange(parts);
                    resultingPages = parts.Sum(GetPageCountFast);
                    snapshotDocId = documentId;
                    break;
                }
                case "rotate":
                {
                    resultingPages = _physicalWriter.RotatePages(sourcePath, targetPath, req.Pages, req.RotateDegrees);
                    outputFiles.Add(targetPath);
                    break;
                }
                case "watermark":
                {
                    var watermarkText = req.WatermarkText?.Trim();
                    if (string.IsNullOrWhiteSpace(watermarkText))
                    {
                        throw new ArgumentException("WatermarkText is required when action is 'watermark'.");
                    }
                    resultingPages = _physicalWriter.AddWatermark(sourcePath, targetPath, watermarkText, req.WatermarkOpacity);
                    outputFiles.Add(targetPath);
                    break;
                }
                case "redact":
                {
                    if (req.RedactRegions is null || req.RedactRegions.Count == 0)
                    {
                        throw new ArgumentException("RedactRegions must be non-empty when action is 'redact'.");
                    }
                    resultingPages = _physicalWriter.RedactRegions(sourcePath, targetPath, req.RedactRegions);
                    outputFiles.Add(targetPath);
                    break;
                }
                default:
                    throw new ArgumentException($"Unsupported PDF manage action '{req.Action}'.");
            }

            var author = string.IsNullOrWhiteSpace(req.Author) ? "agent:mcp" : req.Author.Trim();
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? action switch
                {
                    "merge" => $"合并 PDF 生成 {targetDocId}.pdf（{resultingPages} 页）",
                    "split" => $"拆分 PDF 为 {outputFiles.Count} 个文件",
                    "rotate" => $"旋转 PDF 页面 {req.RotateDegrees}°",
                    "watermark" => $"添加水印「{req.WatermarkText}」",
                    "redact" => $"对 {req.RedactRegions?.Count ?? 0} 处区域执行物理遮盖脱敏",
                    _ => $"执行 PDF 页面操作 {action}"
                }
                : commitMessage;

            var overlayState = await LoadOverlayLockedAsync(snapshotDocId, GetPageCountFast(action == "split" ? sourcePath : targetPath), ct);
            var track = await CommitHotSnapshotLockedAsync(
                workspaceId,
                branchId,
                snapshotDocId,
                overlayState,
                author,
                message,
                new { tool = "pdf_manage_pages", action, targetDocId, resultingPages, outputCount = outputFiles.Count },
                ct);

            if (action != "split")
            {
                await SaveOverlayLockedAsync(snapshotDocId, overlayState, ct);
            }

            var (coldHash, coldCommitted) = TrySkipColdCommitForBinaryPdf();

            return new PdfManagePagesResult(
                Action: action,
                DocumentId: snapshotDocId,
                ResultingPageCount: resultingPages,
                OutputFiles: outputFiles,
                ColdCommitHash: coldHash,
                ColdCommitted: coldCommitted,
                HotCommitId: track.HotCommitId);
        }
        finally
        {
            for (var i = heldLocks.Count - 1; i >= 0; i--)
            {
                heldLocks[i].Dispose();
            }
        }
    }

    public async Task<PdfMutationTrackReceipt> DeleteHighlightAsync(
        string workspaceId,
        string branchId,
        string documentId,
        string highlightId,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        if (string.IsNullOrWhiteSpace(highlightId))
        {
            throw new ArgumentException("highlightId cannot be empty.", nameof(highlightId));
        }

        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        var pageCount = GetPageCountFast(path);
        var current = await LoadOverlayLockedAsync(documentId, pageCount, ct);

        var remaining = current.Highlights
            .Where(h => !string.Equals(h.Id, highlightId, StringComparison.Ordinal))
            .ToList();
        if (remaining.Count == current.Highlights.Count)
        {
            throw new KeyNotFoundException($"Highlight '{highlightId}' not found in document '{documentId}'.");
        }

        var nextState = current with { Highlights = remaining };
        var track = await CommitHotSnapshotLockedAsync(
            workspaceId,
            branchId,
            documentId,
            nextState,
            author: "human:studio",
            message: $"移除 PDF 高亮/批注 {highlightId}",
            toolTrace: new { tool = "pdf_delete_highlight", highlightId },
            ct: ct);

        await SaveOverlayLockedAsync(documentId, nextState, ct);
        return track;
    }

    public async Task<PdfOverlayState> GetOverlayStateAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        var pageCount = GetPageCountFast(path);
        return await LoadOverlayLockedAsync(documentId, pageCount, ct);
    }

    public async Task<PdfOverlayState> RestoreOverlayFromJsonAsync(
        string documentId,
        string overlayJson,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        var pageCount = GetPageCountFast(path);
        var parsed = JsonSerializer.Deserialize<PdfOverlayState>(overlayJson, JsonOptions)
            ?? throw new InvalidDataException("Invalid PDF overlay snapshot JSON.");
        var restored = parsed with { DocumentId = documentId, PageCount = pageCount };
        await SaveOverlayLockedAsync(documentId, restored, ct);
        return restored;
    }

    public async Task<(PdfOverlayHighlight Highlight, PdfMutationTrackReceipt Track)> AddHighlightOrAnnotationAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PdfAnnotateRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        var pageCount = GetPageCountFast(path);
        if (request.PageNumber < 1 || request.PageNumber > pageCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.PageNumber),
                $"PageNumber {request.PageNumber} is out of range (1..{pageCount}).");
        }

        var current = await LoadOverlayLockedAsync(documentId, pageCount, ct);
        var highlight = new PdfOverlayHighlight(
            Id: $"hl_{Guid.NewGuid():N}"[..11],
            PageNumber: request.PageNumber,
            Kind: string.IsNullOrWhiteSpace(request.Kind) ? "highlight" : request.Kind.Trim(),
            BBox: ClampBBox(request.BBox),
            Color: string.IsNullOrWhiteSpace(request.Color) ? "#FACC15" : request.Color.Trim(),
            Note: request.Note,
            Author: string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author.Trim(),
            CreatedAtUtc: DateTimeOffset.UtcNow);

        var nextHighlights = current.Highlights.Append(highlight).ToList();
        var nextState = current with { Highlights = nextHighlights };

        var noteHint = string.IsNullOrWhiteSpace(highlight.Note)
            ? string.Empty
            : $"：{highlight.Note.Trim()[..Math.Min(18, highlight.Note.Trim().Length)]}{(highlight.Note.Trim().Length > 18 ? "…" : "")}";
        var kindLabel = highlight.Kind == "underline" ? "下划线" : highlight.Kind == "note" ? "批注" : "高亮";
        var message = string.IsNullOrWhiteSpace(commitMessage)
            ? $"在第 {highlight.PageNumber} 页添加{kindLabel}{noteHint}"
            : commitMessage;

        var track = await CommitHotSnapshotLockedAsync(
            workspaceId,
            branchId,
            documentId,
            nextState,
            highlight.Author,
            message,
            new { tool = "pdf_annotate_and_highlight", highlight.Id, highlight.PageNumber, highlight.Kind },
            ct);

        await SaveOverlayLockedAsync(documentId, nextState, ct);
        return (highlight, track);
    }

    public async Task<PdfMutationTrackReceipt> FillFormOrOrganizeAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PdfFillOrOrganizeRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePdfPath(documentId);
        var pageCount = GetPageCountFast(path);
        var current = await LoadOverlayLockedAsync(documentId, pageCount, ct);

        var action = request.Action?.Trim().ToLowerInvariant()
            ?? throw new ArgumentException("Action is required.", nameof(request));

        PdfOverlayState nextState;
        switch (action)
        {
            case "fill_form":
            {
                if (request.FormFields is null || request.FormFields.Count == 0)
                {
                    throw new ArgumentException("FormFields must be non-empty when action is 'fill_form'.");
                }

                var merged = new Dictionary<string, string>(current.FormFields, StringComparer.Ordinal);
                foreach (var kv in request.FormFields)
                {
                    merged[kv.Key] = kv.Value;
                }

                // 若源 PDF 包含匹配的真实 AcroForm 字段，同步执行物理写回（保留 overlay 同步以兼容既有逻辑与无表单 PDF）
                var existingForms = _physicalWriter.InspectAcroForms(path);
                if (existingForms.Count > 0 &&
                    existingForms.Any(f => !f.ReadOnly && request.FormFields.ContainsKey(f.Name)))
                {
                    _physicalWriter.FillAcroForms(path, path, request.FormFields);
                }

                nextState = current with { FormFields = merged };
                break;
            }
            case "reorder_pages":
            case "extract_pages":
            {
                if (request.PageOrder is null || request.PageOrder.Count == 0)
                {
                    throw new ArgumentException($"PageOrder must be non-empty when action is '{action}'.");
                }

                foreach (var p in request.PageOrder)
                {
                    if (p < 1 || p > pageCount)
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(request.PageOrder),
                            $"Page index {p} is out of range (1..{pageCount}).");
                    }
                }

                nextState = current with { PageOrder = request.PageOrder.ToList() };
                break;
            }
            default:
                throw new ArgumentException($"Unsupported PDF organize action '{request.Action}'.");
        }

        var author = string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author.Trim();
        var message = string.IsNullOrWhiteSpace(commitMessage)
            ? action switch
            {
                "fill_form" => $"填写 {request.FormFields?.Count ?? 0} 项 PDF 表单字段",
                "reorder_pages" => "调整 PDF 页面顺序",
                "extract_pages" => $"提取 {request.PageOrder?.Count ?? 0} 页 PDF 内容",
                _ => "整理 PDF 页面与表单"
            }
            : commitMessage;

        var track = await CommitHotSnapshotLockedAsync(
            workspaceId,
            branchId,
            documentId,
            nextState,
            author,
            message,
            new { tool = "pdf_fill_form_or_organize", action },
            ct);

        await SaveOverlayLockedAsync(documentId, nextState, ct);
        return track;
    }

    private static int GetPageCountFast(string pdfPath)
    {
        using var doc = PdfDocument.Open(pdfPath);
        return doc.NumberOfPages;
    }

    private async Task<PdfMutationTrackReceipt> CommitHotSnapshotLockedAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PdfOverlayState overlayState,
        string author,
        string message,
        object toolTrace,
        CancellationToken ct)
    {
        var stateJson = JsonSerializer.Serialize(overlayState, JsonOptions);
        var traceJson = JsonSerializer.Serialize(toolTrace, JsonOptions);

        var hotCommit = await _hotEngine.CommitAsync(
            workspaceId,
            branchId,
            documentId,
            stateJson,
            author: author,
            message: message,
            toolTraceJson: traceJson,
            ct: ct);

        return new PdfMutationTrackReceipt(documentId, hotCommit.Commit.CommitId, overlayState);
    }

    private async Task<PdfOverlayState> LoadOverlayLockedAsync(string documentId, int pageCount, CancellationToken ct)
    {
        var overlayPath = ResolveOverlayPath(documentId);
        if (File.Exists(overlayPath))
        {
            var raw = await File.ReadAllTextAsync(overlayPath, ct);
            var parsed = JsonSerializer.Deserialize<PdfOverlayState>(raw, JsonOptions);
            if (parsed is not null)
            {
                return parsed with { PageCount = pageCount };
            }
        }

        var defaultOrder = Enumerable.Range(1, Math.Max(1, pageCount)).ToList();
        return new PdfOverlayState(
            documentId,
            pageCount,
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            defaultOrder);
    }

    private async Task SaveOverlayLockedAsync(string documentId, PdfOverlayState state, CancellationToken ct)
    {
        var overlayPath = ResolveOverlayPath(documentId);
        var json = JsonSerializer.Serialize(state, JsonOptions);
        await DocumentIdGuard.WriteTextAtomicallyAsync(overlayPath, json, ct);
    }

    private string ResolveOverlayPath(string documentId) =>
        DocumentIdGuard.ResolveSafePath(_docsRoot, $"{documentId}.overlay.json");

    private static NormalizedBBox ClampBBox(NormalizedBBox b)
    {
        var x0 = Math.Round(Math.Clamp(Math.Min(b.X0, b.X1), 0.0, 1.0), 4);
        var x1 = Math.Round(Math.Clamp(Math.Max(b.X0, b.X1), 0.0, 1.0), 4);
        var y0 = Math.Round(Math.Clamp(Math.Min(b.Y0, b.Y1), 0.0, 1.0), 4);
        var y1 = Math.Round(Math.Clamp(Math.Max(b.Y0, b.Y1), 0.0, 1.0), 4);
        return new NormalizedBBox(x0, y0, x1, y1);
    }

    private static void CreateDefaultSamplePdf(string path)
    {
        var builder = new PdfDocumentBuilder();
        var fontRegular = builder.AddStandard14Font(Standard14Font.Helvetica);
        var fontBold = builder.AddStandard14Font(Standard14Font.HelveticaBold);

        var p1 = builder.AddPage(PageSize.A4);
        p1.AddText("Q4 Financial Filing Summary", 16, new PdfPoint(56, 770), fontBold);
        p1.AddText("North Region Revenue: Q3 = 1200, Q4 = 1560 (+30.0%)", 11, new PdfPoint(56, 730), fontRegular);
        p1.AddText("South Region Revenue: Q3 = 980, Q4 = 1120 (+14.3%)", 11, new PdfPoint(56, 708), fontRegular);
        p1.AddText("Consolidated Operating Margin: 24.8%", 11, new PdfPoint(56, 686), fontRegular);

        var p2 = builder.AddPage(PageSize.A4);
        p2.AddText("Risk Factors & Notes", 16, new PdfPoint(56, 770), fontBold);
        p2.AddText("1. Cloud compute expenditure increased 12% due to AI inference expansion.", 11, new PdfPoint(56, 730), fontRegular);
        p2.AddText("2. FX exposure remains hedged across USD and EUR receivables.", 11, new PdfPoint(56, 708), fontRegular);

        DocumentIdGuard.WriteBytesAtomically(path, builder.Build());
    }

    private (string? CommitHash, bool Committed) TrySkipColdCommitForBinaryPdf()
    {
        // NativeGitColdRepository.CommitDocumentAsync 仅接受 OOXML zip 归档（经 OoxmlCanonicalizer 解包）。
        // 在 Wave 2 为 NativeGitColdRepository 增加 CommitBinaryAsync 前，此处安全跳过冷仓提交以免误抛 Zip 异常。
        _ = _coldRepo;
        return (null, false);
    }

    private static void ValidateDocumentId(string documentId) =>
        DocumentIdGuard.Validate(documentId, nameof(documentId));
}
