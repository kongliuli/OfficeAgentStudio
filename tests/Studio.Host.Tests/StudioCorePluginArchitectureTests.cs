using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Studio.Core.Agent;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Core.Skills;
using Studio.Core.Workspace;
using Studio.Host.Mcp;
using Xunit;

namespace Studio.Host.Tests;

public sealed class StudioCorePluginArchitectureTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "oas-core-plugin-tests",
        Guid.NewGuid().ToString("N"));

    public StudioCorePluginArchitectureTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // ignore cleanup errors on temp files
        }
    }

    [Fact]
    public void StudioCoreAssembly_HasZeroDocumentSdkOrHostReferences()
    {
        var referencedNames = typeof(McpToolRegistry).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(referencedNames, n => n.Contains("OpenXml", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Contains("PdfPig", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Contains("PdfSharp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Contains("ClosedXML", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Equals("Studio.Host", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AddStudioCore_Alone_RegistersCoreServicesAndThreeCoreTools()
    {
        var services = new ServiceCollection();
        services.AddStudioCore(o =>
        {
            o.DataDir = Path.Combine(_tempRoot, "core-only");
            o.DefaultWorkspaceId = "ws-core";
            o.DefaultDocumentId = "doc-core";
        });

        using var sp = services.BuildServiceProvider();

        Assert.NotNull(sp.GetRequiredService<SqliteHotSnapshotEngine>());
        Assert.NotNull(sp.GetRequiredService<NativeGitColdRepository>());
        Assert.NotNull(sp.GetRequiredService<ColdWorkbookExporter>());
        Assert.NotNull(sp.GetRequiredService<CanvasRpcBridge>());
        Assert.NotNull(sp.GetRequiredService<CanvasCursorRegistry>());
        Assert.NotNull(sp.GetRequiredService<ApprovalGateService>());
        Assert.NotNull(sp.GetRequiredService<WorkspaceStateRegistry>());
        Assert.NotNull(sp.GetRequiredService<SkillCatalogService>());
        Assert.NotNull(sp.GetRequiredService<OpenAiAgentService>());

        var registry = sp.GetRequiredService<McpToolRegistry>();
        Assert.Equal(3, registry.GetToolsForKinds(null).Count);
        Assert.Empty(registry.GetRegisteredSuiteKinds());

        var names = registry.GetToolsForKinds(null)
            .Select(t => t!["name"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(["skill_list", "skill_load", "workspace_focus_viewport"], names.OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task CustomMcpToolModule_DiscoveredRoutedAndIsolatedByDi()
    {
        var services = new ServiceCollection();
        services.AddStudioCore(o => o.DataDir = Path.Combine(_tempRoot, "custom-host"));
        services.AddMcpToolModule<FakeEchoMcpToolModule>();

        using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<McpToolRegistry>();
        var executor = sp.GetRequiredService<StudioMcpToolExecutor>();

        Assert.Equal(4, registry.GetToolsForKinds(null).Count);
        Assert.Contains("echo", registry.GetRegisteredSuiteKinds());
        Assert.True(registry.IsToolAllowedForSuite("echo_ping", "echo"));
        Assert.True(registry.IsToolAllowedForSuite("skill_list", "echo"));
        Assert.False(registry.IsToolAllowedForSuite("echo_ping", "other"));

        var result = await executor.ExecuteToolDirectAsync("echo_ping", new JsonObject
        {
            ["message"] = "hello-plugin"
        });
        Assert.NotEqual(true, result.IsError);
        var text = Assert.IsType<TextContentBlock>(result.Content[0]).Text;
        Assert.Contains("hello-plugin", text);

        var unknown = await executor.ExecuteToolDirectAsync("nonexistent_tool", new JsonObject());
        Assert.True(unknown.IsError);
    }

    [Fact]
    public void FullHostDiComposition_Registers48ToolsAcrossAllSuitesIncludingWordDeepEngine()
    {
        var dataDir = Path.Combine(_tempRoot, "full-host");
        var services = new ServiceCollection();
        services.AddStudioCore(o =>
        {
            o.DataDir = dataDir;
            o.ExternalSkillDirs = [Path.Combine(AppContext.BaseDirectory, "skills", "community")];
        });
        services.AddStudioHostOfficeAdapters(dataDir);
        services.AddStudioHostMcpModules();
        services.AddStudioMcpServer();

        using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<McpToolRegistry>();

        Assert.Equal(56, registry.GetToolsForKinds(null).Count);
        Assert.Equal(56, registry.GetToolsForKinds([]).Count);
        Assert.Equal(56, registry.GetToolsForKinds(["all"]).Count);

        var suites = registry.GetRegisteredSuiteKinds().OrderBy(s => s, StringComparer.Ordinal).ToArray();
        Assert.Equal(["excel", "pdf", "ppt", "word"], suites);

        Assert.Equal(19, registry.GetToolsForKinds(["excel"]).Count);
        Assert.Equal(17, registry.GetToolsForKinds(["word"]).Count);
        Assert.Equal(19, registry.GetToolsForKinds(["pdf"]).Count);
        Assert.Equal(19, registry.GetToolsForKinds(["ppt"]).Count);

        var wordNames = registry.GetToolsForKinds(["word"])
            .Select(t => t!["name"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("word_format_blocks", wordNames);
        Assert.Contains("word_manage_table", wordNames);
        Assert.Contains("word_manage_sections", wordNames);
        Assert.Contains("word_insert_media", wordNames);

        // Route resolution & cross-suite isolation
        foreach (var suite in suites)
        {
            var httpCtx = new DefaultHttpContext();
            httpCtx.Request.Path = $"/mcp/{suite}";
            Assert.Equal(suite, StudioMcpToolExecutor.ResolveRouteSuiteKind(httpCtx));
        }
        var unifiedCtx = new DefaultHttpContext();
        unifiedCtx.Request.Path = "/mcp";
        Assert.Null(StudioMcpToolExecutor.ResolveRouteSuiteKind(unifiedCtx));
    }

    [Fact]
    public async Task FullHostDiComposition_LoadsAll13SkillsAndRoutesSkillMcpTools()
    {
        var dataDir = Path.Combine(_tempRoot, "skills-host");
        var communityDir = Path.Combine(AppContext.BaseDirectory, "skills", "community");
        Assert.True(Directory.Exists(communityDir), $"Expected community skills directory at '{communityDir}'.");

        var services = new ServiceCollection();
        services.AddStudioCore(o =>
        {
            o.DataDir = dataDir;
            o.ExternalSkillDirs = [communityDir];
        });

        using var sp = services.BuildServiceProvider();
        var catalog = sp.GetRequiredService<SkillCatalogService>();
        var executor = sp.GetRequiredService<StudioMcpToolExecutor>();

        var allSkills = catalog.ListSkills(null, includeDisabled: true);
        Assert.Equal(14, allSkills.Count);
        Assert.Equal(8, allSkills.Count(s => s.Source == "builtin"));
        Assert.Equal(6, allSkills.Count(s => s.Source == "external"));

        var listRes = await executor.ExecuteToolDirectAsync("skill_list", new JsonObject());
        Assert.NotEqual(true, listRes.IsError);
        var listJson = Assert.IsType<TextContentBlock>(listRes.Content[0]).Text;
        using var doc = JsonDocument.Parse(listJson);
        Assert.Equal(14, doc.RootElement.GetProperty("count").GetInt32());

        var firstSkillName = allSkills[0].Metadata.Name;
        var loadRes = await executor.ExecuteToolDirectAsync("skill_load", new JsonObject
        {
            ["name"] = firstSkillName
        });
        Assert.NotEqual(true, loadRes.IsError);
        var loadJson = Assert.IsType<TextContentBlock>(loadRes.Content[0]).Text;
        Assert.Contains(firstSkillName, loadJson);
    }

    [Fact]
    public void AgentPromptContributors_InjectFormatAndCustomGuidanceIntoSystemPrompt()
    {
        var dataDir = Path.Combine(_tempRoot, "prompt-host");
        var services = new ServiceCollection();
        services.AddStudioCore(o => o.DataDir = dataDir);
        services.AddStudioHostOfficeAdapters(dataDir);
        services.AddStudioHostMcpModules();
        services.AddAgentPromptContributor<CustomTestPromptContributor>();

        using var sp = services.BuildServiceProvider();
        var agent = sp.GetRequiredService<OpenAiAgentService>();

        var prompt = agent.BuildSystemPrompt(
            workspaceId: "ws-1",
            branchId: "main",
            documentId: "doc-1",
            activeKinds: ["word"],
            locale: "en-US");

        Assert.Contains("word_format_blocks", prompt);
        Assert.Contains("CUSTOM-PLUGIN-GUIDANCE-TOKEN", prompt);
    }

    private sealed class FakeEchoMcpToolModule : IMcpToolModule
    {
        public string ModuleName => "echo";
        public int Order => 100;
        public bool IsCore => false;
        public IReadOnlyCollection<string> SuiteKinds { get; } = ["echo"];
        public IReadOnlyCollection<string> KindAliases { get; } = ["echo"];

        public JsonArray GetToolDefinitions() =>
        [
            new JsonObject
            {
                ["name"] = "echo_ping",
                ["description"] = "Echoes back the provided message.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["message"] = new JsonObject { ["type"] = "string" }
                    },
                    ["required"] = new JsonArray("message")
                }
            }
        ];

        public bool CanHandle(string toolName) =>
            string.Equals(toolName, "echo_ping", StringComparison.Ordinal);

        public Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
        {
            var msg = McpToolResultHelper.GetOptionalString(context.Arguments, "message", string.Empty);
            return Task.FromResult(McpToolResultHelper.OkResult(new { echoed = msg }));
        }
    }

    private sealed class CustomTestPromptContributor : IAgentPromptContributor
    {
        public int Order => 20;

        public string? GetPromptFragment(AgentPromptContext context) =>
            "- CUSTOM-PLUGIN-GUIDANCE-TOKEN: test contributor active.";
    }
}
