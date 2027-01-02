using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Studio.Core.Agent;
using Studio.Core.Endpoints;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Xunit;

namespace Studio.Host.Tests;

public sealed class StudioCoreSseChatTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "oas-sse-chat-tests",
        Guid.NewGuid().ToString("N"));

    public StudioCoreSseChatTests()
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
            // ignore cleanup errors on temp files
        }
    }

    [Fact]
    public async Task ChatEndpoint_SseStream_PushesThinkingToolCanvasMotionTextDeltaAndDone()
    {
        var mockRound = 0;
        await using var mockLlm = await StartMockServerAsync(app =>
        {
            app.MapPost("/v1/chat/completions", async (HttpContext ctx) =>
            {
                var round = Interlocked.Increment(ref mockRound);
                ctx.Response.StatusCode = 200;
                ctx.Response.Headers["Content-Type"] = "text/event-stream; charset=utf-8";

                if (round == 1)
                {
                    var tcChunk1 = """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"demo_apply","arguments":"{\"range_a1\":\"B2:D4\","}}]}}]}""";
                    var tcChunk2 = """{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"commit_message\":\"Update B2:D4 totals\"}"}}]}}]}""";
                    await ctx.Response.WriteAsync($"data: {tcChunk1}\n\n");
                    await ctx.Response.Body.FlushAsync();
                    await ctx.Response.WriteAsync($"data: {tcChunk2}\n\n");
                    await ctx.Response.Body.FlushAsync();
                    await ctx.Response.WriteAsync("data: [DONE]\n\n");
                    await ctx.Response.Body.FlushAsync();
                    return;
                }

                await ctx.Response.WriteAsync("""data: {"choices":[{"delta":{"content":"Hello "}}]}""" + "\n\n");
                await ctx.Response.Body.FlushAsync();
                await ctx.Response.WriteAsync("""data: {"choices":[{"delta":{"content":"SSE world!"}}]}""" + "\n\n");
                await ctx.Response.Body.FlushAsync();
                await ctx.Response.WriteAsync("data: [DONE]\n\n");
                await ctx.Response.Body.FlushAsync();
            });
        });

        await using var studioApp = await StartStudioCoreAppAsync(
            Path.Combine(_tempRoot, "sse-main"),
            services => services.AddMcpToolModule<FakeMotionMcpToolModule>());

        using var client = new HttpClient { BaseAddress = new Uri(studioApp.BaseUrl) };
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/chat");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Content = JsonContent.Create(new ChatRequest(
            WorkspaceId: "ws-sse",
            BranchId: "main",
            DocumentId: "doc-sse",
            ActiveKinds: ["demo"],
            Messages: [new ChatMessageDto("user", "Update totals in B2:D4")],
            ModelConfig: new ChatModelConfig($"{mockLlm.BaseUrl}/v1", "test-key", "mock-gpt"),
            Locale: "en-US",
            Stream: true));

        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("text/event-stream", resp.Content.Headers.ContentType?.MediaType);

        var rawSse = await resp.Content.ReadAsStringAsync();
        var events = ParseSseEvents(rawSse);

        Assert.Contains(events, e => e.EventName == "thinking" && e.Payload["round"]?.GetValue<int>() == 1);
        Assert.Contains(events, e =>
            e.EventName == "tool_start" &&
            e.Payload["toolName"]?.GetValue<string>() == "demo_apply" &&
            e.Payload["argsSummary"]?.GetValue<string>()?.Contains("B2:D4", StringComparison.Ordinal) == true);
        Assert.Contains(events, e =>
            e.EventName == "canvas_motion" &&
            e.Payload["status"]?.GetValue<string>() == "running" &&
            e.Payload["targetAnchor"]?.GetValue<string>() == "B2:D4");
        Assert.Contains(events, e =>
            e.EventName == "tool_complete" &&
            e.Payload["toolName"]?.GetValue<string>() == "demo_apply" &&
            e.Payload["status"]?.GetValue<string>() == "done");
        Assert.Contains(events, e =>
            e.EventName == "canvas_motion" &&
            e.Payload["status"]?.GetValue<string>() == "done" &&
            e.Payload["snapshotJson"]?.GetValue<string>()?.Contains("B2:D4", StringComparison.Ordinal) == true);

        var textDeltas = events
            .Where(e => e.EventName == "text_delta")
            .Select(e => e.Payload["delta"]?.GetValue<string>() ?? string.Empty)
            .ToList();
        Assert.Equal("Hello SSE world!", string.Concat(textDeltas));

        var doneEvt = Assert.Single(events, e => e.EventName == "done");
        Assert.Equal("Hello SSE world!", doneEvt.Payload["reply"]?.GetValue<string>());
        Assert.Single(doneEvt.Payload["steps"]!.AsArray());
        Assert.False(string.IsNullOrWhiteSpace(doneEvt.Payload["finalCommitId"]?.GetValue<string>()));
    }

    [Fact]
    public async Task ChatEndpoint_NonStreamingJsonMode_RemainsFullyCompatible()
    {
        await using var mockLlm = await StartMockServerAsync(app =>
        {
            app.MapPost("/v1/chat/completions", () => Results.Ok(new
            {
                choices = new[]
                {
                    new
                    {
                        message = new
                        {
                            role = "assistant",
                            content = "Classic JSON reply"
                        }
                    }
                }
            }));
        });

        await using var studioApp = await StartStudioCoreAppAsync(Path.Combine(_tempRoot, "json-compat"));

        using var client = new HttpClient { BaseAddress = new Uri(studioApp.BaseUrl) };
        using var resp = await client.PostAsJsonAsync("/api/chat", new ChatRequest(
            WorkspaceId: "ws-json",
            BranchId: "main",
            DocumentId: "doc-json",
            ActiveKinds: ["excel"],
            Messages: [new ChatMessageDto("user", "Say hello")],
            ModelConfig: new ChatModelConfig($"{mockLlm.BaseUrl}/v1", "test-key", "mock-gpt"),
            Locale: "en-US",
            Stream: false));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("application/json", resp.Content.Headers.ContentType?.MediaType);

        var payload = await resp.Content.ReadFromJsonAsync<ChatResponse>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(payload);
        Assert.Equal("Classic JSON reply", payload.Reply);
        Assert.Empty(payload.Steps);
    }

    [Fact]
    public async Task ChatEndpoint_SseErrorAndApprovalRequired_AreEmittedProperly()
    {
        await using var mockLlm = await StartMockServerAsync(app =>
        {
            app.MapPost("/v1/chat/completions", () => Results.Ok(new
            {
                choices = new[]
                {
                    new
                    {
                        message = new
                        {
                            role = "assistant",
                            content = (string?)null,
                            tool_calls = new[]
                            {
                                new
                                {
                                    id = "call_danger",
                                    type = "function",
                                    function = new
                                    {
                                        name = "demo_destructive",
                                        arguments = """{"target":"Sheet1"}"""
                                    }
                                }
                            }
                        }
                    }
                }
            }));
        });

        await using var studioApp = await StartStudioCoreAppAsync(
            Path.Combine(_tempRoot, "sse-err-approval"),
            services => services.AddMcpToolModule<FakeApprovalMcpToolModule>());

        using var client = new HttpClient { BaseAddress = new Uri(studioApp.BaseUrl) };

        // 1. Missing ModelConfig over SSE emits structured error event
        using var errResp = await client.PostAsJsonAsync("/api/chat?stream=true", new ChatRequest(
            WorkspaceId: "ws-err",
            BranchId: "main",
            DocumentId: "doc-err",
            ActiveKinds: ["demo"],
            Messages: [new ChatMessageDto("user", "test")],
            ModelConfig: new ChatModelConfig("", null, "")));

        Assert.Equal(HttpStatusCode.OK, errResp.StatusCode);
        Assert.Equal("text/event-stream", errResp.Content.Headers.ContentType?.MediaType);
        var errEvents = ParseSseEvents(await errResp.Content.ReadAsStringAsync());
        Assert.Contains(errEvents, e => e.EventName == "error" && !string.IsNullOrWhiteSpace(e.Payload["message"]?.GetValue<string>()));

        // 2. Destructive tool triggers SEP-2322 approval_required over SSE
        using var apprResp = await client.PostAsJsonAsync("/api/chat", new ChatRequest(
            WorkspaceId: "ws-appr",
            BranchId: "main",
            DocumentId: "doc-appr",
            ActiveKinds: ["demo"],
            Messages: [new ChatMessageDto("user", "delete sheet")],
            ModelConfig: new ChatModelConfig($"{mockLlm.BaseUrl}/v1", "test-key", "mock-gpt"),
            Locale: "en-US",
            Stream: true));

        Assert.Equal(HttpStatusCode.OK, apprResp.StatusCode);
        var apprEvents = ParseSseEvents(await apprResp.Content.ReadAsStringAsync());
        var apprEvt = Assert.Single(apprEvents, e => e.EventName == "approval_required");
        Assert.Equal("demo_destructive", apprEvt.Payload["pendingApproval"]?["toolName"]?.GetValue<string>());
        Assert.Contains(apprEvents, e => e.EventName == "done");
    }

    [Fact]
    public async Task ChatEndpoint_SseCancellation_AbortsCleanly()
    {
        var upstreamStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var mockLlm = await StartMockServerAsync(app =>
        {
            app.MapPost("/v1/chat/completions", async (HttpContext ctx) =>
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.Headers["Content-Type"] = "text/event-stream; charset=utf-8";
                await ctx.Response.WriteAsync("""data: {"choices":[{"delta":{"content":"chunk1"}}]}""" + "\n\n");
                await ctx.Response.Body.FlushAsync();
                upstreamStarted.TrySetResult();
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), ctx.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                    // expected on client disconnect
                }
            });
        });

        await using var studioApp = await StartStudioCoreAppAsync(Path.Combine(_tempRoot, "sse-cancel"));
        using var client = new HttpClient { BaseAddress = new Uri(studioApp.BaseUrl) };
        using var cts = new CancellationTokenSource();

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/chat?stream=true");
        req.Content = JsonContent.Create(new ChatRequest(
            WorkspaceId: "ws-cancel",
            BranchId: "main",
            DocumentId: "doc-cancel",
            ActiveKinds: ["excel"],
            Messages: [new ChatMessageDto("user", "stream slowly")],
            ModelConfig: new ChatModelConfig($"{mockLlm.BaseUrl}/v1", "test-key", "mock-gpt"),
            Stream: true));

        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal("text/event-stream", resp.Content.Headers.ContentType?.MediaType);

        await upstreamStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            _ = await resp.Content.ReadAsStringAsync(cts.Token);
        });
    }

    private static List<(string EventName, JsonObject Payload)> ParseSseEvents(string rawSse)
    {
        var results = new List<(string, JsonObject)>();
        var normalized = rawSse.Replace("\r\n", "\n", StringComparison.Ordinal);
        foreach (var block in normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var eventName = string.Empty;
            var dataLines = new List<string>();
            foreach (var line in block.Split('\n'))
            {
                if (line.StartsWith("event:", StringComparison.Ordinal))
                {
                    eventName = line["event:".Length..].Trim();
                }
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    dataLines.Add(line["data:".Length..].TrimStart());
                }
            }

            if (dataLines.Count > 0)
            {
                var node = JsonNode.Parse(string.Join("\n", dataLines))?.AsObject();
                if (node is not null)
                {
                    results.Add((eventName, node));
                }
            }
        }
        return results;
    }

    private static async Task<RunningTestServer> StartStudioCoreAppAsync(
        string dataDir,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddStudioCore(o =>
        {
            o.DataDir = dataDir;
            o.DefaultWorkspaceId = "ws-test";
            o.DefaultDocumentId = "doc-test";
        });
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        await app.Services.GetRequiredService<SqliteHotSnapshotEngine>().InitializeAsync();
        app.MapStudioCoreChatEndpoints();
        app.MapStudioCoreSkillEndpoints();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new RunningTestServer(app, address);
    }

    private static async Task<RunningTestServer> StartMockServerAsync(Action<WebApplication> mapRoutes)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        mapRoutes(app);
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new RunningTestServer(app, address);
    }

    private sealed class RunningTestServer(WebApplication app, string baseUrl) : IAsyncDisposable
    {
        public string BaseUrl { get; } = baseUrl.TrimEnd('/');
        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private sealed class FakeMotionMcpToolModule : IMcpToolModule
    {
        public string ModuleName => "demo";
        public int Order => 50;
        public string? SuiteKind => "demo";

        public JsonArray GetToolDefinitions() =>
            JsonNode.Parse("""
            [
              {
                "name": "demo_apply",
                "description": "Applies a demo edit",
                "inputSchema": {
                  "type": "object",
                  "properties": {
                    "range_a1": { "type": "string" },
                    "commit_message": { "type": "string" }
                  }
                }
              }
            ]
            """)!.AsArray();

        public bool CanHandle(string toolName) => toolName == "demo_apply";

        public Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
        {
            var range = McpToolResultHelper.GetNullableString(context.Arguments, "range_a1") ?? "A1";
            return Task.FromResult(McpToolResultHelper.OkResult(new
            {
                ok = true,
                range,
                snapshot_json = $$"""{"updatedRange":"{{range}}"}"""
            }));
        }
    }

    private sealed class FakeApprovalMcpToolModule(ApprovalGateService approvals) : IMcpToolModule
    {
        public string ModuleName => "demo-approval";
        public int Order => 51;
        public string? SuiteKind => "demo";

        public JsonArray GetToolDefinitions() =>
            JsonNode.Parse("""
            [
              {
                "name": "demo_destructive",
                "description": "Requires approval",
                "inputSchema": {
                  "type": "object",
                  "properties": { "target": { "type": "string" } }
                }
              }
            ]
            """)!.AsArray();

        public bool CanHandle(string toolName) => toolName == "demo_destructive";

        public Task<CallToolResult> ExecuteAsync(McpToolExecutionContext context, CancellationToken ct)
        {
            var ticket = approvals.CreatePending("ws-appr", "doc-appr", "demo_destructive", "Destructive operation", "Delete Sheet1", context.Arguments.GetRawText());
            return Task.FromResult(McpToolResultHelper.OkResult(new
            {
                status = "input_required",
                approval_id = ticket.ApprovalId,
                reason = ticket.Reason,
                summary = ticket.Summary
            }));
        }
    }
}
