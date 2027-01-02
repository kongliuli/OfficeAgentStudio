using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Studio.Core.Endpoints;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Skills;
using Xunit;

namespace Studio.Host.Tests;

public sealed class StudioCoreSkillsWorkflowTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "oas-skills-workflow-tests",
        Guid.NewGuid().ToString("N"));

    public StudioCoreSkillsWorkflowTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // ignore cleanup errors
        }
    }

    [Fact]
    public void SkillCatalog_LocalCrud_AndStatePersistence_WorkSafelyWithLegacyCompatibility()
    {
        var builtin = Path.Combine(_tempRoot, "builtin");
        var workspace = Path.Combine(_tempRoot, "workspace");
        var stateFile = Path.Combine(_tempRoot, "skills-state.json");

        WriteSkill(builtin, "builtin-audit", "Built-in audit skill", "excel");
        // Seed legacy boolean skills-state.json format
        File.WriteAllText(stateFile, """{"builtin-audit": false}""", new UTF8Encoding(false));

        var catalog = new SkillCatalogService(builtin, workspace, stateFile);
        var builtinLoaded = catalog.LoadSkill("builtin-audit");
        Assert.False(builtinLoaded.Enabled);
        Assert.False(builtinLoaded.Editable);
        Assert.False(builtinLoaded.QuickTrigger);
        Assert.True(builtinLoaded.McpExposed);

        // Create local skill via structured visual fields
        var created = catalog.CreateLocalSkill(new SkillSaveRequest(
            Name: "weekly-report-flow",
            Description: "Automates weekly status reports",
            Apps: ["word", "excel"],
            Triggers: ["weekly", "周报"],
            MaxRounds: 12,
            RecommendedTools: ["word_format_blocks"],
            Body: "# Weekly Flow\n1. Inspect document.\n2. Format summary.",
            Enabled: true,
            QuickTrigger: true,
            McpExposed: false));

        Assert.Equal("workspace", created.Source);
        Assert.True(created.Editable);
        Assert.True(created.QuickTrigger);
        Assert.False(created.McpExposed);
        Assert.Equal(12, created.Metadata.MaxRounds);
        Assert.True(File.Exists(Path.Combine(workspace, "weekly-report-flow", "SKILL.md")));

        // Update local skill
        var updated = catalog.UpdateLocalSkill("weekly-report-flow", new SkillSaveRequest(
            Name: "weekly-report-flow",
            Description: "Updated weekly report workflow",
            Apps: ["word"],
            MaxRounds: 10,
            Body: "# Updated Flow\n1. Summarize metrics.",
            QuickTrigger: false,
            McpExposed: true));

        Assert.Equal("Updated weekly report workflow", updated.Metadata.Description);
        Assert.Equal(10, updated.Metadata.MaxRounds);
        Assert.False(updated.QuickTrigger);
        Assert.True(updated.McpExposed);

        // Builtin cannot be edited, overwritten, or deleted
        Assert.Throws<UnauthorizedAccessException>(() =>
            catalog.CreateLocalSkill(new SkillSaveRequest("builtin-audit", Body: "# Hack")));
        Assert.Throws<UnauthorizedAccessException>(() =>
            catalog.UpdateLocalSkill("builtin-audit", new SkillSaveRequest("builtin-audit", Body: "# Hack")));
        Assert.Throws<UnauthorizedAccessException>(() =>
            catalog.DeleteLocalSkill("builtin-audit"));

        // Builtin CAN safely toggle QuickTrigger & McpExposed without modifying builtin SKILL.md
        var toggledBuiltin = catalog.UpdateSkillConfig("builtin-audit", enabled: true, quickTrigger: true, mcpExposed: false);
        Assert.True(toggledBuiltin.Enabled);
        Assert.True(toggledBuiltin.QuickTrigger);
        Assert.False(toggledBuiltin.McpExposed);

        // Reload from fresh catalog instance to verify disk persistence
        var reloaded = new SkillCatalogService(builtin, workspace, stateFile);
        var reloadedBuiltin = Assert.Single(reloaded.ListSkills(), s => s.Metadata.Name == "builtin-audit");
        Assert.True(reloadedBuiltin.Enabled);
        Assert.True(reloadedBuiltin.QuickTrigger);
        Assert.False(reloadedBuiltin.McpExposed);

        var reloadedLocal = reloaded.LoadSkill("weekly-report-flow");
        Assert.True(reloadedLocal.Editable);
        Assert.Contains("# Updated Flow", reloadedLocal.Body);
        Assert.True(reloadedLocal.McpExposed);

        // Delete local skill cleanly
        reloaded.DeleteLocalSkill("weekly-report-flow");
        Assert.Throws<KeyNotFoundException>(() => reloaded.LoadSkill("weekly-report-flow"));
        Assert.False(Directory.Exists(Path.Combine(workspace, "weekly-report-flow")));
    }

    [Fact]
    public async Task SkillMcpToolModule_RespectsMcpExposedFlag()
    {
        var builtin = Path.Combine(_tempRoot, "mcp-builtin");
        var workspace = Path.Combine(_tempRoot, "mcp-workspace");
        var stateFile = Path.Combine(_tempRoot, "mcp-state.json");

        WriteSkill(builtin, "public-skill", "Public MCP skill", "word");
        WriteSkill(builtin, "hidden-skill", "Private local-only skill", "word");

        var catalog = new SkillCatalogService(builtin, workspace, stateFile);
        catalog.UpdateSkillConfig("hidden-skill", mcpExposed: false);

        var module = new SkillMcpToolModule(catalog);

        var listRes = await module.ExecuteAsync(
            new McpToolExecutionContext("skill_list", "ws-1", "main", "doc-1", JsonDocument.Parse("""{"app_kind":"word"}""").RootElement, "", null, false),
            CancellationToken.None);
        Assert.NotEqual(true, listRes.IsError);
        var listText = Assert.IsType<TextContentBlock>(listRes.Content[0]).Text;
        Assert.Contains("public-skill", listText);
        Assert.DoesNotContain("hidden-skill", listText);

        var hiddenLoad = await module.ExecuteAsync(
            new McpToolExecutionContext("skill_load", "ws-1", "main", "doc-1", JsonDocument.Parse("""{"name":"hidden-skill"}""").RootElement, "", null, false),
            CancellationToken.None);
        Assert.True(hiddenLoad.IsError);

        var publicLoad = await module.ExecuteAsync(
            new McpToolExecutionContext("skill_load", "ws-1", "main", "doc-1", JsonDocument.Parse("""{"name":"public-skill"}""").RootElement, "", null, false),
            CancellationToken.None);
        Assert.NotEqual(true, publicLoad.IsError);
    }

    [Fact]
    public async Task SkillsHttpEndpoints_SupportCrudConfigTogglesAndSecurityValidation()
    {
        var dataDir = Path.Combine(_tempRoot, "http-data");
        var builtinDir = Path.Combine(_tempRoot, "http-builtin");
        WriteSkill(builtinDir, "core-builtin", "Core built-in skill", "word");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStudioCore(o =>
        {
            o.DataDir = dataDir;
            o.BuiltinSkillsDir = builtinDir;
        });

        await using var app = builder.Build();
        await app.Services.GetRequiredService<SqliteHotSnapshotEngine>().InitializeAsync();
        app.MapStudioCoreSkillEndpoints();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var client = new HttpClient { BaseAddress = new Uri(address) };
        var jsonOpts = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        // 1. Reject invalid slug & path traversal
        using var badSlugResp = await client.PostAsJsonAsync("/api/skills", new SkillSaveRequest(
            Name: "../escape",
            Body: "# Malicious"));
        Assert.Equal(HttpStatusCode.BadRequest, badSlugResp.StatusCode);

        // 2. Create local skill via POST /api/skills
        using var createResp = await client.PostAsJsonAsync("/api/skills", new SkillSaveRequest(
            Name: "contract-checklist",
            Description: "Contract review checklist",
            Apps: ["word", "pdf"],
            MaxRounds: 10,
            Body: "# Checklist\n- Verify indemnity clause",
            QuickTrigger: true,
            McpExposed: true));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = await createResp.Content.ReadFromJsonAsync<SkillEntry>(jsonOpts);
        Assert.NotNull(created);
        Assert.True(created.Editable);
        Assert.True(created.QuickTrigger);
        Assert.True(created.McpExposed);

        // 3. Edit local skill via PUT /api/skills/{name}
        using var updateResp = await client.PutAsJsonAsync("/api/skills/contract-checklist", new SkillSaveRequest(
            Name: "contract-checklist",
            Description: "Updated checklist",
            Apps: ["word"],
            MaxRounds: 14,
            Body: "# Checklist v2\n- Verify liability cap"));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = await updateResp.Content.ReadFromJsonAsync<SkillEntry>(jsonOpts);
        Assert.NotNull(updated);
        Assert.Equal("Updated checklist", updated.Metadata.Description);
        Assert.Equal(14, updated.Metadata.MaxRounds);

        // 4. Builtin protection returns 403 Forbidden
        using var editBuiltinResp = await client.PutAsJsonAsync("/api/skills/core-builtin", new SkillSaveRequest(
            Name: "core-builtin",
            Body: "# Tamper"));
        Assert.Equal(HttpStatusCode.Forbidden, editBuiltinResp.StatusCode);

        using var delBuiltinResp = await client.DeleteAsync("/api/skills/core-builtin");
        Assert.Equal(HttpStatusCode.Forbidden, delBuiltinResp.StatusCode);

        // 5. Toggle QuickTrigger & McpExposed via POST /api/skills/{name}/config
        using var cfgResp = await client.PostAsJsonAsync("/api/skills/core-builtin/config", new SkillConfigUpdateRequest(
            QuickTrigger: true,
            McpExposed: false));
        Assert.Equal(HttpStatusCode.OK, cfgResp.StatusCode);
        var cfgUpdated = await cfgResp.Content.ReadFromJsonAsync<SkillEntry>(jsonOpts);
        Assert.NotNull(cfgUpdated);
        Assert.True(cfgUpdated.QuickTrigger);
        Assert.False(cfgUpdated.McpExposed);

        // 6. Query filters: quickTriggerOnly & mcpOnly
        var quickJson = await client.GetFromJsonAsync<JsonObject>("/api/skills?quickTriggerOnly=true");
        Assert.Equal(2, quickJson?["count"]?.GetValue<int>());

        var mcpJson = await client.GetFromJsonAsync<JsonObject>("/api/skills?mcpOnly=true");
        Assert.Equal(1, mcpJson?["count"]?.GetValue<int>());

        // 7. Delete local skill via DELETE /api/skills/{name}
        using var delLocalResp = await client.DeleteAsync("/api/skills/contract-checklist");
        Assert.Equal(HttpStatusCode.OK, delLocalResp.StatusCode);

        using var getDeletedResp = await client.GetAsync("/api/skills/contract-checklist");
        Assert.Equal(HttpStatusCode.NotFound, getDeletedResp.StatusCode);

        await app.StopAsync();
    }

    private static void WriteSkill(string sourceRoot, string name, string description, string apps = "all")
    {
        var dir = Path.Combine(sourceRoot, name);
        Directory.CreateDirectory(dir);
        var md = $"---\nname: {name}\ndescription: {description}\napps: [{apps}]\n---\n# {name}\n{description}";
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), md, new UTF8Encoding(false));
    }
}
