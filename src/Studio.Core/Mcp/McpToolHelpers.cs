using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;
using Studio.Core.Bridge;
using Studio.Core.Security;

namespace Studio.Core.Mcp;

/// <summary>
/// Shared helper utilities for <see cref="IMcpToolModule"/> implementations:
/// JSON schema loading, argument parsing, multi-cursor identity resolution, and standard MCP results.
/// </summary>
public static class McpToolHelpers
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<JsonObject> ParseToolDefinitions(string json)
    {
        var arr = JsonNode.Parse(json)?.AsArray()
            ?? throw new InvalidOperationException("Failed to parse MCP tool definitions JSON array.");

        var list = new List<JsonObject>(arr.Count);
        foreach (var node in arr)
        {
            if (node is JsonObject obj)
            {
                list.Add(obj);
            }
        }
        return list;
    }

    public static CallToolResult OkResult(object structured)
    {
        var element = JsonSerializer.SerializeToElement(structured, JsonOptions);
        var text = element.GetRawText();
        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = text }],
            StructuredContent = element
        };
    }

    public static CallToolResult ErrorResult(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }]
    };

    public static CallToolResult ApprovalRequiredResult(ApprovalTicket ticket)
    {
        var payload = new
        {
            status = "input_required",
            approval_id = ticket.ApprovalId,
            tool_name = ticket.ToolName,
            reason = ticket.Reason,
            summary = ticket.Summary,
            instruction = $"Approve ticket '{ticket.ApprovalId}' in Office Agent Studio UI, then retry with Mcp-Approval-Id header or arguments.approval_id."
        };

        var element = JsonSerializer.SerializeToElement(payload, JsonOptions);
        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = element.GetRawText() }],
            StructuredContent = element
        };
    }

    public static string GetRequiredString(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(prop.GetString()))
        {
            return prop.GetString()!;
        }
        throw new ArgumentException($"Missing required string argument '{propertyName}'.");
    }

    public static string GetOptionalString(JsonElement element, string propertyName, string fallback) =>
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(prop.GetString())
            ? prop.GetString()!
            : fallback;

    public static string? GetNullableString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(prop.GetString())
            ? prop.GetString()
            : null;

    public static int? GetOptionalInt(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.TryGetInt32(out var val) ? val : null;

    public static double? GetOptionalDouble(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.TryGetDouble(out var val) ? val : null;

    public static bool? GetOptionalBool(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : null;

    public static (string CursorId, string AgentName, string Color) ResolveCursorIdentity(
        JsonElement args,
        HttpContext? httpContext)
    {
        var cursorId = GetNullableString(args, "cursor_id")
            ?? NullIfBlank(httpContext?.Request.Headers["X-Agent-Id"].ToString())
            ?? NullIfBlank(httpContext?.Request.Headers["Mcp-Session-Id"].ToString())
            ?? "agent:mcp";

        var agentName = GetNullableString(args, "agent_name")
            ?? NullIfBlank(httpContext?.Request.Headers["X-Agent-Name"].ToString())
            ?? (string.Equals(cursorId, "agent:mcp", StringComparison.OrdinalIgnoreCase)
                ? "MCP Agent"
                : (cursorId.Length <= 24 ? cursorId : cursorId[..24]));

        var preferredColor = GetNullableString(args, "color")
            ?? NullIfBlank(httpContext?.Request.Headers["X-Agent-Color"].ToString());
        var color = CanvasCursorRegistry.ResolveColor(cursorId, preferredColor);

        return (cursorId.Trim(), agentName.Trim(), color);
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
