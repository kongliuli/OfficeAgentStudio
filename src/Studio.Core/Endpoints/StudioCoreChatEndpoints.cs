using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Studio.Core.Agent;

namespace Studio.Core.Endpoints;

public static class StudioCoreChatEndpoints
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SseJsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static IEndpointRouteBuilder MapStudioCoreChatEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/api/chat", HandleChatAsync);
        app.MapStudioCoreLlmDiagnosticsEndpoints();
        return app;
    }

    public static IEndpointRouteBuilder MapStudioCoreLlmDiagnosticsEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/api/llm/status", HandleLlmStatusAsync);
        app.MapPost("/api/llm/probe", HandleLlmProbeAsync);
        app.MapPost("/api/llm/vision", HandleLlmVisionAsync);
        return app;
    }

    public static async Task<IResult> HandleLlmStatusAsync(
        HttpContext httpContext,
        LlmDiagnosticsService diagnostics,
        CancellationToken ct)
    {
        var shouldProbe = false;
        if (httpContext.Request.Query.TryGetValue("probe", out var probeVal))
        {
            var raw = probeVal.ToString().Trim();
            shouldProbe = raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1";
        }

        var locale = httpContext.Request.Query["locale"].FirstOrDefault();
        LlmProbeResult? probeResult = null;
        if (shouldProbe)
        {
            probeResult = await diagnostics.ProbeAsync(new LlmProbeRequest(Locale: locale), ct);
        }

        return Results.Ok(diagnostics.GetStatus(probeResult));
    }

    public static async Task<IResult> HandleLlmProbeAsync(
        LlmProbeRequest? req,
        LlmDiagnosticsService diagnostics,
        CancellationToken ct)
    {
        var probe = await diagnostics.ProbeAsync(req, ct);
        var status = diagnostics.GetStatus(probe, req);
        return Results.Ok(status);
    }

    public static async Task<IResult> HandleLlmVisionAsync(
        VisionAnalysisRequest req,
        OpenAiAgentService agentService,
        CancellationToken ct)
    {
        try
        {
            var resp = await agentService.RunVisionAnalysisAsync(req, ct);
            return Results.Ok(resp);
        }
        catch (LlmCallException ex)
        {
            return Results.BadRequest(ex.ToStructuredPayload());
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
        {
            return Results.BadRequest(new
            {
                error = LlmSecretSanitizer.RedactSecrets(ex.Message),
                errorCode = "vision_error",
                degraded = true
            });
        }
    }

    public static bool IsSseRequested(HttpContext httpContext, ChatRequest req)
    {
        if (req.Stream)
        {
            return true;
        }

        if (httpContext.Request.Headers.Accept.Any(h =>
                !string.IsNullOrWhiteSpace(h) &&
                h.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (httpContext.Request.Query.TryGetValue("stream", out var streamQuery))
        {
            var val = streamQuery.ToString().Trim();
            if (val.Equals("true", StringComparison.OrdinalIgnoreCase) || val == "1")
            {
                return true;
            }
        }

        return false;
    }

    public static async Task HandleChatAsync(
        HttpContext httpContext,
        ChatRequest req,
        OpenAiAgentService agentService,
        CancellationToken ct)
    {
        if (!IsSseRequested(httpContext, req))
        {
            try
            {
                var resp = await agentService.RunChatAsync(req, ct);
                await Results.Ok(resp).ExecuteAsync(httpContext);
            }
            catch (LlmCallException ex)
            {
                await Results.BadRequest(ex.ToStructuredPayload()).ExecuteAsync(httpContext);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
            {
                await Results.BadRequest(new { error = LlmSecretSanitizer.RedactSecrets(ex.Message) }).ExecuteAsync(httpContext);
            }
            return;
        }

        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.Headers["Content-Type"] = "text/event-stream; charset=utf-8";
        response.Headers["Cache-Control"] = "no-cache, no-transform";
        response.Headers["Connection"] = "keep-alive";
        response.Headers["X-Accel-Buffering"] = "no";

        await response.Body.FlushAsync(ct);

        async ValueTask WriteEventAsync(ChatStreamEvent evt)
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            var json = JsonSerializer.Serialize(evt, SseJsonOptions);
            var frame = $"event: {evt.Type}\ndata: {json}\n\n";
            var bytes = Utf8NoBom.GetBytes(frame);
            await response.Body.WriteAsync(bytes, ct);
            await response.Body.FlushAsync(ct);
        }

        try
        {
            await agentService.RunChatStreamAsync(req, WriteEventAsync, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client disconnected or aborted SSE stream cleanly
        }
        catch (LlmCallException ex)
        {
            if (!ct.IsCancellationRequested)
            {
                await WriteEventAsync(ChatStreamEvent.Error(ex.Message, ex.ErrorCode, ex.Retryable, ex.Degraded));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
        {
            if (!ct.IsCancellationRequested)
            {
                await WriteEventAsync(ChatStreamEvent.Error(LlmSecretSanitizer.RedactSecrets(ex.Message)));
            }
        }
    }
}
