using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Studio.Core.Agent;
using Studio.Core.Endpoints;
using Studio.Core.Mcp;
using Xunit;

namespace Studio.Host.Tests;

public sealed class LlmDiagnosticsAndResilienceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "oas-llm-diag-tests",
        Guid.NewGuid().ToString("N"));

    private const string TinyPngDataUrl =
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

    public LlmDiagnosticsAndResilienceTests()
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
            // ignore temp cleanup errors
        }
    }

    [Fact]
    public void SecretSanitizer_RedactsApiKeysBearerTokensAndUrlCredentials()
    {
        var raw = "Error calling https://user:secretpass@api.openai.com/v1/chat?api_key=sk-1234567890abcdef with Bearer sk-proj-ABCDEF1234567890";
        var sanitized = LlmSecretSanitizer.RedactSecrets(raw, "sk-1234567890abcdef");

        Assert.DoesNotContain("sk-1234567890abcdef", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-proj-ABCDEF1234567890", sanitized, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", sanitized, StringComparison.Ordinal);

        var urlSummary = LlmSecretSanitizer.SanitizeBaseUrlSummary("https://admin:topsecret@api.openai.com:443/v1?token=abc");
        Assert.Equal("https://api.openai.com/v1", urlSummary);
        Assert.DoesNotContain("topsecret", urlSummary!, StringComparison.Ordinal);
        Assert.DoesNotContain("token", urlSummary!, StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnosticsService_GetStatus_ReportsUnconfiguredAndConfiguredWithoutLeakingSecrets()
    {
        var env = new Dictionary<string, string?>();
        var svc = new LlmDiagnosticsService(
            new LlmResilienceOptions { MaxRetries = 2, BaseBackoffMs = 10 },
            k => env.TryGetValue(k, out var v) ? v : null);

        var unconfigured = svc.GetStatus();
        Assert.False(unconfigured.Chat.Configured);
        Assert.False(unconfigured.Chat.HasApiKey);
        Assert.False(unconfigured.Vision.Configured);
        Assert.False(string.IsNullOrWhiteSpace(unconfigured.Chat.DegradedReasonZh));
        Assert.False(string.IsNullOrWhiteSpace(unconfigured.Chat.DegradedReasonEn));

        const string secret = "sk-super-secret-key-9876543210";
        env["OPENAI_API_KEY"] = secret;
        env["OPENAI_BASE_URL"] = "https://api.openai.com/v1";
        env["OPENAI_MODEL"] = "gpt-4o-mini";

        var configured = svc.GetStatus();
        var serialized = JsonSerializer.Serialize(configured);
        Assert.True(configured.Chat.Configured);
        Assert.True(configured.Chat.HasApiKey);
        Assert.Equal("gpt-4o-mini", configured.Chat.Model);
        Assert.True(configured.Vision.Configured);
        Assert.True(configured.Vision.SupportsVision);
        Assert.DoesNotContain(secret, serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiagnosticsEndpoints_StatusAndProbe_VerifyReachabilityAuthErrorAndZeroKeyLeakage()
    {
        var failAuth = false;
        await using var mockLlm = await StartMockServerAsync(app =>
        {
            app.MapGet("/v1/models", (HttpContext ctx) =>
            {
                if (failAuth)
                {
                    return Results.Json(
                        new { error = new { message = "Invalid key sk-leak-check-77777777" } },
                        statusCode: 401);
                }
                return Results.Ok(new { data = new[] { new { id = "gpt-4o-mini" } } });
            });
        });

        await using var studioApp = await StartStudioCoreAppAsync(Path.Combine(_tempRoot, "diag-ep"));
        using var client = new HttpClient { BaseAddress = new Uri(studioApp.BaseUrl) };

        var statusResp = await client.GetAsync("/api/llm/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        var statusNode = JsonNode.Parse(await statusResp.Content.ReadAsStringAsync())!;
        Assert.NotNull(statusNode["chat"]);
        Assert.NotNull(statusNode["vision"]);
        Assert.NotNull(statusNode["resilience"]);

        const string secretKey = "sk-leak-check-77777777";
        var probeOkResp = await client.PostAsJsonAsync("/api/llm/probe", new LlmProbeRequest(
            BaseUrl: $"{mockLlm.BaseUrl}/v1",
            ApiKey: secretKey,
            Model: "gpt-4o-mini",
            CheckVision: true));
        Assert.Equal(HttpStatusCode.OK, probeOkResp.StatusCode);
        var probeOkText = await probeOkResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secretKey, probeOkText, StringComparison.Ordinal);
        var probeOkNode = JsonNode.Parse(probeOkText)!;
        Assert.True(probeOkNode["probe"]!["reachable"]!.GetValue<bool>());
        Assert.True(probeOkNode["probe"]!["attempted"]!.GetValue<bool>());

        failAuth = true;
        var probeFailResp = await client.PostAsJsonAsync("/api/llm/probe", new LlmProbeRequest(
            BaseUrl: $"{mockLlm.BaseUrl}/v1",
            ApiKey: secretKey,
            Model: "gpt-4o-mini"));
        var probeFailText = await probeFailResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secretKey, probeFailText, StringComparison.Ordinal);
        var probeFailNode = JsonNode.Parse(probeFailText)!;
        Assert.False(probeFailNode["probe"]!["reachable"]!.GetValue<bool>());
        Assert.Equal("auth_failed", probeFailNode["probe"]!["errorCode"]!.GetValue<string>());
    }

    [Fact]
    public async Task ChatAndVisionEndpoints_RetryTransient429AndDegradeGracefullyOnVisionUnsupported()
    {
        var chatAttempts = 0;
        var rejectVision = false;

        await using var mockLlm = await StartMockServerAsync(app =>
        {
            app.MapPost("/v1/chat/completions", async (HttpContext ctx) =>
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
                var root = doc.RootElement;
                var isVision = root.TryGetProperty("messages", out var msgs)
                    && msgs.EnumerateArray().Any(m => m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array);

                if (isVision)
                {
                    if (rejectVision)
                    {
                        ctx.Response.StatusCode = 400;
                        await ctx.Response.WriteAsJsonAsync(new
                        {
                            error = new { message = "Model does not support image_url multimodal input" }
                        });
                        return;
                    }

                    await ctx.Response.WriteAsJsonAsync(new
                    {
                        choices = new[] { new { message = new { role = "assistant", content = "Vision inspected OK." } } }
                    });
                    return;
                }

                var attempt = Interlocked.Increment(ref chatAttempts);
                if (attempt == 1)
                {
                    ctx.Response.StatusCode = 429;
                    ctx.Response.Headers["Retry-After"] = "0";
                    await ctx.Response.WriteAsJsonAsync(new { error = new { message = "Rate limited" } });
                    return;
                }

                ctx.Response.StatusCode = 200;
                ctx.Response.Headers["Content-Type"] = "text/event-stream; charset=utf-8";
                await ctx.Response.WriteAsync("""data: {"choices":[{"delta":{"content":"Recovered after 429"}}]}""" + "\n\n");
                await ctx.Response.WriteAsync("data: [DONE]\n\n");
            });
        });

        await using var studioApp = await StartStudioCoreAppAsync(Path.Combine(_tempRoot, "retry-ep"));
        using var client = new HttpClient { BaseAddress = new Uri(studioApp.BaseUrl) };

        using var chatReq = new HttpRequestMessage(HttpMethod.Post, "/api/chat");
        chatReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        chatReq.Content = JsonContent.Create(new ChatRequest(
            WorkspaceId: "ws-retry",
            BranchId: "main",
            DocumentId: "doc-retry",
            ActiveKinds: null,
            Messages: [new ChatMessageDto("user", "Hello")],
            ModelConfig: new ChatModelConfig($"{mockLlm.BaseUrl}/v1", "sk-retry-test-key-1234", "gpt-4o-mini"),
            Locale: "en-US",
            Stream: true));

        using var chatResp = await client.SendAsync(chatReq, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, chatResp.StatusCode);
        var sseText = await chatResp.Content.ReadAsStringAsync();
        Assert.Contains("Recovered after 429", sseText, StringComparison.Ordinal);
        Assert.Equal(2, chatAttempts);

        // Vision success
        var visOkResp = await client.PostAsJsonAsync("/api/llm/vision", new VisionAnalysisRequest(
            Prompt: "Check image",
            ImageDataUrl: TinyPngDataUrl,
            ModelConfig: new ChatModelConfig($"{mockLlm.BaseUrl}/v1", "sk-retry-test-key-1234", "gpt-4o-mini"),
            Locale: "en-US"));
        Assert.Equal(HttpStatusCode.OK, visOkResp.StatusCode);
        var visOkNode = JsonNode.Parse(await visOkResp.Content.ReadAsStringAsync())!;
        Assert.False(visOkNode["degraded"]!.GetValue<bool>());
        Assert.Contains("Vision inspected OK", visOkNode["reply"]!.GetValue<string>(), StringComparison.Ordinal);

        // Vision graceful degradation
        rejectVision = true;
        var visDegResp = await client.PostAsJsonAsync("/api/llm/vision", new VisionAnalysisRequest(
            Prompt: "Check image",
            ImageDataUrl: TinyPngDataUrl,
            ModelConfig: new ChatModelConfig($"{mockLlm.BaseUrl}/v1", "sk-retry-test-key-1234", "gpt-4o-mini"),
            Locale: "zh-CN"));
        var visDegNode = JsonNode.Parse(await visDegResp.Content.ReadAsStringAsync())!;
        Assert.True(visDegNode["degraded"]!.GetValue<bool>());
        Assert.Equal("vision_unsupported", visDegNode["errorCode"]!.GetValue<string>());
    }

    private static async Task<RunningTestServer> StartMockServerAsync(Action<WebApplication> configure)
    {
        var builder = WebApplication.CreateBuilder(["--urls", "http://127.0.0.1:0"]);
        var app = builder.Build();
        configure(app);
        await app.StartAsync();
        var baseUrl = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        return new RunningTestServer(app, baseUrl);
    }

    private static async Task<RunningTestServer> StartStudioCoreAppAsync(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        var builder = WebApplication.CreateBuilder(["--urls", "http://127.0.0.1:0"]);
        builder.Services.AddSingleton(new LlmResilienceOptions
        {
            MaxRetries = 2,
            BaseBackoffMs = 10,
            MaxBackoffMs = 50,
            TimeoutSeconds = 15,
            ProbeTimeoutSeconds = 10
        });
        builder.Services.AddStudioCore(options =>
        {
            options.DataDir = dataDir;
        });

        var app = builder.Build();
        await app.Services.GetRequiredService<Studio.Core.GitEngine.SqliteHotSnapshotEngine>().InitializeAsync();
        StudioCoreChatEndpoints.MapStudioCoreChatEndpoints(app);
        await app.StartAsync();

        var baseUrl = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        return new RunningTestServer(app, baseUrl);
    }

    private sealed class RunningTestServer(WebApplication app, string baseUrl) : IAsyncDisposable
    {
        public string BaseUrl { get; } = baseUrl;

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
