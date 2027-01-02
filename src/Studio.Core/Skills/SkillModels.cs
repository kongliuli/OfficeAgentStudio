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
    long SizeBytes);

public sealed record SkillLoadResult(
    string Name,
    string Source,
    string? ReferencePath,
    string Content,
    bool Truncated,
    long TotalBytes,
    SkillMetadata Metadata);

public sealed record SkillToggleRequest(bool Enabled);

public sealed record SkillImportRequest(string Name, string MarkdownContent);
