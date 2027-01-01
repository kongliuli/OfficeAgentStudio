using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;

namespace Studio.Core.Mcp;

/// <summary>
/// Execution context passed to an <see cref="IMcpToolModule"/> when handling an MCP tool call.
/// </summary>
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
/// Pluggable MCP tool module contract. Core services (skills, canvas viewport) and
/// product-specific hosts (Excel, Word, PDF, PPT) implement this interface and register
/// via DI (<c>AddMcpToolModule&lt;T&gt;()</c>) so <see cref="McpToolRegistry"/> and
/// <see cref="StudioMcpToolExecutor"/> remain decoupled from concrete product adapters.
/// </summary>
public interface IMcpToolModule
{
    /// <summary>
    /// Unique identifier for this module (e.g. "skills", "workspace-git", "excel", "word", "pdf", "ppt").
    /// </summary>
    string ModuleId { get; }

    /// <summary>
    /// Suite/product kind aliases this module belongs to (e.g. ["excel", "xlsx", "sheets"]).
    /// An empty collection or containing "*" marks the module as a shared core module available on every suite.
    /// </summary>
    IReadOnlyCollection<string> SuiteKinds { get; }

    /// <summary>
    /// Deterministic ordering priority when assembling tool lists (lower appears first).
    /// </summary>
    int Order => 100;

    /// <summary>
    /// Returns the MCP tool schema definitions exposed by this module.
    /// </summary>
    IReadOnlyList<JsonObject> GetToolDefinitions();

    /// <summary>
    /// Returns true if this module owns and can execute <paramref name="toolName"/>.
    /// </summary>
    bool CanHandle(string toolName);

    /// <summary>
    /// Executes the MCP tool call described by <paramref name="context"/>.
    /// </summary>
    Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct);
}
