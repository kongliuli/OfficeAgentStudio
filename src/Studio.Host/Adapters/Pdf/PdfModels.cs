namespace Studio.Host.Adapters.Pdf;

/// <summary>
/// 归一化相对坐标（左上角原点，取值 0.0–1.0）：[x0, y0, x1, y1]。
/// </summary>
public sealed record NormalizedBBox(
    double X0,
    double Y0,
    double X1,
    double Y1);

public sealed record PdfBookmarkItem(
    string Title,
    int Level,
    int? PageNumber);

public sealed record PdfAnnotationSummary(
    int PageNumber,
    string Type,
    string Content,
    NormalizedBBox BBox);

public sealed record PdfHiddenTextAlert(
    int PageNumber,
    string Reason,
    string SampleText,
    double? FontSizePt,
    NormalizedBBox? BBox);

public sealed record PdfTextBlock(
    string BlockId,
    int PageNumber,
    string Text,
    NormalizedBBox BBox,
    double AvgFontSizePt);

public sealed record PdfStructureResult(
    int PageCount,
    string? Title,
    string? Author,
    int BookmarkCount,
    int AnnotationCount,
    IReadOnlyList<PdfBookmarkItem> Bookmarks,
    IReadOnlyList<PdfAnnotationSummary> Annotations,
    IReadOnlyList<PdfHiddenTextAlert> SecurityAlerts,
    string UntrustedContentNotice);

public sealed record PdfPageContent(
    int PageNumber,
    double WidthPt,
    double HeightPt,
    IReadOnlyList<PdfTextBlock> Blocks,
    IReadOnlyList<PdfAnnotationSummary> Annotations,
    IReadOnlyList<PdfHiddenTextAlert> SecurityAlerts);

public sealed record PdfReadPagesResult(
    int TotalPages,
    int StartPage,
    int EndPage,
    IReadOnlyList<PdfPageContent> Pages,
    bool HasSecurityAlerts,
    string UntrustedContentNotice,
    bool Truncated);

public sealed record PdfOverlayHighlight(
    string Id,
    int PageNumber,
    string Kind,
    NormalizedBBox BBox,
    string Color,
    string? Note,
    string Author,
    DateTimeOffset CreatedAtUtc);

public sealed record PdfOverlayState(
    string DocumentId,
    int PageCount,
    IReadOnlyList<PdfOverlayHighlight> Highlights,
    IReadOnlyDictionary<string, string> FormFields,
    IReadOnlyList<int> PageOrder);

public sealed record PdfAnnotateRequest(
    int PageNumber,
    string Kind,
    NormalizedBBox BBox,
    string Color = "#FACC15",
    string? Note = null,
    string Author = "agent:mcp");

public sealed record PdfFillOrOrganizeRequest(
    string Action,
    IReadOnlyDictionary<string, string>? FormFields = null,
    IReadOnlyList<int>? PageOrder = null,
    string Author = "agent:mcp");

public sealed record PdfMutationTrackReceipt(
    string DocumentId,
    string HotCommitId,
    PdfOverlayState OverlayState);

public sealed record PdfSearchMatch(
    int PageNumber,
    string BlockId,
    string Snippet,
    NormalizedBBox BBox);

public sealed record PdfSearchResult(
    string Query,
    int TotalPages,
    int TotalMatches,
    IReadOnlyList<PdfSearchMatch> Matches,
    string UntrustedContentNotice);

public sealed record PdfExtractedTable(
    int PageNumber,
    int TableIndex,
    int RowCount,
    int ColumnCount,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    string Markdown);

public sealed record PdfExtractTablesResult(
    int TotalPages,
    int StartPage,
    int EndPage,
    int TableCount,
    IReadOnlyList<PdfExtractedTable> Tables,
    string UntrustedContentNotice);

public sealed record PdfBakedExportResult(
    string DocumentId,
    string OutputPath,
    int PageCount,
    int AppliedHighlights,
    int AppliedFormFields,
    string? ColdCommitHash,
    bool ColdCommitted,
    string DownloadUrl);

public sealed record PdfRedactRegion(
    int PageNumber,
    NormalizedBBox BBox,
    string? Label = null);

public sealed record PdfManagePagesRequest(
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
    string Author = "agent:mcp");

public sealed record PdfManagePagesResult(
    string Action,
    string DocumentId,
    int ResultingPageCount,
    IReadOnlyList<string> OutputFiles,
    string? ColdCommitHash,
    bool ColdCommitted,
    string? HotCommitId);

public sealed record PdfFormFieldInfo(
    string Name,
    string FieldType,
    string? Value,
    IReadOnlyList<string> Options,
    int PageNumber,
    NormalizedBBox? BBox,
    bool ReadOnly);

public sealed record PdfInspectFormsResult(
    string DocumentId,
    int TotalFields,
    IReadOnlyList<PdfFormFieldInfo> Fields,
    string UntrustedContentNotice);

public sealed record PdfPageMarkdown(
    int PageNumber,
    string Markdown,
    bool HasSecurityAlerts);

public sealed record PdfMarkdownResult(
    int TotalPages,
    int StartPage,
    int EndPage,
    IReadOnlyList<PdfPageMarkdown> Pages,
    string UntrustedContentNotice,
    bool Truncated);

public sealed record PdfRenderPageImageResult(
    string Status,
    int PageNumber,
    string? ImageBase64,
    string? MimeType,
    int? WidthPx,
    int? HeightPx,
    string? FallbackHint);
