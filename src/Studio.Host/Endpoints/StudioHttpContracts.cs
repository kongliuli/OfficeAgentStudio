using Studio.Host.Adapters.Pdf;

namespace Studio.Host.Endpoints;

public sealed record ManualCheckpointRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string SnapshotJson,
    string Message,
    string? Author = null,
    bool ForceKeyframe = false);

public sealed record RollbackRequest(
    string WorkspaceId,
    string BranchId,
    string TargetCommitId);

public sealed record ColdCommitRequest(
    string DocumentId,
    string SourceOoxmlPath,
    string Message,
    string? AuthorName = null,
    string? AuthorEmail = null);

public sealed record WordProposeEditHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string BlockId,
    string FindText,
    string ReplaceText,
    string? Author = null,
    string? ExpectedContentHash = null,
    string? CommitMessage = null);

public sealed record WordAddCommentHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string BlockId,
    string CommentText,
    string? AnchorText = null,
    string? Author = null,
    string? Initials = null,
    string? CommitMessage = null);

public sealed record WordResolveRevisionsHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    IReadOnlyCollection<string>? RevisionIds,
    bool Accept,
    string? Author = null,
    string? CommitMessage = null);

public sealed record WorkspaceActiveKindsRequest(
    string? WorkspaceId,
    IReadOnlyCollection<string>? DocumentKinds);

public sealed record PdfAnnotateHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    int PageNumber,
    NormalizedBBox BBox,
    string? Kind = "highlight",
    string? Color = "#FACC15",
    string? Note = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record PdfOrganizeHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string Action,
    IReadOnlyDictionary<string, string>? FormFields = null,
    IReadOnlyList<int>? PageOrder = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record ExcelExportHttpRequest(
    string DocumentId,
    string SnapshotJson,
    string? Message = null);

public sealed record ApprovalDecisionRequest(
    bool Approve,
    string? Note = null);

public sealed record CreateBranchHttpRequest(
    string? WorkspaceId,
    string NewBranchId,
    string? SourceBranchId = "main",
    string? FromCommitId = null,
    string? DocumentId = null);

public sealed record PptEditHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    int SlideNumber,
    string? ShapeId = null,
    string? NewText = null,
    string? NotesText = null,
    double? FontSizePt = null,
    bool? Bold = null,
    string? ExpectedContentHash = null,
    NormalizedBBox? InsertBox = null,
    string? InsertName = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record PptManageSlidesHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string Action,
    int? SourceSlideNumber = null,
    int? InsertAtSlideNumber = null,
    int? DeleteSlideNumber = null,
    IReadOnlyList<int>? SlideOrder = null,
    string? NewTitle = null,
    string? Author = null,
    string? CommitMessage = null);

public sealed record CanvasCursorUpsertItem(
    string CursorId,
    string? DocumentId = null,
    string? AgentName = null,
    string? Color = null,
    string? SheetName = null,
    string? Anchor = null,
    string? Phase = null,
    string? StatusLabel = null,
    int? TtlMs = null);

public sealed record CanvasCursorsUpsertRequest(
    string? WorkspaceId = null,
    string? CursorId = null,
    string? DocumentId = null,
    string? AgentName = null,
    string? Color = null,
    string? SheetName = null,
    string? Anchor = null,
    string? Phase = null,
    string? StatusLabel = null,
    int? TtlMs = null,
    IReadOnlyList<CanvasCursorUpsertItem>? Cursors = null);
