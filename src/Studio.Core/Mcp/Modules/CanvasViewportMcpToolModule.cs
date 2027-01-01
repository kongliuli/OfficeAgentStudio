using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.Bridge;

namespace Studio.Core.Mcp.Modules;

/// <summary>
/// Core shared MCP tool module exposing <c>workspace_focus_viewport</c> for multi-cursor visual presence.
/// </summary>
public sealed class CanvasViewportMcpToolModule : IMcpToolModule
{
    private static readonly Lazy<IReadOnlyList<JsonObject>> CachedTools = new(() => McpToolHelpers.ParseToolDefinitions(ToolSchemasJson));

    private readonly CanvasRpcBridge _bridge;
    private readonly CanvasCursorRegistry _cursors;

    public CanvasViewportMcpToolModule(CanvasRpcBridge bridge, CanvasCursorRegistry cursors)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _cursors = cursors ?? throw new ArgumentNullException(nameof(cursors));
    }

    public string ModuleId => "canvas-viewport";

    public IReadOnlyCollection<string> SuiteKinds => ["*"];

    public int Order => 5;

    public static IReadOnlyList<JsonObject> ToolDefinitions => CachedTools.Value;

    public IReadOnlyList<JsonObject> GetToolDefinitions() => CachedTools.Value;

    public bool CanHandle(string toolName) => toolName == "workspace_focus_viewport";

    public async Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
    {
        var args = context.Arguments;
        var (cursorId, agentName, cursorColor) = McpToolHelpers.ResolveCursorIdentity(args, context.HttpContext);

        var vpAction = McpToolHelpers.GetOptionalString(args, "action", "focus").ToLowerInvariant();
        if (vpAction is "clear" or "clear_all")
        {
            var removed = vpAction == "clear_all"
                ? _cursors.ClearWorkspace(context.WorkspaceId)
                : (_cursors.Remove(context.WorkspaceId, cursorId) ? 1 : 0);
            var remaining = _cursors.ListActive(context.WorkspaceId);
            await _bridge.TryPushEventAsync(context.WorkspaceId, "canvas_cursors_sync", new { workspaceId = context.WorkspaceId, cursors = remaining }, ct);
            return McpToolHelpers.OkResult(new { action = vpAction, cursor_id = vpAction == "clear" ? cursorId : null, removed, active_cursors = remaining.Count });
        }

        var enrichedObj = JsonNode.Parse(args.GetRawText())?.AsObject() ?? new JsonObject();
        enrichedObj["cursor_id"] = cursorId;
        enrichedObj["agent_name"] = agentName;
        enrichedObj["color"] = cursorColor;

        var sheetName = McpToolHelpers.GetNullableString(args, "sheet_name");
        var anchor = McpToolHelpers.GetNullableString(args, "anchor") ?? "A1";
        var phase = McpToolHelpers.GetOptionalString(args, "phase", "reading");
        var statusLabel = McpToolHelpers.GetOptionalString(args, "status_label", "正在定位目标区域");
        var ttlMs = McpToolHelpers.GetOptionalInt(args, "ttl_ms") ?? CanvasCursorRegistry.DefaultTtlMs;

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
            return McpToolHelpers.ErrorResult(rpcResult.Error ?? "Canvas execution failed.");
        }

        var structuredNode = rpcResult.Result.HasValue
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

    private const string ToolSchemasJson = """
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
