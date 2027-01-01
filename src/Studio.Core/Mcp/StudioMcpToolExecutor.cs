using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Studio.Core.Observability;
using Studio.Core.Workspace;

namespace Studio.Core.Mcp;

/// <summary>
/// DI-driven MCP tool executor that routes tool discovery and execution to registered <see cref="IMcpToolModule"/> plugins.
/// </summary>
public sealed class StudioMcpToolExecutor
{
    private readonly McpToolRegistry _registry;
    private readonly WorkspaceStateRegistry _state;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public StudioMcpToolExecutor(
        McpToolRegistry registry,
        WorkspaceStateRegistry state,
        IHttpContextAccessor httpContextAccessor)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
    }

    public McpToolRegistry Registry => _registry;

    public ValueTask<ListToolsResult> ListToolsAsync(
        RequestContext<ListToolsRequestParams> context,
        CancellationToken ct)
    {
        var httpContext = _httpContextAccessor.HttpContext;
        var routeSuite = ResolveRouteSuiteKind(httpContext);
        var activeKinds = routeSuite is not null
            ? [routeSuite]
            : _state.ResolveActiveKinds(httpContext);
        var jsonTools = _registry.GetToolsForKinds(activeKinds);

        var tools = new List<Tool>(jsonTools.Count);
        foreach (var node in jsonTools)
        {
            if (node is null) continue;
            var tool = node.Deserialize<Tool>(McpToolResultHelper.JsonOptions);
            if (tool is not null)
            {
                tools.Add(tool);
            }
        }

        return ValueTask.FromResult(new ListToolsResult
        {
            Tools = tools,
            TimeToLive = TimeSpan.FromSeconds(15),
            CacheScope = CacheScope.Private
        });
    }

    public async ValueTask<CallToolResult> CallToolAsync(
        RequestContext<CallToolRequestParams> context,
        CancellationToken ct)
    {
        var toolName = context.Params?.Name;
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return McpToolResultHelper.ErrorResult("Missing required MCP tool name.");
        }

        var argsObj = new JsonObject();
        if (context.Params?.Arguments is not null)
        {
            foreach (var kv in context.Params.Arguments)
            {
                argsObj[kv.Key] = JsonNode.Parse(kv.Value.GetRawText());
            }
        }

        using var argsDoc = JsonDocument.Parse(argsObj.ToJsonString());
        var args = argsDoc.RootElement;

        var httpContext = _httpContextAccessor.HttpContext;
        var routeSuite = ResolveRouteSuiteKind(httpContext);
        if (routeSuite is not null && !_registry.IsToolAllowedForSuite(toolName, routeSuite))
        {
            return McpToolResultHelper.ErrorResult($"Tool '{toolName}' is not enabled on suite endpoint '/mcp/{routeSuite}'.");
        }

        var approvalId = httpContext?.Request.Headers["Mcp-Approval-Id"].ToString();
        if (string.IsNullOrWhiteSpace(approvalId))
        {
            approvalId = McpToolResultHelper.GetNullableString(args, "approval_id") ?? string.Empty;
        }

        var traceParent = context.Params?.Meta?["traceparent"]?.GetValue<string>()
            ?? httpContext?.Request.Headers["traceparent"].ToString();
        var traceState = context.Params?.Meta?["tracestate"]?.GetValue<string>()
            ?? httpContext?.Request.Headers["tracestate"].ToString();

        return await ExecuteParsedToolAsync(toolName, args, approvalId, traceParent, traceState, httpContext, ct);
    }

    public async Task<CallToolResult> ExecuteToolDirectAsync(
        string toolName,
        JsonObject argsObj,
        string? approvalId = null,
        CancellationToken ct = default,
        bool deferCommit = false)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return McpToolResultHelper.ErrorResult("Missing required tool name.");
        }

        using var argsDoc = JsonDocument.Parse(argsObj.ToJsonString());
        var args = argsDoc.RootElement;
        var resolvedApprovalId = !string.IsNullOrWhiteSpace(approvalId)
            ? approvalId.Trim()
            : McpToolResultHelper.GetNullableString(args, "approval_id") ?? string.Empty;

        return await ExecuteParsedToolAsync(
            toolName,
            args,
            resolvedApprovalId,
            traceParent: null,
            traceState: null,
            httpContext: _httpContextAccessor.HttpContext,
            ct: ct,
            deferCommit: deferCommit);
    }

    private async Task<CallToolResult> ExecuteParsedToolAsync(
        string toolName,
        JsonElement args,
        string approvalId,
        string? traceParent,
        string? traceState,
        HttpContext? httpContext,
        CancellationToken ct,
        bool deferCommit = false)
    {
        var workspaceId = McpToolResultHelper.GetOptionalString(args, "workspace_id", _state.DefaultWorkspaceId);
        var branchId = McpToolResultHelper.GetOptionalString(args, "branch_id", "main");
        var documentId = McpToolResultHelper.GetOptionalString(args, "document_id", _state.DefaultDocumentId);

        using var activity = StudioTelemetry.StartMcpToolActivity(
            toolName,
            workspaceId,
            documentId,
            traceParent,
            traceState);

        var module = _registry.FindModule(toolName);
        if (module is null)
        {
            activity?.SetStatus(ActivityStatusCode.Error, $"Unknown MCP tool '{toolName}'.");
            return McpToolResultHelper.ErrorResult($"Unknown or disallowed MCP tool '{toolName}'.");
        }

        try
        {
            var execContext = new McpToolExecutionContext(
                toolName,
                workspaceId,
                branchId,
                documentId,
                args,
                approvalId,
                httpContext,
                deferCommit);

            var result = await module.ExecuteAsync(execContext, ct);
            if (result.IsError == true)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
            }
            return result;
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            return McpToolResultHelper.ErrorResult(ex.Message);
        }
    }

    public static string? ResolveRouteSuiteKind(HttpContext? httpContext)
    {
        var path = httpContext?.Request.Path.Value;
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!path.StartsWith("/mcp/", StringComparison.OrdinalIgnoreCase)) return null;

        var remainder = path["/mcp/".Length..];
        var slashIdx = remainder.IndexOf('/');
        var segment = (slashIdx >= 0 ? remainder[..slashIdx] : remainder).Trim();
        return string.IsNullOrWhiteSpace(segment) ? null : segment.ToLowerInvariant();
    }

    public static bool IsToolAllowedForSuite(string toolName, string suiteKind)
    {
        if (toolName.StartsWith("workspace_", StringComparison.Ordinal) ||
            toolName.StartsWith("git_", StringComparison.Ordinal) ||
            toolName.StartsWith("skill_", StringComparison.Ordinal))
        {
            return true;
        }
        return toolName.StartsWith($"{suiteKind}_", StringComparison.Ordinal);
    }
}
