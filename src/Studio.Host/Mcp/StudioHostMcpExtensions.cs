using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;
using Studio.Core.Agent;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Core.Skills;
using Studio.Core.Workspace;
using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Security;
using Studio.Host.Workspace;

namespace Studio.Host.Mcp;

/// <summary>
/// Format-specific prompt contributor for the full OfficeAgentStudio host.
/// </summary>
public sealed class OfficeSuitePromptContributor : IAgentPromptContributor
{
    public int Order => 10;

    public string? GetPromptFragment(AgentPromptContext context)
    {
        if (context.ActiveKinds.Count == 0) return null;

        var kinds = new HashSet<string>(context.ActiveKinds, StringComparer.OrdinalIgnoreCase);
        var tips = new List<string>();

        if (kinds.Contains("word") || kinds.Contains("docx"))
        {
            tips.Add(context.IsEnglish
                ? "- Word: prefer tracked changes (word_propose_edit) for prose revisions, and use word_format_blocks / word_manage_table / word_manage_sections / word_insert_media for deep formatting and layout."
                : "- Word 文档：优先使用修订模式修改正文，复杂排版、表格合并、页眉页脚与图片插入请使用对应的深度文档工具。");
        }

        if (kinds.Contains("excel") || kinds.Contains("xlsx"))
        {
            tips.Add(context.IsEnglish
                ? "- Excel: prefer structured batch writes (excel_write_table / excel_apply_edits), use excel_analyze_cross_sheet_refs & excel_debug_formula for multi-sheet lineage and root-cause error tracing, and use excel_create_pivot_summary for dynamic formula-backed pivot tables."
                : "- Excel 表格：优先批量写入表格与公式，使用 excel_analyze_cross_sheet_refs / excel_debug_formula 做跨表引用分析与公式根因溯源，使用 excel_create_pivot_summary 生成动态透视汇总表。");
        }

        return tips.Count == 0 ? null : string.Join("\n", tips);
    }
}

/// <summary>
/// DI composition extensions and schema-inspection helpers for the full Studio.Host suite.
/// </summary>
public static class StudioHostMcpExtensions
{
    public static IServiceCollection AddStudioHostOfficeAdapters(
        this IServiceCollection services,
        string dataDir)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<OpenXmlWordEngine>();
        services.AddSingleton<WordDeepEngine>();
        services.AddSingleton(sp => new WordDocumentStore(
            Path.Combine(dataDir, "word-docs"),
            sp.GetRequiredService<OpenXmlWordEngine>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            sp.GetRequiredService<NativeGitColdRepository>(),
            deepEngine: sp.GetRequiredService<WordDeepEngine>()));

        services.AddSingleton<PdfPigInspector>();
        services.AddSingleton<PdfPhysicalWriter>();
        services.AddSingleton(sp => new PdfDocumentStore(
            Path.Combine(dataDir, "pdf-docs"),
            sp.GetRequiredService<PdfPigInspector>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            coldRepo: sp.GetRequiredService<NativeGitColdRepository>(),
            physicalWriter: sp.GetRequiredService<PdfPhysicalWriter>()));

        services.AddSingleton<OpenXmlPptEngine>();
        services.AddSingleton(sp => new PptDocumentStore(
            Path.Combine(dataDir, "ppt-docs"),
            sp.GetRequiredService<OpenXmlPptEngine>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            sp.GetRequiredService<NativeGitColdRepository>()));

        services.AddSingleton<OpenXmlUniverConverter>();
        services.AddSingleton<ExcelWorkbookAnalyzer>();
        services.AddSingleton<WorkbookComplexityGuard>();
        services.AddSingleton<IDocumentComplexityGuard>(sp => sp.GetRequiredService<WorkbookComplexityGuard>());
        services.AddSingleton(sp => new WorkspaceDocumentCatalog(
            dataDir,
            sp.GetRequiredService<OpenXmlUniverConverter>(),
            sp.GetRequiredService<IDocumentComplexityGuard>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            sp.GetRequiredService<NativeGitColdRepository>()));

        return services;
    }

    public static IServiceCollection AddStudioHostMcpModules(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddMcpToolModule<WorkspaceGitMcpToolModule>()
            .AddMcpToolModule<ExcelMcpToolModule>()
            .AddMcpToolModule<WordMcpToolModule>()
            .AddMcpToolModule<PdfMcpToolModule>()
            .AddMcpToolModule<PptMcpToolModule>()
            .AddAgentPromptContributor<OfficeSuitePromptContributor>();

        return services;
    }

    /// <summary>
    /// Creates a schema-only <see cref="McpToolRegistry"/> containing all 48 tools across all 7 modules
    /// (CanvasViewport, Skills, WorkspaceGit, Excel, Word, PDF, PPT) for lightweight inspection and unit tests.
    /// </summary>
    public static McpToolRegistry CreateFullSuiteSchemaRegistry() =>
        new([
            new SchemaOnlyModule("workspace-git", 10, true, [], [], WorkspaceGitMcpToolModule.GetStaticToolDefinitions()),
            new CanvasViewportMcpToolModule(new CanvasRpcBridge(), new CanvasCursorRegistry()),
            new SkillMcpToolModule(),
            new SchemaOnlyModule("excel", 30, false, ["excel"], ["excel", "xlsx", "sheets"], ExcelMcpToolModule.GetStaticToolDefinitions()),
            new SchemaOnlyModule("word", 40, false, ["word"], ["word", "docx"], WordMcpToolModule.GetStaticToolDefinitions()),
            new SchemaOnlyModule("pdf", 50, false, ["pdf"], ["pdf"], PdfMcpToolModule.GetStaticToolDefinitions()),
            new SchemaOnlyModule("ppt", 60, false, ["ppt"], ["ppt", "pptx", "slides"], PptMcpToolModule.GetStaticToolDefinitions())
        ]);

    /// <summary>
    /// Composes a full-suite <see cref="StudioMcpToolExecutor"/> from explicit store instances (useful in integration tests).
    /// </summary>
    public static StudioMcpToolExecutor CreateFullSuiteExecutor(
        WorkspaceStateRegistry state,
        WorkspaceDocumentCatalog catalog,
        SqliteHotSnapshotEngine hotEngine,
        WordDocumentStore wordStore,
        PdfDocumentStore pdfStore,
        PptDocumentStore pptStore,
        ColdWorkbookExporter coldExporter,
        CanvasRpcBridge bridge,
        CanvasCursorRegistry cursors,
        ApprovalGateService approvalGate,
        IHttpContextAccessor httpContextAccessor,
        SkillCatalogService? skillCatalog = null)
    {
        var registry = new McpToolRegistry([
            new WorkspaceGitMcpToolModule(catalog, hotEngine, coldExporter, bridge, approvalGate, wordStore, pdfStore, pptStore),
            new CanvasViewportMcpToolModule(bridge, cursors),
            new SkillMcpToolModule(skillCatalog),
            new ExcelMcpToolModule(catalog, hotEngine, bridge, cursors, approvalGate),
            new WordMcpToolModule(wordStore, bridge, approvalGate),
            new PdfMcpToolModule(pdfStore, bridge, approvalGate),
            new PptMcpToolModule(pptStore, bridge, approvalGate)
        ]);

        return new StudioMcpToolExecutor(registry, state, httpContextAccessor);
    }

    private sealed class SchemaOnlyModule(
        string moduleName,
        int order,
        bool isCore,
        IReadOnlyCollection<string> suiteKinds,
        IReadOnlyCollection<string> kindAliases,
        JsonArray tools) : IMcpToolModule
    {
        private readonly HashSet<string> _names = tools
            .Select(n => n?["name"]?.GetValue<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.Ordinal)!;

        public string ModuleName => moduleName;
        public int Order => order;
        public bool IsCore => isCore;
        public IReadOnlyCollection<string> SuiteKinds => suiteKinds;
        public IReadOnlyCollection<string> KindAliases => kindAliases;
        public JsonArray GetToolDefinitions() => tools;
        public bool CanHandle(string toolName) => _names.Contains(toolName);
        public Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct) =>
            Task.FromResult(McpToolResultHelper.ErrorResult($"Schema-only module '{moduleName}' cannot execute '{context.ToolName}'."));
    }
}
