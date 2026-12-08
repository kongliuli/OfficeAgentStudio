using System.Text.Json;
using Studio.Host.GitEngine;
using Studio.Host.Security;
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

    public PdfDocumentStore(
        string docsRoot,
        PdfPigInspector inspector,
        SqliteHotSnapshotEngine hotEngine,
        DocumentLockRegistry? locks = null)
    {
        _docsRoot = Path.GetFullPath(docsRoot);
        Directory.CreateDirectory(_docsRoot);
        _inspector = inspector;
        _hotEngine = hotEngine;
        _locks = locks ?? DocumentLockRegistry.Shared;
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

    private static void ValidateDocumentId(string documentId) =>
        DocumentIdGuard.Validate(documentId, nameof(documentId));
}
