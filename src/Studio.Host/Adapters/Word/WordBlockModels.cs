namespace Studio.Host.Adapters.Word;

public sealed record WordInlineSegment(
    string Kind,
    string Text,
    string? RevisionId = null,
    string? Author = null,
    bool Bold = false,
    bool Italic = false);

public sealed record WordBlockRecord(
    string BlockId,
    string Kind,
    int? HeadingLevel,
    string? StyleId,
    string PlainText,
    string ContentHash,
    IReadOnlyList<WordInlineSegment> Segments);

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

public sealed record WordProjectionResult(
    IReadOnlyList<WordBlockRecord> Blocks,
    IReadOnlyList<WordRevisionSummary> PendingRevisions,
    IReadOnlyList<WordCommentSummary> Comments);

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
