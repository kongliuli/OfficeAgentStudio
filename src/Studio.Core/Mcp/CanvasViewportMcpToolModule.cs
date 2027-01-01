using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;
using Studio.Core.Bridge;

namespace Studio.Core.Mcp;

/// <summary>
/// Core MCP tool module providing visual viewport focus and multi-cursor presence control (<c>workspace_focus_viewport</c>).
/// </summary>
public sealed class CanvasViewportMcpToolModule : IMcpToolModule
{
    private static readonly Lazy<JsonArray> CachedTools = new(() => McpToolResultHelper.ParseToolArray(ToolsJson, "canvas-viewport"));

    private readonly CanvasRpcBridge _bridge;
    private readonly CanvasCursorRegistry _cursors;

    public CanvasViewportMcpToolModule(
        CanvasRpcBridge bridge,
        CanvasCursorRegistry cursors)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _cursors = cursors ?? throw new ArgumentNullException(nameof(cursors));
    }

    public string ModuleName => "canvas-viewport";
    public int Order => 15;
    public bool IsCore => true;

    public JsonArray GetToolDefinitions() => CachedTools.Value;

    public bool CanHandle(string toolName) =>
        string.Equals(toolName, "workspace_focus_viewport", StringComparison.Ordinal);

    public async Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
    {
        if (!CanHandle(context.ToolName))
        {
            return McpToolResultHelper.ErrorResult($"Unknown canvas viewport tool '{context.ToolName}'.");
        }

        var args = context.Arguments;
        var (cursorId, agentName, cursorColor) = ResolveCursorIdentity(args, context.HttpContext);

        var vpAction = McpToolResultHelper.GetOptionalString(args, "action", "focus").ToLowerInvariant();
        if (vpAction is "clear" or "clear_all")
        {
            var removed = vpAction == "clear_all"
                ? _cursors.ClearWorkspace(context.WorkspaceId)
                : (_cursors.Remove(context.WorkspaceId, cursorId) ? 1 : 0);
            var remaining = _cursors.ListActive(context.WorkspaceId);
            await _bridge.TryPushEventAsync(context.WorkspaceId, "canvas_cursors_sync", new { workspaceId = context.WorkspaceId, cursors = remaining }, ct);
            return McpToolResultHelper.OkResult(new { action = vpAction, cursor_id = vpAction == "clear" ? cursorId : null, removed, active_cursors = remaining.Count });
        }

        var enrichedObj = JsonNode.Parse(args.GetRawText())?.AsObject() ?? new JsonObject();
        enrichedObj["cursor_id"] = cursorId;
        enrichedObj["agent_name"] = agentName;
        enrichedObj["color"] = cursorColor;

        var sheetName = McpToolResultHelper.GetNullableString(args, "sheet_name");
        var anchor = McpToolResultHelper.GetNullableString(args, "anchor") ?? "A1";
        var phase = McpToolResultHelper.GetOptionalString(args, "phase", "reading");
        var statusLabel = McpToolResultHelper.GetOptionalString(args, "status_label", "正在定位到目标区域");
        var ttlMs = args.TryGetProperty("ttl_ms", out var ttlProp) && ttlProp.TryGetInt32(out var ttlVal)
            ? ttlVal
            : CanvasCursorRegistry.DefaultTtlMs;

        _cursors.Upsert(context.WorkspaceId, cursorId, context.DocumentId, agentName, cursorColor, sheetName, anchor, phase, statusLabel, ttlMs);
        await _bridge.TryPushEventAsync(
            context.WorkspaceId,
            "canvas_cursors_sync",
            new { workspaceId = context.WorkspaceId, cursors = _cursors.ListActive(context.WorkspaceId) },
            ct);

        using var enrichedDoc = JsonDocument.Parse(enrichedObj.ToJsonString());
        var rpcResult = await _bridge.InvokeAsync(context.WorkspaceId, context.ToolName, enrichedDoc.RootElement, TimeSpan.FromSeconds(15), ct);
        if (!rpcResult.Ok)
        {
            return McpToolResultHelper.ErrorResult(rpcResult.Error ?? "Canvas execution failed.");
        }

        JsonNode? structuredNode = rpcResult.Result.HasValue
            ? JsonNode.Parse(rpcResult.Result.Value.GetRawText())
            : null;
        var text = structuredNode?.ToJsonString() ?? "{}";
        JsonElement? structuredElement = null;
        if (structuredNode is not null)
        {
            using var parsed = JsonDocument.Parse(text);
            structuredElement = parsed.RootElement.Clone();
        }

        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = text }],
            StructuredContent = structuredElement
        };
    }

    public static (string CursorId, string AgentName, string Color) ResolveCursorIdentity(JsonElement args, HttpContext? httpContext)
    {
        var cursorId = McpToolResultHelper.GetNullableString(args, "cursor_id")
            ?? NullIfBlank(httpContext?.Request.Headers["X-Agent-Id"].ToString())
            ?? NullIfBlank(httpContext?.Request.Headers["Mcp-Session-Id"].ToString())
            ?? "agent:mcp";

        var agentName = McpToolResultHelper.GetNullableString(args, "agent_name")
            ?? NullIfBlank(httpContext?.Request.Headers["X-Agent-Name"].ToString())
            ?? (string.Equals(cursorId, "agent:mcp", StringComparison.OrdinalIgnoreCase)
                ? "MCP Agent"
                : (cursorId.Length <= 24 ? cursorId : cursorId[..24]));

        var preferredColor = McpToolResultHelper.GetNullableString(args, "color")
            ?? NullIfBlank(httpContext?.Request.Headers["X-Agent-Color"].ToString());
        var color = CanvasCursorRegistry.ResolveColor(cursorId, preferredColor);

        return (cursorId.Trim(), agentName.Trim(), color);
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private const string ToolsJson = """
    [
      {
        "name": "workspace_focus_viewport",
        "title": "Focus Visual Viewport",
        "description": "Smoothly scroll the studio canvas to a target anchor and display a color-coded AI cursor with a live status pill without mutating document data. Supports multi-cursor focus, single-cursor clear, and workspace clear_all.",
        "annotations": {
          "readOnlyHint": false,
          "destructiveHint": false,
          "idempotentHint": true,
          "openWorldHint": false
        },
        "inputSchema": {
          "type": "object",
          "properties": {
            "workspace_id": { "type": "string", "minLength": 1 },
            "branch_id": { "type": "string", "minLength": 1 },
            "document_id": { "type": "string", "minLength": 1 },
            "action": { "type": "string", "enum": ["focus", "clear", "clear_all"], "default": "focus" },
            "sheet_name": { "type": "string", "description": "Worksheet name to activate." },
            "anchor": { "type": "string", "minLength": 1, "description": "Target A1 range such as A1:F20." },
            "phase": { "type": "string", "enum": ["reading", "staging", "executing", "error"] },
            "status_label": { "type": "string", "minLength": 1, "maxLength": 80 },
            "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64, "description": "Optional multi-cursor identity for concurrent agents." },
            "agent_name": { "type": "string", "minLength": 1, "maxLength": 48, "description": "Optional display name shown beside the cursor." },
            "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$", "description": "Optional hex color for this cursor." },
            "ttl_ms": { "type": "integer", "minimum": 1000, "maximum": 120000, "default": 25000 }
          },
          "required": ["workspace_id", "branch_id", "document_id"],
          "additionalProperties": false
        }
      }
    ]
    """;
}
