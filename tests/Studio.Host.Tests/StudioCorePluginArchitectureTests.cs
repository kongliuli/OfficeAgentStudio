using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Studio.Core;
using Studio.Core.Agent;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Core.Skills;
using Studio.Core.Workspace;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Mcp.Modules;
using Xunit;
using CoreMcpToolRegistry = Studio.Core.Mcp.McpToolRegistry;
using HostMcpToolRegistry = Studio.Host.Mcp.McpToolRegistry;

namespace Studio.Host.Tests;

public sealed class StudioCorePluginArchitectureTests : IDisposable
{
    private readonly string _tempRoot;

    public StudioCorePluginArchitectureTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"oas-core-plugin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    private IConfiguration BuildTestConfig(string subDir)
    {
        var dataDir = Path.Combine(_tempRoot, subDir);
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Studio:DataDir"] = dataDir,
                ["Studio:DefaultWorkspaceId"] = "ws-core-test",
                ["Studio:DefaultDocumentId"] = "doc-core-test"
            })
            .Build();
    }

    [Fact]
    public async Task AddStudioCore_AloneComposesSharedServicesAndCoreModulesWithoutOfficeProducts()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStudioCore(BuildTestConfig("core-only"), _tempRoot);

        await using var sp = services.BuildServiceProvider();
        await sp.InitializeStudioCoreAsync();

        var registry = sp.GetRequiredService<CoreMcpToolRegistry>();
        var executor = sp.GetRequiredService<StudioMcpToolExecutor>();
        var agent = sp.GetRequiredService<OpenAiAgentService>();
        var skills = sp.GetRequiredService<SkillCatalogService>();
        var hotEngine = sp.GetRequiredService<SqliteHotSnapshotEngine>();
        var coldRepo = sp.GetRequiredService<NativeGitColdRepository>();
        var bridge = sp.GetRequiredService<CanvasRpcBridge>();
        var cursors = sp.GetRequiredService<CanvasCursorRegistry>();
        var gate = sp.GetRequiredService<ApprovalGateService>();
        var state = sp.GetRequiredService<WorkspaceStateRegistry>();

        Assert.NotNull(executor);
        Assert.NotNull(agent);
        Assert.NotNull(skills);
        Assert.NotNull(hotEngine);
        Assert.NotNull(coldRepo);
        Assert.NotNull(bridge);
        Assert.NotNull(cursors);
        Assert.NotNull(gate);
        Assert.Equal("ws-core-test", state.DefaultWorkspaceId);

        var toolNames = registry.GetToolsForKinds(null)
            .Select(t => t!["name"]!.GetValue<string>())
            .ToList();

        Assert.Equal(["workspace_focus_viewport", "skill_list", "skill_load"], toolNames);
        Assert.Empty(registry.RegisteredSuiteKinds);

        // Execute a core shared tool directly without any Office product registered
        var skillListResult = await executor.ExecuteToolDirectAsync("skill_list", new JsonObject());
        Assert.NotEqual(true, skillListResult.IsError);
        var text = Assert.IsType<TextContentBlock>(skillListResult.Content[0]).Text;
        Assert.Contains("\"skills\"", text);
    }

    [Fact]
    public async Task CustomMcpToolModule_RegistersDispatchesAndEnforcesSuiteIsolation()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStudioCore(BuildTestConfig("custom-module"), _tempRoot);
        services.AddMcpToolModule<EchoMcpToolModule>();

        var httpAccessor = new HttpContextAccessor();
        services.AddSingleton<IHttpContextAccessor>(httpAccessor);

        await using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<CoreMcpToolRegistry>();
        var executor = sp.GetRequiredService<StudioMcpToolExecutor>();

        Assert.Contains("echo", registry.RegisteredSuiteKinds);
        Assert.True(registry.IsToolAllowedForSuite("echo_ping", "echo"));
        Assert.True(registry.IsToolAllowedForSuite("skill_list", "echo"));
        Assert.False(registry.IsToolAllowedForSuite("echo_ping", "pdf"));

        var echoTools = registry.GetToolsForKinds(["echo"])
            .Select(t => t!["name"]!.GetValue<string>())
            .ToList();
        Assert.Contains("echo_ping", echoTools);
        Assert.Contains("skill_list", echoTools);

        // Verify route suite resolution & isolation rules for custom suite endpoints
        var okCtx = new DefaultHttpContext();
        okCtx.Request.Path = "/mcp/echo";
        Assert.Equal("echo", StudioMcpToolExecutor.ResolveRouteSuiteKind(okCtx));
        Assert.True(registry.IsToolAllowedForSuite("echo_ping", "echo"));

        var blockedCtx = new DefaultHttpContext();
        blockedCtx.Request.Path = "/mcp/pdf";
        Assert.Equal("pdf", StudioMcpToolExecutor.ResolveRouteSuiteKind(blockedCtx));
        Assert.False(registry.IsToolAllowedForSuite("echo_ping", "pdf"));

        // Direct call to registered custom module succeeds
        httpAccessor.HttpContext = okCtx;
        var okResult = await executor.ExecuteToolDirectAsync("echo_ping", new JsonObject
        {
            ["message"] = "hello-studio-core"
        });
        Assert.NotEqual(true, okResult.IsError);
        var okText = Assert.IsType<TextContentBlock>(okResult.Content[0]).Text;
        Assert.Contains("hello-studio-core", okText);

        // Direct call to an unregistered tool returns an error
        var unknownResult = await executor.ExecuteToolDirectAsync("nonexistent_tool", new JsonObject());
        Assert.True(unknownResult.IsError);
        var unknownText = Assert.IsType<TextContentBlock>(unknownResult.Content[0]).Text;
        Assert.Contains("Unknown or unregistered MCP tool", unknownText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void McpToolRegistry_RejectsDuplicateToolNamesAcrossModules()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new CoreMcpToolRegistry([new EchoMcpToolModule(), new DuplicateEchoMcpToolModule()]));

        Assert.Contains("echo_ping", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelectiveSingleProductHost_ComposesStudioCorePlusPdfOnly()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStudioCore(BuildTestConfig("pdf-only"), _tempRoot);

        // Only register PDF product services + PdfMcpToolModule (no Excel, Word, or PPT)
        services.AddSingleton<PdfPigInspector>();
        services.AddSingleton<PdfPhysicalWriter>();
        services.AddSingleton(sp => new PdfDocumentStore(
            Path.Combine(sp.GetRequiredService<StudioCoreOptions>().DataDir, "pdf-docs"),
            sp.GetRequiredService<PdfPigInspector>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            coldRepo: sp.GetRequiredService<NativeGitColdRepository>(),
            physicalWriter: sp.GetRequiredService<PdfPhysicalWriter>()));
        services.AddMcpToolModule<PdfMcpToolModule>();

        await using var sp = services.BuildServiceProvider();
        await sp.InitializeStudioCoreAsync();

        var registry = sp.GetRequiredService<CoreMcpToolRegistry>();
        Assert.Equal(["pdf"], registry.RegisteredSuiteKinds.ToArray());

        var allNames = registry.GetToolsForKinds(null)
            .Select(t => t!["name"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);

        // 3 core shared + 10 PDF = 13 tools
        Assert.Equal(13, allNames.Count);
        Assert.Contains("pdf_inspect_structure", allNames);
        Assert.Contains("skill_list", allNames);
        Assert.DoesNotContain("excel_apply_edits", allNames);
        Assert.DoesNotContain("word_read_paragraphs", allNames);
        Assert.DoesNotContain("ppt_read_slides_batch", allNames);
    }

    [Fact]
    public async Task FullStudioHostComposition_MatchesExpected44ToolsAndAllProductSuites()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddStudioCore(BuildTestConfig("full-host"), _tempRoot);
        services.AddStudioHostProducts();

        await using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<CoreMcpToolRegistry>();

        var diTools = registry.GetToolsForKinds(null)
            .Select(t => t!["name"]!.GetValue<string>())
            .ToList();
        var staticTools = HostMcpToolRegistry.GetToolsForKinds(null)
            .Select(t => t!["name"]!.GetValue<string>())
            .ToList();

        Assert.Equal(44, diTools.Count);
        Assert.Equal(staticTools, diTools);
        Assert.Contains("excel", registry.RegisteredSuiteKinds);
        Assert.Contains("word", registry.RegisteredSuiteKinds);
        Assert.Contains("pdf", registry.RegisteredSuiteKinds);
        Assert.Contains("ppt", registry.RegisteredSuiteKinds);
    }

    private sealed class EchoMcpToolModule : IMcpToolModule
    {
        public string ModuleId => "echo";
        public int Order => 500;
        public IReadOnlyCollection<string> SuiteKinds { get; } = ["echo"];

        public IReadOnlyList<JsonObject> GetToolDefinitions() =>
        [
            new JsonObject
            {
                ["name"] = "echo_ping",
                ["description"] = "Test echo tool for IMcpToolModule verification.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["message"] = new JsonObject { ["type"] = "string" }
                    }
                }
            }
        ];

        public bool CanHandle(string toolName) => string.Equals(toolName, "echo_ping", StringComparison.Ordinal);

        public Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
        {
            var message = context.Arguments.TryGetProperty("message", out var prop) && prop.ValueKind == System.Text.Json.JsonValueKind.String
                ? prop.GetString() ?? "pong"
                : "pong";
            return Task.FromResult(McpToolHelpers.OkResult(new { echoed = message, workspace = context.WorkspaceId }));
        }
    }

    private sealed class DuplicateEchoMcpToolModule : IMcpToolModule
    {
        public string ModuleId => "echo-dup";
        public int Order => 501;
        public IReadOnlyCollection<string> SuiteKinds { get; } = ["echo-dup"];

        public IReadOnlyList<JsonObject> GetToolDefinitions() =>
        [
            new JsonObject
            {
                ["name"] = "echo_ping",
                ["description"] = "Duplicate tool name to test conflict detection."
            }
        ];

        public bool CanHandle(string toolName) => string.Equals(toolName, "echo_ping", StringComparison.Ordinal);

        public Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
            => Task.FromResult(McpToolHelpers.OkResult(new { ok = true }));
    }
}
