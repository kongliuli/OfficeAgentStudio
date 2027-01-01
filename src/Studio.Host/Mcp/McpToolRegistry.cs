using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.Mcp;
using Studio.Core.Mcp.Modules;
using Studio.Host.Mcp.Modules;

namespace Studio.Host.Mcp;

/// <summary>
/// Static compatibility facade for inspecting the full Studio.Host tool catalog
/// assembled from the registered <see cref="IMcpToolModule"/> schema definitions.
/// Runtime MCP servers and agents resolve <see cref="Studio.Core.Mcp.McpToolRegistry"/> via DI.
/// </summary>
public static class McpToolRegistry
{
    private static readonly Lazy<Studio.Core.Mcp.McpToolRegistry> DefaultRegistry = new(() =>
        new Studio.Core.Mcp.McpToolRegistry(
        [
            new SchemaOnlyModule("workspace-git", ["*"], 0, WorkspaceGitMcpToolModule.ToolDefinitions),
            new SchemaOnlyModule("canvas-viewport", ["*"], 5, CanvasViewportMcpToolModule.ToolDefinitions),
            new SchemaOnlyModule("skills", ["*"], 10, SkillsMcpToolModule.ToolDefinitions),
            new SchemaOnlyModule("excel", ["excel", "xlsx", "sheets"], 100, ExcelMcpToolModule.ToolDefinitions),
            new SchemaOnlyModule("word", ["word", "docx"], 200, WordMcpToolModule.ToolDefinitions),
            new SchemaOnlyModule("pdf", ["pdf"], 300, PdfMcpToolModule.ToolDefinitions),
            new SchemaOnlyModule("ppt", ["ppt", "pptx", "slides"], 400, PptMcpToolModule.ToolDefinitions)
        ]));

    public static JsonArray GetV01Tools(bool includeExcel = true) =>
        GetTools(includeExcel, includeWord: false, includePdf: false, includePpt: false);

    public static JsonArray GetTools(
        bool includeExcel = true,
        bool includeWord = true,
        bool includePdf = false,
        bool includePpt = false)
    {
        var kinds = new List<string>();
        if (includeExcel) kinds.Add("excel");
        if (includeWord) kinds.Add("word");
        if (includePdf) kinds.Add("pdf");
        if (includePpt) kinds.Add("ppt");

        if (kinds.Count == 0)
        {
            return DefaultRegistry.Value.GetToolsForKinds(["__shared_only__"]);
        }

        return DefaultRegistry.Value.GetToolsForKinds(kinds);
    }

    public static JsonArray GetToolsForKinds(IEnumerable<string>? activeDocumentKinds) =>
        DefaultRegistry.Value.GetToolsForKinds(activeDocumentKinds);

    private sealed class SchemaOnlyModule(
        string moduleId,
        IReadOnlyCollection<string> suiteKinds,
        int order,
        IReadOnlyList<JsonObject> definitions) : IMcpToolModule
    {
        public string ModuleId => moduleId;
        public IReadOnlyCollection<string> SuiteKinds => suiteKinds;
        public int Order => order;
        public IReadOnlyList<JsonObject> GetToolDefinitions() => definitions;
        public bool CanHandle(string toolName) => false;
        public Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct) =>
            throw new NotSupportedException("Schema-only module cannot execute tools.");
    }
}
