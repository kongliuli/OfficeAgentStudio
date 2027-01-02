namespace Studio.Host.Adapters.Word;

public sealed record WordInlineSegment(
    string Kind,
    string Text,
    string? RevisionId = null,
    string? Author = null,
    bool Bold = false,
    bool Italic = false,
    bool Underline = false,
    bool Strike = false,
    string? ColorHex = null,
    double? FontSizePt = null,
    string? FontName = null,
    string? HighlightColor = null,
    string? LinkUrl = null);

public sealed record WordBlockRecord(
    string BlockId,
    string Kind,
    int? HeadingLevel,
    string? StyleId,
    string PlainText,
    string ContentHash,
    IReadOnlyList<WordInlineSegment> Segments,
    string? Alignment = null,
    string? ListKind = null,
    int? ListLevel = null,
    string? ShadingHex = null,
    bool HasImage = false);

public sealed record WordRevisionSummary(
    string RevisionId,
    string Kind,
    string BlockId,
    string Author,
    DateTime? DateUtc,
    string Text);

public sealed record WordCommentSummary(
    string CommentId,
    string BlockId,
    string Author,
    DateTime? DateUtc,
    string Text);

public sealed record WordOutlineResult(
    int TotalBlocks,
    int TableCount,
    int PendingRevisionCount,
    int CommentCount,
    IReadOnlyList<WordBlockRecord> Headings,
    IReadOnlyList<WordRevisionSummary> PendingRevisions,
    IReadOnlyList<WordCommentSummary> Comments);

public sealed record WordHeaderFooterInfo(
    string? HeaderText,
    string? FooterText,
    bool HasPageNumber);

public sealed record WordPageSetupInfo(
    string PageSize,
    string Orientation,
    double MarginTopIn,
    double MarginBottomIn,
    double MarginLeftIn,
    double MarginRightIn);

public sealed record WordDocumentPropertiesInfo(
    string? Title,
    string? Subject,
    string? Creator,
    string? Keywords,
    int WordCount,
    int ParagraphCount,
    int TableCount,
    int ImageCount);

public sealed record WordProjectionResult(
    IReadOnlyList<WordBlockRecord> Blocks,
    IReadOnlyList<WordRevisionSummary> PendingRevisions,
    IReadOnlyList<WordCommentSummary> Comments,
    WordPageSetupInfo? PageSetup = null,
    WordHeaderFooterInfo? HeaderFooter = null,
    WordDocumentPropertiesInfo? Properties = null);

public sealed record WordProposeEditRequest(
    string BlockId,
    string FindText,
    string ReplaceText,
    string Author = "agent:mcp",
    string? ExpectedContentHash = null);

public sealed record WordProposeEditResult(
    string BlockId,
    string? DeletedRevisionId,
    string? InsertedRevisionId,
    string UpdatedContentHash,
    WordBlockRecord UpdatedBlock);

public sealed record WordAddCommentRequest(
    string BlockId,
    string CommentText,
    string? AnchorText = null,
    string Author = "agent:mcp",
    string? Initials = null);

public sealed record WordAddCommentResult(
    string CommentId,
    string BlockId,
    string Author);

public sealed record WordResolveRevisionsResult(
    int AcceptedCount,
    int RejectedCount,
    IReadOnlyList<string> ResolvedIds);

public sealed record WordSearchMatch(
    string BlockId,
    string Kind,
    string Snippet,
    int MatchCount);

public sealed record WordSearchReplaceResult(
    string Query,
    bool DryRun,
    int TotalMatches,
    int BlocksAffected,
    IReadOnlyList<WordSearchMatch> Matches);

public sealed record WordInsertStructureRequest(
    string Kind,
    string? AnchorBlockId = null,
    string Position = "after",
    string? Text = null,
    IReadOnlyList<string>? Items = null,
    IReadOnlyList<IReadOnlyList<string>>? TableRows = null,
    string Author = "agent:mcp");

public sealed record WordInsertStructureResult(
    string Kind,
    string? AnchorBlockId,
    string Position,
    int InsertedElements);

public sealed record WordFormatBlocksRequest(
    IReadOnlyList<string> BlockIds,
    string? StyleId = null,
    string? Alignment = null,
    string? ListKind = null,
    int? ListLevel = null,
    bool? Bold = null,
    bool? Italic = null,
    bool? Underline = null,
    bool? Strike = null,
    double? FontSizePt = null,
    string? ColorHex = null,
    string? FontName = null,
    string? ShadingHex = null,
    double? SpaceBeforePt = null,
    double? SpaceAfterPt = null,
    double? LineSpacing = null,
    string Author = "agent:mcp");

public sealed record WordFormatBlocksResult(
    int UpdatedCount,
    IReadOnlyList<string> UpdatedBlockIds);

public sealed record WordManageTableRequest(
    string Action,
    string? TableId = null,
    int? RowIndex = null,
    int? ColumnIndex = null,
    int? EndRowIndex = null,
    int? EndColumnIndex = null,
    string? CellText = null,
    IReadOnlyList<string>? RowValues = null,
    IReadOnlyList<string>? ColumnValues = null,
    string? BorderColorHex = null,
    string? HeaderFillHex = null,
    bool? BoldHeader = null,
    IReadOnlyList<double>? ColumnWidthsIn = null,
    string Author = "agent:mcp");

public sealed record WordManageTableResult(
    string Action,
    string TableId,
    int RowCount,
    int ColumnCount,
    string Summary,
    IReadOnlyList<IReadOnlyList<string>>? PreviewRows = null);

public sealed record WordManageSectionsRequest(
    string Action,
    string? HeaderText = null,
    string? FooterText = null,
    bool? IncludePageNumber = null,
    string? PageSize = null,
    string? Orientation = null,
    double? MarginTopIn = null,
    double? MarginBottomIn = null,
    double? MarginLeftIn = null,
    double? MarginRightIn = null,
    string? Title = null,
    string? Subject = null,
    string? Creator = null,
    string? Keywords = null,
    IReadOnlyList<string>? DeleteBlockIds = null,
    string? CommentId = null,
    string? ReplyText = null,
    string Author = "agent:mcp",
    string? SourceHeadingBlockId = null,
    string? TargetHeadingBlockId = null,
    string? Position = null,
    string? CommentActionMode = null,
    string? ReplacementText = null,
    bool? ResolveComment = null,
    IReadOnlyDictionary<string, string>? TemplateValues = null);

public sealed record WordManageSectionsResult(
    string Action,
    string Summary,
    int DeletedCount = 0,
    WordPageSetupInfo? PageSetup = null,
    WordHeaderFooterInfo? HeaderFooter = null,
    WordDocumentPropertiesInfo? Properties = null,
    string? Markdown = null,
    WordReorderOutlineResult? Reorder = null,
    WordApplyCommentResult? CommentApply = null,
    WordTemplatePlaceholdersResult? Placeholders = null,
    WordFillTemplateResult? TemplateFill = null);

public sealed record WordReorderOutlineRequest(
    string SourceHeadingBlockId,
    string TargetHeadingBlockId,
    string Position = "before",
    string Author = "human:studio");

public sealed record WordReorderOutlineResult(
    string SourceHeadingBlockId,
    string TargetHeadingBlockId,
    string Position,
    int MovedElementCount,
    string SourceHeadingText,
    string TargetHeadingText,
    string Summary);

public sealed record WordApplyCommentRequest(
    string CommentId,
    string Mode = "adopt",
    string? ReplacementText = null,
    bool ResolveComment = false,
    string Author = "agent:word-ai");

public sealed record WordApplyCommentResult(
    string CommentId,
    string BlockId,
    string Mode,
    string Source,
    string OriginalText,
    string AppliedText,
    string? DeletedRevisionId,
    string? InsertedRevisionId,
    bool CommentResolved,
    string Summary);

public sealed record WordTemplatePlaceholderInfo(
    string Key,
    int Count,
    IReadOnlyList<string> Locations);

public sealed record WordTemplatePlaceholdersResult(
    string DocumentId,
    int TotalOccurrences,
    IReadOnlyList<WordTemplatePlaceholderInfo> Placeholders);

public sealed record WordFillTemplateRequest(
    IReadOnlyDictionary<string, string> Values,
    bool ApplyToDocument = true,
    string Author = "human:studio");

public sealed record WordFillTemplateResult(
    string DocumentId,
    int ReplacedCount,
    IReadOnlyList<string> ReplacedKeys,
    IReadOnlyList<string> UnmatchedKeys,
    string Summary);

public sealed record WordMailMergeRequest(
    IReadOnlyList<IReadOnlyDictionary<string, string>> Records,
    string OutputFormat = "zip",
    string? FileNamePattern = null);

public sealed record WordMailMergeResult(
    string DocumentId,
    string OutputFormat,
    int RecordCount,
    int TotalReplacements,
    string FileName,
    string ContentType,
    byte[] Bytes);

public sealed record WordInsertMediaRequest(
    string Base64Data,
    string? ContentType = null,
    string? AnchorBlockId = null,
    string Position = "after",
    double? WidthIn = null,
    double? HeightIn = null,
    string? AltText = null,
    string? Caption = null,
    string Author = "agent:mcp");

public sealed record WordInsertMediaResult(
    string BlockId,
    string ContentType,
    double WidthIn,
    double HeightIn,
    int InsertedElements);

public sealed record WordMarkdownExportResult(
    string DocumentId,
    int BlockCount,
    int WordCount,
    string Markdown);
