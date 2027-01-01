using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore;

namespace Studio.Core.Mcp;

public static class StudioMcpSkillsExtensions
{
    /// <summary>
    /// Wave 2 integration hook for exposing SkillCatalogService entries as MCP Prompts and Resources.
    /// Kept non-breaking until ModelContextProtocol 2.4.1 prompt/resource handler delegate signatures
    /// are verified directly against the NuGet package XML/metadata during Wave 2 compilation.
    /// </summary>
    public static IMcpServerBuilder WithSkillPromptsAndResources(this IMcpServerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder;
    }
}
