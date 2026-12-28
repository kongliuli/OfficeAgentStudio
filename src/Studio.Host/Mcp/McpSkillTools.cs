using System.Text.Json.Nodes;

namespace Studio.Host.Mcp;

public static partial class McpToolRegistry
{
    static partial void AppendSkillTools(JsonArray target)
    {
        const string json = """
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

        var parsed = JsonNode.Parse(json)?.AsArray();
        if (parsed is null) return;

        foreach (var node in parsed)
        {
            if (node is not null)
            {
                target.Add(node.DeepClone());
            }
        }
    }
}
