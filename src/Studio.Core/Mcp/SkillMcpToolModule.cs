using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.Skills;

namespace Studio.Core.Mcp;

/// <summary>
/// Core MCP tool module exposing progressive-disclosure Agent Skills (<c>skill_list</c> and <c>skill_load</c>).
/// </summary>
public sealed class SkillMcpToolModule : IMcpToolModule
{
    private static readonly Lazy<JsonArray> CachedTools = new(() => McpToolResultHelper.ParseToolArray(ToolsJson, "skills"));

    private readonly SkillCatalogService? _skillCatalog;

    public SkillMcpToolModule(SkillCatalogService? skillCatalog = null)
    {
        _skillCatalog = skillCatalog;
    }

    public string ModuleName => "skills";
    public int Order => 20;
    public bool IsCore => true;

    public JsonArray GetToolDefinitions() => CachedTools.Value;

    public bool CanHandle(string toolName) =>
        toolName is "skill_list" or "skill_load";

    public Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (_skillCatalog is null)
        {
            return Task.FromResult(McpToolResultHelper.ErrorResult("Skill catalog service is not configured on this host."));
        }

        var args = context.Arguments;

        if (context.ToolName == "skill_list")
        {
            var appKind = McpToolResultHelper.GetNullableString(args, "app_kind");
            var includeDisabled = args.TryGetProperty("include_disabled", out var incProp) &&
                                  incProp.ValueKind == JsonValueKind.True;
            var activeKinds = string.IsNullOrWhiteSpace(appKind) ? null : new[] { appKind };
            var entries = _skillCatalog.ListSkills(activeKinds, includeDisabled, mcpOnly: true);

            return Task.FromResult(McpToolResultHelper.OkResult(new
            {
                count = entries.Count,
                skills = entries.Select(e => new
                {
                    name = e.Metadata.Name,
                    description = e.Metadata.Description,
                    apps = e.Metadata.Apps,
                    triggers = e.Metadata.Triggers,
                    max_rounds = e.Metadata.MaxRounds,
                    recommended_tools = e.Metadata.RecommendedTools,
                    source = e.Source,
                    enabled = e.Enabled,
                    quick_trigger = e.QuickTrigger,
                    mcp_exposed = e.McpExposed,
                    editable = e.Editable,
                    references = e.References,
                    size_bytes = e.SizeBytes
                }).ToList()
            }));
        }

        if (context.ToolName == "skill_load")
        {
            var name = McpToolResultHelper.GetRequiredString(args, "name");
            var referencePath = McpToolResultHelper.GetNullableString(args, "reference_path");
            var loaded = _skillCatalog.LoadSkill(name, referencePath);
            if (!loaded.McpExposed)
            {
                return Task.FromResult(McpToolResultHelper.ErrorResult($"Skill '{loaded.Name}' is not exposed to MCP."));
            }

            return Task.FromResult(McpToolResultHelper.OkResult(new
            {
                name = loaded.Name,
                source = loaded.Source,
                reference_path = loaded.ReferencePath,
                truncated = loaded.Truncated,
                total_bytes = loaded.TotalBytes,
                quick_trigger = loaded.QuickTrigger,
                mcp_exposed = loaded.McpExposed,
                editable = loaded.Editable,
                metadata = new
                {
                    name = loaded.Metadata.Name,
                    description = loaded.Metadata.Description,
                    apps = loaded.Metadata.Apps,
                    triggers = loaded.Metadata.Triggers,
                    max_rounds = loaded.Metadata.MaxRounds,
                    recommended_tools = loaded.Metadata.RecommendedTools
                },
                content = loaded.Content
            }));
        }

        return Task.FromResult(McpToolResultHelper.ErrorResult($"Unknown skill tool '{context.ToolName}'."));
    }

    private const string ToolsJson = """
    [
      {
        "name": "skill_list",
        "title": "List Agent Skills",
        "description": "List available SKILL.md agent workflows and their reference files for the active Office document suite.",
        "annotations": {
          "readOnlyHint": true,
          "destructiveHint": false,
          "idempotentHint": true,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "app_kind": { "type": "string", "description": "Optional app kind filter: excel, word, pdf, ppt, or all." },
            "include_disabled": { "type": "boolean", "description": "Include disabled skills in the returned list. Defaults to false." }
          },
          "additionalProperties": false
        }
      },
      {
        "name": "skill_load",
        "title": "Load Agent Skill",
        "description": "Load the full SKILL.md instructions or a relative reference file under references/ for progressive disclosure.",
        "annotations": {
          "readOnlyHint": true,
          "destructiveHint": false,
          "idempotentHint": true,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "name": { "type": "string", "minLength": 1, "description": "Skill name identifier (e.g. pdf-deep-analysis, ppt-deck-builder)." },
            "reference_path": { "type": "string", "description": "Optional relative path inside the skill directory (e.g. references/citation-and-table-guide.md)." }
          },
          "required": ["name"],
          "additionalProperties": false
        }
      }
    ]
    """;
}
