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
        return app;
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
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
            {
                await Results.BadRequest(new { error = ex.Message }).ExecuteAsync(httpContext);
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
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
        {
            if (!ct.IsCancellationRequested)
            {
                await WriteEventAsync(ChatStreamEvent.Error(ex.Message));
            }
        }
    }
}
