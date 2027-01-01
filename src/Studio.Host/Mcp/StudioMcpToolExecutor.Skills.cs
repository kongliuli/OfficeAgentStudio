using System.Text.Json;
using ModelContextProtocol.Protocol;
using Studio.Host.Skills;

namespace Studio.Host.Mcp;

public sealed partial class StudioMcpToolExecutor
{
    internal SkillCatalogService? _skillCatalog;

    private Task<CallToolResult> ExecuteSkillToolAsync(string toolName, JsonElement args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (_skillCatalog is null)
        {
            return Task.FromResult(ErrorResult("Skill catalog service is not configured on this host."));
        }

        if (toolName == "skill_list")
        {
            var appKind = _productScope?.Kind ?? GetNullableString(args, "app_kind");
            var includeDisabled = args.TryGetProperty("include_disabled", out var incProp) &&
                                  incProp.ValueKind == JsonValueKind.True;
            var activeKinds = string.IsNullOrWhiteSpace(appKind) ? null : new[] { appKind };
            var entries = _skillCatalog.ListSkills(activeKinds, includeDisabled);

            return Task.FromResult(OkResult(new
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
                    references = e.References,
                    size_bytes = e.SizeBytes
                }).ToList()
            }));
        }

        if (toolName == "skill_load")
        {
            var name = GetRequiredString(args, "name");
            var referencePath = GetNullableString(args, "reference_path");
            var loaded = _skillCatalog.LoadSkill(name, referencePath);

            return Task.FromResult(OkResult(new
            {
                name = loaded.Name,
                source = loaded.Source,
                reference_path = loaded.ReferencePath,
                truncated = loaded.Truncated,
                total_bytes = loaded.TotalBytes,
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

        return Task.FromResult(ErrorResult($"Unknown skill tool '{toolName}'."));
    }
}
