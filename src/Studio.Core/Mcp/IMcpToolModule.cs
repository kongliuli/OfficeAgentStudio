using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;
using Studio.Core.Security;

namespace Studio.Core.Mcp;

public sealed record McpToolExecutionContext(
    string ToolName,
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    JsonElement Arguments,
    string ApprovalId,
    HttpContext? HttpContext,
    bool DeferCommit = false);

/// <summary>
/// Plugin contract for modular MCP tool groups (e.g., CanvasViewport, Skills, WorkspaceGit, Excel, Word, PDF, PPT).
/// </summary>
public interface IMcpToolModule
{
    /// <summary>
    /// Unique module identifier (e.g. "skills", "canvas-viewport", "workspace-git", "excel", "word", "pdf", "ppt").
    /// </summary>
    string ModuleName { get; }

    /// <summary>
    /// Deterministic ordering when aggregating tool lists across modules.
    /// </summary>
    int Order => 100;

    /// <summary>
    /// When true, this module's tools are exposed on every suite endpoint (e.g. /mcp/excel, /mcp/word, /mcp/pdf, /mcp/ppt).
    /// </summary>
    bool IsCore => false;

    /// <summary>
    /// Primary product suite kinds exposed as dedicated endpoints (/mcp/{suite}), e.g. ["excel"], ["word"], ["pdf"], ["ppt"].
    /// Empty for core modules.
    /// </summary>
    IReadOnlyCollection<string> SuiteKinds => [];

    /// <summary>
    /// Normalized aliases accepted when filtering by active document kinds (e.g. ["excel", "xlsx", "sheets"]).
    /// Defaults to SuiteKinds when empty.
    /// </summary>
    IReadOnlyCollection<string> KindAliases => SuiteKinds;

    /// <summary>
    /// Returns the JSON schema definitions for all MCP tools provided by this module.
    /// </summary>
    JsonArray GetToolDefinitions();

    /// <summary>
    /// Returns true if this module handles the given tool name.
    /// </summary>
    bool CanHandle(string toolName);

    /// <summary>
    /// Executes the specified MCP tool.
    /// </summary>
    Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct);
}

public static class McpToolResultHelper
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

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

    public static int? GetOptionalInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.TryGetInt32(out var val) ? val : null;

    public static double? GetOptionalDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.TryGetDouble(out var val) ? val : null;

    public static bool? GetOptionalBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : null;

    public static List<string>? ParseStringArray(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array) return null;
        return prop.EnumerateArray().Select(e => e.ToString()).ToList();
    }

    public static List<double>? ParseDoubleArray(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array) return null;
        return prop.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetDouble()).ToList();
    }

    public static List<IReadOnlyList<string>>? ParseStringMatrix(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array) return null;
        var rows = new List<IReadOnlyList<string>>();
        foreach (var row in prop.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array) continue;
            rows.Add(row.EnumerateArray().Select(e => e.ToString()).ToList());
        }
        return rows;
    }

    public static JsonArray ParseToolArray(string json, string moduleName) =>
        JsonNode.Parse(json)?.AsArray()
            ?? throw new InvalidOperationException($"Failed to parse MCP tool definitions for module '{moduleName}'.");
}
