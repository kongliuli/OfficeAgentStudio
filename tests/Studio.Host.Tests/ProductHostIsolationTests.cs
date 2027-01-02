using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Studio.Core.Mcp;
using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Mcp;
using Studio.Host.Products;
using Studio.Host.Security;
using Xunit;

namespace Studio.Host.Tests;

public sealed class ProductHostIsolationTests
{
    private static readonly string[] AllKinds = ["excel", "word", "pdf", "ppt"];

    [Fact]
    public void ProductHostProfiles_HaveDistinctNonCollidingRuntimeDefaults()
    {
        var profiles = ProductHostProfile.All;
        Assert.Equal(4, profiles.Count);

        Assert.Equal(5181, ProductHostProfile.Excel.DefaultPort);
        Assert.Equal(5182, ProductHostProfile.Word.DefaultPort);
        Assert.Equal(5183, ProductHostProfile.Pdf.DefaultPort);
        Assert.Equal(5184, ProductHostProfile.Ppt.DefaultPort);

        Assert.Equal(4, profiles.Select(p => p.DefaultPort).Distinct().Count());
        Assert.Equal(4, profiles.Select(p => p.McpRoute).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(4, profiles.Select(p => p.DataDirName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(4, profiles.Select(p => p.DefaultWorkspaceId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(4, profiles.Select(p => p.DefaultDocumentId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(4, profiles.Select(p => p.ServerName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(4, profiles.Select(p => p.EnvUrlKey).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var allSkills = profiles.SelectMany(p => p.BuiltinSkillNames).ToList();
        Assert.Equal(9, allSkills.Count);
        Assert.Equal(9, allSkills.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("excel-formula-and-pivot-analyst", ProductHostProfile.Excel.BuiltinSkillNames);
        Assert.Contains("word-contract-redline", ProductHostProfile.Word.BuiltinSkillNames);
        Assert.Contains("word-report-formatter", ProductHostProfile.Word.BuiltinSkillNames);
        Assert.Contains("ppt-outline-to-deck", ProductHostProfile.Ppt.BuiltinSkillNames);
    }

    [Fact]
    public async Task FourProductHosts_StartConcurrently_EnforceRouteDiUploadAndRollbackIsolation()
    {
        await using var excel = await RunningProductHost.StartAsync(ProductHostProfile.Excel);
        await using var word = await RunningProductHost.StartAsync(ProductHostProfile.Word);
        await using var pdf = await RunningProductHost.StartAsync(ProductHostProfile.Pdf);
        await using var ppt = await RunningProductHost.StartAsync(ProductHostProfile.Ppt);

        // 1. DI container isolation: each host registers ONLY its own product engine/store
        Assert.NotNull(excel.App.Services.GetService<OpenXmlUniverConverter>());
        Assert.NotNull(excel.App.Services.GetService<WorkbookComplexityGuard>());
        Assert.Null(excel.App.Services.GetService<WordDocumentStore>());
        Assert.Null(excel.App.Services.GetService<WordDeepEngine>());
        Assert.Null(excel.App.Services.GetService<PdfDocumentStore>());
        Assert.Null(excel.App.Services.GetService<PptDocumentStore>());

        Assert.NotNull(word.App.Services.GetService<OpenXmlWordEngine>());
        Assert.NotNull(word.App.Services.GetService<WordDeepEngine>());
        Assert.NotNull(word.App.Services.GetService<WordDocumentStore>());
        Assert.Null(word.App.Services.GetService<OpenXmlUniverConverter>());
        Assert.Null(word.App.Services.GetService<PdfDocumentStore>());
        Assert.Null(word.App.Services.GetService<PptDocumentStore>());

        Assert.NotNull(pdf.App.Services.GetService<PdfPigInspector>());
        Assert.NotNull(pdf.App.Services.GetService<PdfPhysicalWriter>());
        Assert.NotNull(pdf.App.Services.GetService<PdfDocumentStore>());
        Assert.Null(pdf.App.Services.GetService<OpenXmlUniverConverter>());
        Assert.Null(pdf.App.Services.GetService<WordDocumentStore>());
        Assert.Null(pdf.App.Services.GetService<PptDocumentStore>());

        Assert.NotNull(ppt.App.Services.GetService<OpenXmlPptEngine>());
        Assert.NotNull(ppt.App.Services.GetService<PptDocumentStore>());
        Assert.Null(ppt.App.Services.GetService<OpenXmlUniverConverter>());
        Assert.Null(ppt.App.Services.GetService<WordDocumentStore>());
        Assert.Null(ppt.App.Services.GetService<PdfDocumentStore>());

        // 2. HTTP route isolation: own routes mapped, foreign routes return 404
        // Excel route check: invalid docId returns 400 on Excel (route mapped), 404 on Word/Pdf/Ppt (route unmapped)
        Assert.Equal(HttpStatusCode.BadRequest, (await excel.Client.GetAsync("/api/excel/snapshot?documentId=../bad")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await word.Client.GetAsync("/api/excel/snapshot?documentId=../bad")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await pdf.Client.GetAsync("/api/excel/snapshot?documentId=../bad")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ppt.Client.GetAsync("/api/excel/snapshot?documentId=../bad")).StatusCode);

        // Word routes (including v2.1.0 WordDeepEngine /api/word/markdown)
        Assert.Equal(HttpStatusCode.OK, (await word.Client.GetAsync("/api/word/projection")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await word.Client.GetAsync("/api/word/markdown")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await excel.Client.GetAsync("/api/word/projection")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await excel.Client.GetAsync("/api/word/markdown")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await pdf.Client.GetAsync("/api/word/projection")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ppt.Client.GetAsync("/api/word/projection")).StatusCode);

        // PDF routes (including PdfDeepEndpoints /api/pdf/forms)
        Assert.Equal(HttpStatusCode.OK, (await pdf.Client.GetAsync("/api/pdf/structure")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await pdf.Client.GetAsync("/api/pdf/forms")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await excel.Client.GetAsync("/api/pdf/structure")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await word.Client.GetAsync("/api/pdf/structure")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ppt.Client.GetAsync("/api/pdf/forms")).StatusCode);

        // PPT routes
        Assert.Equal(HttpStatusCode.OK, (await ppt.Client.GetAsync("/api/ppt/projection")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ppt.Client.GetAsync("/api/ppt/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await excel.Client.GetAsync("/api/ppt/projection")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await word.Client.GetAsync("/api/ppt/projection")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await pdf.Client.GetAsync("/api/ppt/audit")).StatusCode);

        // 3. Workspace upload rejects foreign file extensions on isolated hosts
        using (var form = new MultipartFormDataContent())
        {
            var fakeDocx = new ByteArrayContent(Encoding.UTF8.GetBytes("not-a-real-docx"));
            form.Add(fakeDocx, "file", "foreign.docx");
            var uploadResp = await excel.Client.PostAsync("/api/workspace/documents/upload", form);
            Assert.Equal(HttpStatusCode.BadRequest, uploadResp.StatusCode);
            var errBody = await uploadResp.Content.ReadAsStringAsync();
            Assert.Contains("not enabled", errBody, StringComparison.OrdinalIgnoreCase);
        }

        // 4. Unified rollback on WordAgent works cleanly without PdfDocumentStore or PptDocumentStore registered
        var wordStore = word.App.Services.GetRequiredService<WordDocumentStore>();
        var first = await wordStore.CheckpointAndTrackAsync("word-main", "main", "report-q4-01", "test", "v1");
        var second = await wordStore.CheckpointAndTrackAsync("word-main", "main", "report-q4-01", "test", "v2");
        Assert.NotEqual(first.HotCommitId, second.HotCommitId);

        using var rbReq = new StringContent(
            JsonSerializer.Serialize(new
            {
                workspaceId = "word-main",
                branchId = "main",
                targetCommitId = first.HotCommitId
            }),
            Encoding.UTF8,
            "application/json");
        var rbResp = await word.Client.PostAsync("/api/git/rollback", rbReq);
        Assert.Equal(HttpStatusCode.OK, rbResp.StatusCode);
    }

    [Fact]
    public async Task FourProductHosts_EnforceStrictMcpIsolation_AndAccountForAll48Tools()
    {
        await using var excel = await RunningProductHost.StartAsync(ProductHostProfile.Excel);
        await using var word = await RunningProductHost.StartAsync(ProductHostProfile.Word);
        await using var pdf = await RunningProductHost.StartAsync(ProductHostProfile.Pdf);
        await using var ppt = await RunningProductHost.StartAsync(ProductHostProfile.Ppt);

        var hosts = new[] { excel, word, pdf, ppt };
        var unionTools = new HashSet<string>(StringComparer.Ordinal);

        foreach (var host in hosts)
        {
            // Initialize on own /mcp/{kind}
            var (initResp, initJson) = await PostMcpAsync(host.Client, host.Profile.McpRoute, "initialize", new
            {
                protocolVersion = "2025-11-25",
                capabilities = new { },
                clientInfo = new { name = "isolation-test", version = "1.0.0" }
            });
            Assert.Equal(HttpStatusCode.OK, initResp.StatusCode);
            var sessionId = initResp.Headers.TryGetValues("Mcp-Session-Id", out var sids) ? sids.FirstOrDefault() : null;
            var serverName = initJson?["result"]?["serverInfo"]?["name"]?.GetValue<string>();
            Assert.Equal(host.Profile.ServerName, serverName);

            // List tools on own /mcp/{kind}
            var (listResp, listJson) = await PostMcpAsync(host.Client, host.Profile.McpRoute, "tools/list", new { }, sessionId);
            Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
            var toolsArray = listJson?["result"]?["tools"]?.AsArray();
            Assert.NotNull(toolsArray);

            var toolNames = toolsArray!
                .Select(t => t?["name"]?.GetValue<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .ToHashSet(StringComparer.Ordinal);

            // Shared tools present
            Assert.Contains("workspace_list_documents", toolNames);
            Assert.Contains("workspace_focus_viewport", toolNames);
            Assert.Contains("git_checkpoint_or_branch", toolNames);
            Assert.Contains("git_diff_and_rollback", toolNames);
            Assert.Contains("skill_list", toolNames);
            Assert.Contains("skill_load", toolNames);

            // Own product tools present, zero foreign product tools
            var foreignPrefixes = AllKinds.Where(k => k != host.Profile.Kind).Select(k => $"{k}_").ToArray();
            Assert.Contains(toolNames, n => n.StartsWith($"{host.Profile.Kind}_", StringComparison.Ordinal));
            foreach (var foreignPrefix in foreignPrefixes)
            {
                Assert.DoesNotContain(toolNames, n => n.StartsWith(foreignPrefix, StringComparison.Ordinal));
            }

            // Calling a foreign tool on /mcp/{kind} is rejected
            var foreignTool = host.Profile.Kind == "word" ? "pdf_inspect_structure" : "word_inspect_outline";
            var (foreignCallResp, foreignCallJson) = await PostMcpAsync(host.Client, host.Profile.McpRoute, "tools/call", new
            {
                name = foreignTool,
                arguments = new { workspace_id = host.Profile.DefaultWorkspaceId, branch_id = "main", document_id = host.Profile.DefaultDocumentId }
            }, sessionId);
            Assert.Equal(HttpStatusCode.OK, foreignCallResp.StatusCode);
            Assert.True(foreignCallJson?["result"]?["isError"]?.GetValue<bool>() == true);

            // Root /mcp and foreign /mcp/{other} are NOT mapped (return 404)
            var (rootResp, _) = await PostMcpAsync(host.Client, "/mcp", "initialize", new
            {
                protocolVersion = "2025-11-25",
                capabilities = new { },
                clientInfo = new { name = "isolation-test", version = "1.0.0" }
            });
            Assert.Equal(HttpStatusCode.NotFound, rootResp.StatusCode);

            foreach (var otherKind in AllKinds.Where(k => k != host.Profile.Kind))
            {
                var (otherResp, _) = await PostMcpAsync(host.Client, $"/mcp/{otherKind}", "initialize", new
                {
                    protocolVersion = "2025-11-25",
                    capabilities = new { },
                    clientInfo = new { name = "isolation-test", version = "1.0.0" }
                });
                Assert.Equal(HttpStatusCode.NotFound, otherResp.StatusCode);
            }

            // Verify WordAgent exposes & executes v2.1.0 WordDeepEngine tools and Word skills
            if (host.Profile.Kind == "word")
            {
                Assert.Contains("word_format_blocks", toolNames);
                Assert.Contains("word_manage_table", toolNames);
                Assert.Contains("word_manage_sections", toolNames);
                Assert.Contains("word_insert_media", toolNames);

                var (mdResp, mdJson) = await PostMcpAsync(host.Client, "/mcp/word", "tools/call", new
                {
                    name = "word_manage_sections",
                    arguments = new
                    {
                        workspace_id = "word-main",
                        branch_id = "main",
                        document_id = "report-q4-01",
                        action = "export_markdown"
                    }
                }, sessionId);
                Assert.Equal(HttpStatusCode.OK, mdResp.StatusCode);
                Assert.False(mdJson?["result"]?["isError"]?.GetValue<bool>() == true);
                var mdText = mdJson?["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? string.Empty;
                Assert.Contains("markdown", mdText, StringComparison.OrdinalIgnoreCase);

                var (skillResp, skillJson) = await PostMcpAsync(host.Client, "/mcp/word", "tools/call", new
                {
                    name = "skill_list",
                    arguments = new { include_disabled = true }
                }, sessionId);
                Assert.Equal(HttpStatusCode.OK, skillResp.StatusCode);
                var skillText = skillJson?["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? string.Empty;
                Assert.Contains("word-contract-redline", skillText, StringComparison.Ordinal);
                Assert.Contains("word-report-formatter", skillText, StringComparison.Ordinal);
                Assert.DoesNotContain("excel-sheet-organizer", skillText, StringComparison.Ordinal);
                Assert.DoesNotContain("pdf-deep-analysis", skillText, StringComparison.Ordinal);
                Assert.DoesNotContain("ppt-deck-builder", skillText, StringComparison.Ordinal);
            }

            foreach (var name in toolNames)
            {
                unionTools.Add(name);
            }
        }

        var expectedAll56 = StudioHostMcpExtensions.CreateFullSuiteSchemaRegistry().GetToolsForKinds(null)
            .Select(t => t?["name"]?.GetValue<string>()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(56, expectedAll56.Count);
        Assert.Equal(expectedAll56, unionTools);
    }

    [Fact]
    public async Task StdioMcpProxy_ResolvesAndRoutesToProductMcpEndpoint()
    {
        Assert.Equal(
            new Uri("http://127.0.0.1:5181/mcp/excel"),
            StdioMcpProxy.ResolveMcpEndpointUri("http://127.0.0.1:5181", "/mcp/excel"));
        Assert.Equal(
            new Uri("http://127.0.0.1:5182/mcp/word"),
            StdioMcpProxy.ResolveMcpEndpointUri("http://127.0.0.1:5182/mcp/word", "/mcp/word"));
        Assert.Equal(
            new Uri("http://127.0.0.1:5183/mcp/pdf"),
            StdioMcpProxy.ResolveMcpEndpointUri("http://127.0.0.1:5183/", "/mcp/pdf"));
        Assert.Equal(
            new Uri("http://localhost:5080/mcp"),
            StdioMcpProxy.ResolveMcpEndpointUri("http://localhost:5080"));

        await using var word = await RunningProductHost.StartAsync(ProductHostProfile.Word);
        using var stderr = new StringWriter();
        using var proxy = new StdioMcpProxy(word.BaseUrl, stderr, defaultMcpPath: ProductHostProfile.Word.McpRoute);
        Assert.Equal(new Uri($"{word.BaseUrl}/mcp/word"), proxy.McpEndpoint);

        var inputLines = string.Join('\n',
        [
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "ping", @params = new { } }),
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "server/discover",
                @params = new
                {
                    _meta = new Dictionary<string, object>
                    {
                        ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                        ["io.modelcontextprotocol/clientCapabilities"] = new { }
                    }
                }
            }),
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/list",
                @params = new
                {
                    _meta = new Dictionary<string, object>
                    {
                        ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                        ["io.modelcontextprotocol/clientCapabilities"] = new { }
                    }
                }
            })
        ]) + "\n";

        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(inputLines));
        using var stdout = new MemoryStream();
        await proxy.RunAsync(stdin, stdout, CancellationToken.None);

        var responses = Encoding.UTF8.GetString(stdout.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => JsonNode.Parse(line)!.AsObject())
            .ToDictionary(obj => obj["id"]!.GetValue<int>());

        Assert.True(responses.ContainsKey(1));
        Assert.Null(responses[1]["error"]);

        Assert.True(responses.ContainsKey(2));
        Assert.Equal(
            "office-agent-word",
            responses[2]["result"]?["_meta"]?["io.modelcontextprotocol/serverInfo"]?["name"]?.GetValue<string>());

        Assert.True(responses.ContainsKey(3));
        var toolNames = responses[3]["result"]?["tools"]?.AsArray()
            ?.Select(t => t?["name"]?.GetValue<string>()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.NotNull(toolNames);
        Assert.Contains("word_format_blocks", toolNames!);
        Assert.DoesNotContain("excel_inspect_workbook", toolNames!);
        Assert.DoesNotContain("pdf_inspect_structure", toolNames!);
        Assert.DoesNotContain("ppt_inspect_deck", toolNames!);
    }

    [Fact]
    public void ProductHostBuildOutputs_IsolateBuiltinSkillsWithNoCrossProductLeakage()
    {
        var repoRoot = FindRepoRoot();
        var configDir = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Debug";

        foreach (var profile in ProductHostProfile.All)
        {
            var productOutDir = Path.Combine(repoRoot, "src", "Products", profile.AssemblyName, "bin", configDir, "net10.0");
            Assert.True(Directory.Exists(productOutDir), $"Expected built product output directory: {productOutDir}");

            var builtinDir = Path.Combine(productOutDir, "skills", "builtin");
            Assert.True(Directory.Exists(builtinDir), $"Missing isolated skills/builtin dir for {profile.AssemblyName}: {builtinDir}");

            var actualSkills = Directory.GetDirectories(builtinDir)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();
            var expectedSkills = profile.BuiltinSkillNames
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(expectedSkills, actualSkills);

            var communityDir = Path.Combine(productOutDir, "skills", "community");
            Assert.False(Directory.Exists(communityDir), $"Community skills should not leak into {profile.AssemblyName}: {communityDir}");
        }
    }

    private static async Task<(HttpResponseMessage Response, JsonNode? Json)> PostMcpAsync(
        HttpClient client,
        string route,
        string method,
        object @params,
        string? sessionId = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, route);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Headers.TryAddWithoutValidation("Mcp-Method", method);
        req.Headers.TryAddWithoutValidation("Mcp-Protocol-Version", "2025-11-25");
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        }

        var payload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            method,
            @params
        });
        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        var resp = await client.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode || string.IsNullOrWhiteSpace(body))
        {
            return (resp, null);
        }

        var jsonText = body.Contains("data:", StringComparison.Ordinal)
            ? body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                  .FirstOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal))
                  ?[5..].Trim() ?? "{}"
            : body;

        return (resp, string.IsNullOrWhiteSpace(jsonText) ? null : JsonNode.Parse(jsonText));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OfficeAgentStudio.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate OfficeAgentStudio.sln above AppContext.BaseDirectory.");
    }

    private sealed class RunningProductHost : IAsyncDisposable
    {
        private readonly TemporaryDirectory _tempDir;

        public ProductHostProfile Profile { get; }
        public WebApplication App { get; }
        public string BaseUrl { get; }
        public HttpClient Client { get; }

        private RunningProductHost(ProductHostProfile profile, WebApplication app, string baseUrl, TemporaryDirectory tempDir)
        {
            Profile = profile;
            App = app;
            BaseUrl = baseUrl;
            _tempDir = tempDir;
            Client = new HttpClient { BaseAddress = new Uri(baseUrl) };
        }

        public static async Task<RunningProductHost> StartAsync(ProductHostProfile profile)
        {
            var tempDir = new TemporaryDirectory();
            var dataDir = Path.Combine(tempDir.Path, profile.DataDirName);
            var repoRoot = FindRepoRoot();
            var configDir = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Debug";
            var productBuiltinSkillDir = Path.Combine(repoRoot, "src", "Products", profile.AssemblyName, "bin", configDir, "net10.0", "skills", "builtin");

            var app = await ProductHostBootstrapper.BuildProductWebApplicationAsync(
                ["--urls", "http://127.0.0.1:0"],
                profile,
                builder =>
                {
                    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Studio:DataDir"] = dataDir,
                        ["Studio:BuiltinSkillDir"] = productBuiltinSkillDir
                    });
                });

            await app.StartAsync();
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            var baseUrl = addresses!.Addresses.First().TrimEnd('/');
            return new RunningProductHost(profile, app, baseUrl, tempDir);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
            _tempDir.Dispose();
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; }

        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"oas-product-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch
            {
                // Ignore best-effort temp cleanup issues in tests.
            }
        }
    }
}
