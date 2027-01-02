namespace Studio.Core.Skills;

public sealed record SkillMetadata(
    string Name,
    string Description,
    IReadOnlyList<string> Apps,
    IReadOnlyList<string> Triggers,
    int MaxRounds,
    IReadOnlyList<string> RecommendedTools);

public sealed record SkillEntry(
    SkillMetadata Metadata,
    string Source,
    string RootDirectory,
    bool Enabled,
    IReadOnlyList<string> References,
    long SizeBytes,
    bool QuickTrigger = false,
    bool McpExposed = true,
    bool Editable = false);

public sealed record SkillLoadResult(
    string Name,
    string Source,
    string? ReferencePath,
    string Content,
    bool Truncated,
    long TotalBytes,
    SkillMetadata Metadata,
    string? Body = null,
    bool Editable = false,
    bool Enabled = true,
    bool QuickTrigger = false,
    bool McpExposed = true);

public sealed record SkillToggleRequest(bool Enabled);

public sealed record SkillImportRequest(string Name, string MarkdownContent);

public sealed record SkillSaveRequest(
    string Name,
    string? Description = null,
    IReadOnlyList<string>? Apps = null,
    IReadOnlyList<string>? Triggers = null,
    int? MaxRounds = null,
    IReadOnlyList<string>? RecommendedTools = null,
    string? Body = null,
    string? MarkdownContent = null,
    bool? Enabled = null,
    bool? QuickTrigger = null,
    bool? McpExposed = null);

public sealed record SkillConfigUpdateRequest(
    bool? Enabled = null,
    bool? QuickTrigger = null,
    bool? McpExposed = null);
