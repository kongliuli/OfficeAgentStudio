using Studio.Host.Adapters.Pdf;

namespace Studio.Host.Adapters.Ppt;

public sealed record PptTextRun(
    string Text,
    bool Bold = false,
    bool Italic = false,
    double? FontSizePt = null,
    string? ColorHex = null);

public sealed record PptRichParagraph(
    IReadOnlyList<PptTextRun> Runs,
    int Level = 0,
    bool IsBullet = false,
    string? BulletChar = null,
    string Align = "left");

public sealed record PptThemeInfo(
    IReadOnlyDictionary<string, string> ColorScheme,
    string? MajorFont,
    string? MinorFont,
    string? ThemeName = null);

public sealed record PptChartSeriesData(
    string Name,
    IReadOnlyList<double> Values,
    string? ColorHex = null);

public sealed record PptChartData(
    string ChartType,
    string? Title,
    IReadOnlyList<string> Categories,
    IReadOnlyList<PptChartSeriesData> Series);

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
    string? TextAlign = null,
    IReadOnlyList<PptRichParagraph>? Paragraphs = null,
    string? FillColorHex = null,
    string? BorderColorHex = null,
    double? BorderWidthPt = null,
    bool IsRoundedRect = false,
    PptChartData? Chart = null);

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
    string? BackgroundImagePath = null,
    string? LayoutName = null);

public sealed record PptDeckProjection(
    string DocumentId,
    int SlideCount,
    double SlideWidthPt,
    double SlideHeightPt,
    string AspectRatio,
    IReadOnlyList<PptSlideDetail> Slides,
    IReadOnlyList<PptLayoutWarning> LayoutWarnings,
    PptThemeInfo? Theme = null,
    IReadOnlyList<string>? LayoutNames = null);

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

public sealed record PptCreateSlideRequest(
    string? LayoutName = null,
    int? InsertAtSlideNumber = null,
    string? Title = null,
    string? Body = null,
    string? Subtitle = null,
    string? NotesText = null,
    string Author = "agent:mcp");

public sealed record PptCreateSlideResult(
    string SlideId,
    int SlideNumber,
    string LayoutName,
    int SlideCount,
    PptSlideDetail Slide);

public sealed record PptManageShapesRequest(
    int SlideNumber,
    string Action,
    string? ShapeId = null,
    string? ShapeKind = null,
    string? Name = null,
    NormalizedBBox? BBox = null,
    string? Text = null,
    string? FillColorHex = null,
    string? BorderColorHex = null,
    double? BorderWidthPt = null,
    string? TextColorHex = null,
    double? FontSizePt = null,
    bool? Bold = null,
    string? Align = null,
    string Author = "agent:mcp");

public sealed record PptManageShapesResult(
    string Action,
    string SlideId,
    int SlideNumber,
    string? TargetShapeId,
    PptSlideDetail UpdatedSlide);

public sealed record PptManageMediaRequest(
    int SlideNumber,
    string Action,
    string Base64Data,
    string? ContentType = null,
    string? TargetShapeId = null,
    NormalizedBBox? BBox = null,
    string? Name = null,
    bool PreserveAspectRatio = true,
    string Author = "agent:mcp");

public sealed record PptManageMediaResult(
    string Action,
    string SlideId,
    int SlideNumber,
    string ShapeId,
    string MediaPartPath,
    string ContentType,
    int ByteLength,
    int? WidthPx,
    int? HeightPx,
    PptSlideDetail UpdatedSlide);

public sealed record PptManageTableOrChartRequest(
    int SlideNumber,
    string Action,
    string? TargetId = null,
    string? Name = null,
    NormalizedBBox? BBox = null,
    IReadOnlyList<string>? Headers = null,
    IReadOnlyList<IReadOnlyList<string>>? Rows = null,
    string? HeaderFillHex = null,
    int? RowIndex = null,
    int? ColumnIndex = null,
    string? CellText = null,
    IReadOnlyList<string>? RowValues = null,
    IReadOnlyList<string>? ColumnValues = null,
    string? ChartType = null,
    string? ChartTitle = null,
    IReadOnlyList<string>? Categories = null,
    IReadOnlyList<PptChartSeriesData>? Series = null,
    string Author = "agent:mcp");

public sealed record PptManageTableOrChartResult(
    string Action,
    string SlideId,
    int SlideNumber,
    string TargetId,
    IReadOnlyList<IReadOnlyList<string>>? TableRows = null,
    PptChartData? Chart = null,
    PptSlideDetail? UpdatedSlide = null);

public sealed record PptThemePresetInfo(
    string PresetId,
    string Name,
    string Category,
    bool IsDark,
    string MajorFont,
    string MinorFont,
    IReadOnlyDictionary<string, string> ColorScheme);

public sealed record PptManageThemeRequest(
    string Action,
    string? PresetId = null,
    string? ThemeName = null,
    IReadOnlyDictionary<string, string>? CustomColorScheme = null,
    string? MajorFont = null,
    string? MinorFont = null,
    bool ApplyToSlides = true,
    string Author = "agent:mcp");

public sealed record PptManageThemeResult(
    string Action,
    string? AppliedPresetId,
    PptThemeInfo Theme,
    int SlidesUpdated,
    IReadOnlyList<PptThemePresetInfo> AvailablePresets);

public sealed record PptGenerateDeckFromOutlineRequest(
    string SourceText,
    string? DeckTitle = null,
    string? Subtitle = null,
    string? ThemePresetId = null,
    bool IncludeAgenda = true,
    bool IncludeSummary = true,
    bool GenerateNotes = true,
    bool ReplaceExisting = true,
    int MaxSlides = 12,
    string Author = "agent:mcp");

public sealed record PptGeneratedSlideSummary(
    int SlideNumber,
    string Title,
    string LayoutKind,
    bool HasNotes);

public sealed record PptGenerateDeckFromOutlineResult(
    string DeckTitle,
    string AppliedThemeId,
    int SlideCount,
    int GeneratedSlideCount,
    IReadOnlyList<PptGeneratedSlideSummary> Slides,
    int LayoutWarningCount);
