using Studio.Host.Adapters.Pdf;

namespace Studio.Host.Adapters.Ppt;

public sealed record PptShapeRecord(
    string ShapeId,
    string Name,
    string Kind,
    NormalizedBBox BBox,
    string Text,
    double FontSizePt,
    bool Bold,
    string? FillHex,
    string ContentHash,
    IReadOnlyList<IReadOnlyList<string>>? TableRows = null,
    string? ImagePath = null,
    string? TextColorHex = null,
    string? TextAlign = null);

public sealed record PptLayoutWarning(
    string SlideId,
    int SlideNumber,
    string? ShapeId,
    string Code,
    string Severity,
    string Message);

public sealed record PptSlideSummary(
    string SlideId,
    int SlideNumber,
    string Title,
    int ShapeCount,
    int TableCount,
    bool HasNotes,
    int WarningCount);

public sealed record PptDeckOutlineResult(
    int SlideCount,
    double SlideWidthPt,
    double SlideHeightPt,
    string AspectRatio,
    IReadOnlyList<string> LayoutNames,
    IReadOnlyList<PptSlideSummary> Slides,
    IReadOnlyList<PptLayoutWarning> LayoutWarnings);

public sealed record PptSlideDetail(
    string SlideId,
    int SlideNumber,
    double SlideWidthPt,
    double SlideHeightPt,
    string Title,
    string Notes,
    IReadOnlyList<PptShapeRecord> Shapes,
    IReadOnlyList<PptLayoutWarning> LayoutWarnings,
    string? BackgroundColorHex = null,
    string? BackgroundImagePath = null);

public sealed record PptDeckProjection(
    string DocumentId,
    int SlideCount,
    double SlideWidthPt,
    double SlideHeightPt,
    string AspectRatio,
    IReadOnlyList<PptSlideDetail> Slides,
    IReadOnlyList<PptLayoutWarning> LayoutWarnings);

public sealed record PptEditSlideRequest(
    int SlideNumber,
    string? ShapeId = null,
    string? NewText = null,
    string? NotesText = null,
    double? FontSizePt = null,
    bool? Bold = null,
    string? ExpectedContentHash = null,
    NormalizedBBox? InsertBox = null,
    string? InsertName = null,
    string Author = "agent:mcp");

public sealed record PptEditSlideResult(
    string SlideId,
    int SlideNumber,
    string TargetId,
    string Action,
    PptSlideDetail UpdatedSlide,
    IReadOnlyList<PptLayoutWarning> LayoutWarnings);

public sealed record PptManageSlidesRequest(
    string Action,
    int? SourceSlideNumber = null,
    int? InsertAtSlideNumber = null,
    int? DeleteSlideNumber = null,
    IReadOnlyList<int>? SlideOrder = null,
    string? NewTitle = null,
    string Author = "agent:mcp");

public sealed record PptManageSlidesResult(
    string Action,
    int SlideCount,
    IReadOnlyList<PptSlideSummary> Slides);

public sealed record PptAuditLayoutResult(
    int SlideCount,
    int TotalWarnings,
    IReadOnlyList<PptLayoutWarning> Warnings);

public sealed record PptMutationTrackReceipt(
    string DocumentId,
    string HotCommitId,
    string ColdCommitHash,
    bool ColdCommitted,
    PptDeckProjection Projection);

public sealed record PptCompactSlideItem(
    string SlideId,
    int SlideNumber,
    string Title,
    IReadOnlyList<string> TextLines,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<string>>> Tables,
    string? Notes,
    int WarningCount);

public sealed record PptReadSlidesBatchResult(
    int TotalSlides,
    int ReturnedSlides,
    IReadOnlyList<PptCompactSlideItem> Slides);

public sealed record PptSearchMatch(
    int SlideNumber,
    string SlideId,
    string TargetName,
    string BeforeSnippet,
    string? AfterSnippet,
    int ReplacementCount);

public sealed record PptSearchReplaceResult(
    string Query,
    bool DryRun,
    int TotalMatches,
    int SlidesAffected,
    IReadOnlyList<PptSearchMatch> Matches);
