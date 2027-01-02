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
    bool ReadOnly,
    bool Required = false);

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

public sealed record PdfDiffItem(
    string DiffId,
    int PageNumber,
    string ChangeType,
    string? BaselineText,
    string? RevisedText,
    NormalizedBBox? BaselineBBox,
    NormalizedBBox? RevisedBBox,
    double Similarity,
    string Summary);

public sealed record PdfPageDiffSummary(
    int PageNumber,
    bool ExistsInBaseline,
    bool ExistsInRevised,
    int AddedCount,
    int RemovedCount,
    int ModifiedCount,
    IReadOnlyList<PdfDiffItem> Changes);

public sealed record PdfCompareResult(
    string BaselineDocumentId,
    string RevisedDocumentId,
    int BaselinePageCount,
    int RevisedPageCount,
    int StartPage,
    int EndPage,
    int TotalChanges,
    int AddedCount,
    int RemovedCount,
    int ModifiedCount,
    int ChangedPageCount,
    int UnchangedPageCount,
    string SummaryText,
    IReadOnlyList<PdfPageDiffSummary> Pages,
    string UntrustedContentNotice);

public sealed record PdfLayoutRegion(
    string RegionId,
    int PageNumber,
    int ReadingOrder,
    string RegionType,
    NormalizedBBox BBox,
    string TextPreview,
    double Confidence,
    double? AvgFontSizePt = null);

public sealed record PdfPageVisualHints(
    double SuggestedScale,
    double SuggestedContrast,
    bool PreferVisualInspection,
    IReadOnlyList<NormalizedBBox> FocusCropRegions);

public sealed record PdfPageLayoutAnalysis(
    int PageNumber,
    double WidthPt,
    double HeightPt,
    int ExtractableCharCount,
    int WordCount,
    double TextDensity,
    int EmbeddedImageCount,
    double ImageCoverageRatio,
    bool IsScannedOrImageHeavy,
    double ScanConfidence,
    string RecommendedReadingMode,
    bool IsMultiColumn,
    int TableCount,
    IReadOnlyList<PdfLayoutRegion> Regions,
    PdfPageVisualHints VisualHints);

public sealed record PdfLayoutVisionResult(
    string DocumentId,
    int TotalPages,
    int StartPage,
    int EndPage,
    int ScannedPageCount,
    IReadOnlyList<int> ScannedPageNumbers,
    bool VisualReadingRecommended,
    string Summary,
    IReadOnlyList<PdfPageLayoutAnalysis> Pages,
    string UntrustedContentNotice);

public sealed record PdfBatchFillFormsRequest(
    IReadOnlyList<IReadOnlyDictionary<string, string>>? Records = null,
    string? CsvContent = null,
    IReadOnlyDictionary<string, string>? FieldMapping = null,
    string? OutputPrefix = null,
    string? FileNameField = null,
    bool Flatten = false,
    string Author = "agent:mcp");

public sealed record PdfBatchFillRecordResult(
    int RecordIndex,
    string OutputDocumentId,
    string OutputPath,
    string DownloadUrl,
    int AppliedFieldCount,
    string Status,
    IReadOnlyList<string> MissingRequiredFields,
    IReadOnlyList<string> UnmappedColumns,
    IReadOnlyList<string> SkippedReadOnlyFields,
    IReadOnlyList<string> Warnings,
    string? Error = null);

public sealed record PdfBatchFillFormsResult(
    string TemplateDocumentId,
    int TotalRecords,
    int SucceededCount,
    int FailedCount,
    bool Flattened,
    IReadOnlyList<PdfFormFieldInfo> DetectedFields,
    IReadOnlyDictionary<string, string> EffectiveFieldMapping,
    IReadOnlyList<PdfBatchFillRecordResult> Items,
    string? HotCommitId);
