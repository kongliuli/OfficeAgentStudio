using System.Diagnostics;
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
using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Hosting;
using Studio.Host.Mcp;
using Studio.Host.Security;
using Xunit;

namespace Studio.Host.Tests;

public sealed class ProductHostIsolationTests
{
    public static TheoryData<string> ProductKinds => new()
    {
        "excel",
        "word",
        "pdf",
        "ppt"
    };

    private static ProductHostProfile GetProfile(string kind) => kind switch
    {
        "excel" => ProductHostProfile.Excel,
        "word" => ProductHostProfile.Word,
        "pdf" => ProductHostProfile.Pdf,
        "ppt" => ProductHostProfile.Ppt,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    [Fact]
    public void ProductHostProfiles_HaveDistinctDefaultPortsAndMcpRoutes()
    {
        var profiles = ProductHostProfile.All;
        Assert.Equal(4, profiles.Count);
        Assert.Equal(4, profiles.Select(p => p.Kind).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(4, profiles.Select(p => p.ProductName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(4, profiles.Select(p => p.ServiceName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(4, profiles.Select(p => p.DefaultPort).Distinct().Count());
        Assert.Equal(4, profiles.Select(p => p.McpRoute).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(4, profiles.Select(p => p.EndpointEnvVar).Distinct(StringComparer.Ordinal).Count());

        Assert.Equal("/mcp/excel", ProductHostProfile.Excel.McpRoute);
        Assert.Equal("/mcp/word", ProductHostProfile.Word.McpRoute);
        Assert.Equal("/mcp/pdf", ProductHostProfile.Pdf.McpRoute);
        Assert.Equal("/mcp/ppt", ProductHostProfile.Ppt.McpRoute);
    }

    [Theory]
    [MemberData(nameof(ProductKinds))]
    public async Task ProductHost_RegistersOnlyItsOwnProductEngineInDI(string kind)
    {
        var profile = GetProfile(kind);
        using var tempDir = new TempDir();

        await using var app = ProductHostApplication.CreateWebApplication(
            profile,
            ["--urls", "http://127.0.0.1:0"],
            builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Studio:DataDir"] = tempDir.Path
                });
            });

        var registeredProfile = app.Services.GetRequiredService<ProductHostProfile>();
        Assert.Equal(profile.Kind, registeredProfile.Kind);

        Assert.Equal(kind == "excel", app.Services.GetService<OpenXmlUniverConverter>() is not null);
        Assert.Equal(kind == "excel", app.Services.GetService<WorkbookComplexityGuard>() is not null);
        Assert.Equal(kind == "word", app.Services.GetService<OpenXmlWordEngine>() is not null);
        Assert.Equal(kind == "word", app.Services.GetService<WordDocumentStore>() is not null);
        Assert.Equal(kind == "pdf", app.Services.GetService<PdfPigInspector>() is not null);
        Assert.Equal(kind == "pdf", app.Services.GetService<PdfPhysicalWriter>() is not null);
        Assert.Equal(kind == "pdf", app.Services.GetService<PdfDocumentStore>() is not null);
        Assert.Equal(kind == "ppt", app.Services.GetService<OpenXmlPptEngine>() is not null);
        Assert.Equal(kind == "ppt", app.Services.GetService<PptDocumentStore>() is not null);
    }

    [Theory]
    [MemberData(nameof(ProductKinds))]
    public async Task ProductHost_BootsServesOwnRoutesAndMcpEndpoint_AndBlocksOtherProducts(string kind)
    {
        var profile = GetProfile(kind);
        using var tempDir = new TempDir();

        await using var app = ProductHostApplication.CreateWebApplication(
            profile,
            ["--urls", "http://127.0.0.1:0"],
            builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Studio:DataDir"] = tempDir.Path
                });
            });

        await ProductHostApplication.InitializeAsync(app);
        await app.StartAsync();

        try
        {
            var baseUrl = ResolveListeningAddress(app);
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(15) };

            // 1. Product info route
            var infoResp = await http.GetAsync("/api/product/info");
            Assert.Equal(HttpStatusCode.OK, infoResp.StatusCode);
            var infoJson = JsonNode.Parse(await infoResp.Content.ReadAsStringAsync())!.AsObject();
            Assert.Equal(profile.Kind, infoJson["kind"]?.GetValue<string>());
            Assert.Equal(profile.ProductName, infoJson["productName"]?.GetValue<string>());
            Assert.Equal(profile.McpRoute, infoJson["mcpEndpoint"]?.GetValue<string>());
            Assert.Equal(profile.DefaultPort, infoJson["defaultPort"]?.GetValue<int>());

            // 2. Own product routes work, other products' routes return 404
            var probeRoutes = new Dictionary<string, string[]>
            {
                ["excel"] = ["/api/excel/snapshot?documentId=missing-doc", "/api/excel/download?documentId=missing-doc"],
                ["word"] = ["/api/word/projection"],
                ["pdf"] = ["/api/pdf/structure", "/api/pdf/forms"],
                ["ppt"] = ["/api/ppt/projection", "/api/ppt/audit"]
            };

            foreach (var (routeKind, routes) in probeRoutes)
            {
                foreach (var route in routes)
                {
                    var resp = await http.GetAsync(route);
                    var body = await resp.Content.ReadAsStringAsync();

                    if (routeKind == kind)
                    {
                        if (kind == "excel")
                        {
                            // Missing document still proves the Excel endpoint handler ran (not the catch-all 404).
                            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
                            Assert.Contains("missing-doc", body, StringComparison.Ordinal);
                        }
                        else
                        {
                            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                        }
                    }
                    else
                    {
                        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
                        Assert.Contains("not enabled", body, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }

            // 3. Root /mcp and other /mcp/{other} endpoints return 404
            using (var rootMcpResp = await SendMcpRequestAsync(http, "/mcp", "initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-11-25",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "isolation-test", ["version"] = "1.0.0" }
            }))
            {
                Assert.Equal(HttpStatusCode.NotFound, rootMcpResp.StatusCode);
            }

            foreach (var other in ProductHostProfile.All.Where(p => p.Kind != kind))
            {
                using var otherMcpResp = await SendMcpRequestAsync(http, other.McpRoute, "initialize", new JsonObject
                {
                    ["protocolVersion"] = "2025-11-25",
                    ["capabilities"] = new JsonObject(),
                    ["clientInfo"] = new JsonObject { ["name"] = "isolation-test", ["version"] = "1.0.0" }
                });
                Assert.Equal(HttpStatusCode.NotFound, otherMcpResp.StatusCode);
            }

            // 4. Own /mcp/{kind} works and exposes ONLY own product + shared + skill tools (even with override header)
            using var initResp = await SendMcpRequestAsync(http, profile.McpRoute, "initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-11-25",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "isolation-test", ["version"] = "1.0.0" }
            });
            Assert.Equal(HttpStatusCode.OK, initResp.StatusCode);
            var sessionId = initResp.Headers.TryGetValues("Mcp-Session-Id", out var sids)
                ? sids.FirstOrDefault()
                : null;

            using var listResp = await SendMcpRequestAsync(
                http,
                profile.McpRoute,
                "tools/list",
                new JsonObject(),
                sessionId,
                extraHeaders: new Dictionary<string, string> { ["X-Studio-Document-Kinds"] = "excel,word,pdf,ppt" });
            Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);

            var listPayload = ParseMcpJsonPayload(await listResp.Content.ReadAsStringAsync());
            var toolNames = listPayload["result"]!["tools"]!.AsArray()
                .Select(t => t!["name"]!.GetValue<string>())
                .ToList();

            var expectedTools = McpToolRegistry.GetToolsForKinds([kind])
                .Select(t => t!["name"]!.GetValue<string>())
                .ToHashSet(StringComparer.Ordinal);

            Assert.Equal(expectedTools.Count, toolNames.Count);
            Assert.All(toolNames, name => Assert.Contains(name, expectedTools));
            Assert.Contains(toolNames, n => n.StartsWith($"{kind}_", StringComparison.Ordinal));

            var foreignPrefixes = new[] { "excel_", "word_", "pdf_", "ppt_" }
                .Where(p => !p.Equals($"{kind}_", StringComparison.Ordinal))
                .ToArray();
            Assert.DoesNotContain(toolNames, n => foreignPrefixes.Any(p => n.StartsWith(p, StringComparison.Ordinal)));

            // 5. Calling a foreign product tool on /mcp/{kind} is rejected
            var foreignTool = kind == "excel" ? "word_inspect_outline" : "excel_inspect_workbook";
            using var callResp = await SendMcpRequestAsync(
                http,
                profile.McpRoute,
                "tools/call",
                new JsonObject
                {
                    ["name"] = foreignTool,
                    ["arguments"] = new JsonObject
                    {
                        ["workspace_id"] = profile.DefaultWorkspaceId,
                        ["branch_id"] = "main",
                        ["document_id"] = profile.DefaultDocumentId
                    }
                },
                sessionId);
            Assert.Equal(HttpStatusCode.OK, callResp.StatusCode);
            var callPayload = ParseMcpJsonPayload(await callResp.Content.ReadAsStringAsync());
            Assert.True(callPayload["result"]?["isError"]?.GetValue<bool>() == true);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory]
    [MemberData(nameof(ProductKinds))]
    public async Task ProductHost_Executable_SupportsScopedStdioMode(string kind)
    {
        var profile = GetProfile(kind);
        using var tempDir = new TempDir();

        await using var app = ProductHostApplication.CreateWebApplication(
            profile,
            ["--urls", "http://127.0.0.1:0"],
            builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Studio:DataDir"] = tempDir.Path
                });
            });

        await ProductHostApplication.InitializeAsync(app);
        await app.StartAsync();

        Process? stdioProc = null;
        try
        {
            var baseUrl = ResolveListeningAddress(app);
            var productDll = ResolveProductDllPath(profile.ProductName);
            Assert.True(File.Exists(productDll), $"Built product host DLL not found at '{productDll}'.");

            var psi = new ProcessStartInfo("dotnet", $"\"{productDll}\" --stdio --endpoint \"{baseUrl}\"")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            stdioProc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {profile.ProductName} --stdio.");

            // 1. ping
            var pingResp = await SendStdioRpcAsync(stdioProc, 1, "ping", new JsonObject());
            Assert.Null(pingResp["error"]);
            Assert.NotNull(pingResp["result"]);

            // 2. server/discover (MCP 2026-07-28 stateless)
            var protocolMeta = new JsonObject
            {
                ["_meta"] = new JsonObject
                {
                    ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                    ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject()
                }
            };
            var discoverResp = await SendStdioRpcAsync(stdioProc, 2, "server/discover", protocolMeta);
            Assert.Null(discoverResp["error"]);
            var serverName = discoverResp["result"]?["_meta"]?["io.modelcontextprotocol/serverInfo"]?["name"]?.GetValue<string>();
            Assert.Equal(profile.ServiceName, serverName);

            // 3. tools/list scoped strictly to this product
            var listResp = await SendStdioRpcAsync(stdioProc, 3, "tools/list", protocolMeta.DeepClone().AsObject());
            Assert.Null(listResp["error"]);
            var toolNames = listResp["result"]!["tools"]!.AsArray()
                .Select(t => t!["name"]!.GetValue<string>())
                .ToList();

            var expectedTools = McpToolRegistry.GetToolsForKinds([kind])
                .Select(t => t!["name"]!.GetValue<string>())
                .ToHashSet(StringComparer.Ordinal);

            Assert.Equal(expectedTools.Count, toolNames.Count);
            Assert.All(toolNames, name => Assert.Contains(name, expectedTools));
            Assert.Contains(toolNames, n => n.StartsWith($"{kind}_", StringComparison.Ordinal));
        }
        finally
        {
            if (stdioProc is not null)
            {
                try
                {
                    stdioProc.StandardInput.Close();
                    if (!stdioProc.WaitForExit(2000))
                    {
                        stdioProc.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Best-effort cleanup
                }
                stdioProc.Dispose();
            }

            await app.StopAsync();
        }
    }

    private static string ResolveListeningAddress(WebApplication app)
    {
        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var addr = addresses?.FirstOrDefault();
        Assert.False(string.IsNullOrWhiteSpace(addr), "Expected Kestrel server to bind a listening address.");
        return addr!;
    }

    private static string ResolveProductDllPath(string productName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = dir.Parent?.Name ?? "Debug";
        var current = dir;
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "OfficeAgentStudio.sln")))
        {
            current = current.Parent;
        }
        Assert.NotNull(current);

        var candidate = Path.Combine(
            current!.FullName,
            "src",
            "Products",
            productName,
            "bin",
            configuration,
            "net10.0",
            $"{productName}.dll");
        if (File.Exists(candidate))
        {
            return candidate;
        }

        return Path.Combine(
            current.FullName,
            "src",
            "Products",
            productName,
            "bin",
            "Debug",
            "net10.0",
            $"{productName}.dll");
    }

    private static async Task<HttpResponseMessage> SendMcpRequestAsync(
        HttpClient http,
        string path,
        string method,
        JsonObject parameters,
        string? sessionId = null,
        Dictionary<string, string>? extraHeaders = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Headers.TryAddWithoutValidation("Mcp-Method", method);
        req.Headers.TryAddWithoutValidation("Mcp-Protocol-Version", "2025-11-25");
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        }
        if (extraHeaders is not null)
        {
            foreach (var (key, value) in extraHeaders)
            {
                req.Headers.TryAddWithoutValidation(key, value);
            }
        }

        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = Random.Shared.Next(1, 100_000),
            ["method"] = method,
            ["params"] = parameters
        };
        req.Content = new StringContent(envelope.ToJsonString(), Encoding.UTF8, "application/json");
        return await http.SendAsync(req);
    }

    private static JsonObject ParseMcpJsonPayload(string rawBody)
    {
        if (rawBody.Contains("data:", StringComparison.Ordinal))
        {
            foreach (var line in rawBody.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("data:", StringComparison.Ordinal))
                {
                    var json = trimmed[5..].Trim();
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        return JsonNode.Parse(json)!.AsObject();
                    }
                }
            }
        }

        return JsonNode.Parse(rawBody)!.AsObject();
    }

    private static async Task<JsonObject> SendStdioRpcAsync(
        Process proc,
        int id,
        string method,
        JsonObject parameters)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters
        };
        await proc.StandardInput.WriteLineAsync(envelope.ToJsonString());
        await proc.StandardInput.FlushAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var line = await proc.StandardOutput.ReadLineAsync(cts.Token);
        Assert.False(string.IsNullOrWhiteSpace(line), $"Expected JSON-RPC response line for '{method}'.");
        return JsonNode.Parse(line!)!.AsObject();
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"oas-product-test-{Guid.NewGuid():N}");

        public TempDir()
        {
            Directory.CreateDirectory(Path);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }
}
