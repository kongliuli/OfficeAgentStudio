namespace Studio.Core.Agent;

public sealed record ChatStreamEvent(
    string Type,
    int? Round = null,
    string? Message = null,
    string? Delta = null,
    string? CallId = null,
    string? ToolName = null,
    string? FriendlyLabel = null,
    string? ArgsSummary = null,
    string? Status = null,
    string? Summary = null,
    string? TargetAnchor = null,
    string? Phase = null,
    string? CommitId = null,
    string? SheetName = null,
    string? SnapshotJson = null,
    string? CursorId = null,
    string? AgentName = null,
    string? Reply = null,
    List<ChatStepDto>? Steps = null,
    PendingApprovalPromptDto? PendingApproval = null,
    string? BeforeCommitId = null,
    string? FinalCommitId = null,
    string? ErrorCode = null,
    bool? Retryable = null,
    bool? Degraded = null)
{
    public static ChatStreamEvent Thinking(int round, string message) =>
        new(Type: "thinking", Round: round, Message: message);

    public static ChatStreamEvent TextDelta(string delta) =>
        new(Type: "text_delta", Delta: delta);

    public static ChatStreamEvent ToolStart(
        string callId,
        string toolName,
        string friendlyLabel,
        string? argsSummary,
        string? targetAnchor,
        string? phase,
        string? sheetName) =>
        new(
            Type: "tool_start",
            CallId: callId,
            ToolName: toolName,
            FriendlyLabel: friendlyLabel,
            ArgsSummary: argsSummary,
            Status: "running",
            TargetAnchor: targetAnchor,
            Phase: phase,
            SheetName: sheetName);

    public static ChatStreamEvent ToolComplete(
        string callId,
        ChatStepDto step) =>
        new(
            Type: "tool_complete",
            CallId: callId,
            ToolName: step.ToolName,
            FriendlyLabel: step.FriendlyLabel,
            Status: step.Status,
            Summary: step.Summary,
            TargetAnchor: step.TargetAnchor,
            Phase: step.Phase,
            CommitId: step.CommitId,
            SheetName: step.SheetName,
            SnapshotJson: step.SnapshotJson);

    public static ChatStreamEvent CanvasMotion(
        string toolName,
        string friendlyLabel,
        string phase,
        string status,
        string? targetAnchor,
        string? sheetName,
        string? snapshotJson = null,
        string? commitId = null,
        string cursorId = "agent:chat",
        string agentName = "AI Assistant") =>
        new(
            Type: "canvas_motion",
            ToolName: toolName,
            FriendlyLabel: friendlyLabel,
            Phase: phase,
            Status: status,
            TargetAnchor: targetAnchor,
            SheetName: sheetName,
            SnapshotJson: snapshotJson,
            CommitId: commitId,
            CursorId: cursorId,
            AgentName: agentName);

    public static ChatStreamEvent ApprovalRequired(ChatResponse response) =>
        new(
            Type: "approval_required",
            Reply: response.Reply,
            Steps: response.Steps,
            PendingApproval: response.PendingApproval,
            BeforeCommitId: response.BeforeCommitId,
            FinalCommitId: response.FinalCommitId);

    public static ChatStreamEvent Done(ChatResponse response) =>
        new(
            Type: "done",
            Reply: response.Reply,
            Steps: response.Steps,
            PendingApproval: response.PendingApproval,
            BeforeCommitId: response.BeforeCommitId,
            FinalCommitId: response.FinalCommitId);

    public static ChatStreamEvent Error(
        string message,
        string? errorCode = null,
        bool? retryable = null,
        bool? degraded = null) =>
        new(Type: "error", Message: message, ErrorCode: errorCode, Retryable: retryable, Degraded: degraded);
}
