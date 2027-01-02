namespace Studio.Core.Agent;

public sealed record AgentPromptContext(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    IReadOnlyList<string> ActiveKinds,
    bool IsEnglish);

/// <summary>
/// Allows product/format modules to contribute system prompt fragments via DI
/// without hardcoding format-specific prompts inside Studio.Core.
/// </summary>
public interface IAgentPromptContributor
{
    int Order => 0;

    string? GetPromptFragment(AgentPromptContext context);
}
