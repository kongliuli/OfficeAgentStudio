using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Studio.Core.Mcp;

public sealed class StdioMcpProxy : IDisposable
{
    private const string ProtocolVersion = "2026-07-28";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly HttpClient _http;
    private readonly Uri _mcpEndpoint;
    private readonly TextWriter _stderr;
    private readonly SemaphoreSlim _stdoutLock = new(1, 1);
    private readonly SemaphoreSlim _concurrencyGate = new(16, 16);
    private volatile string? _sessionId;

    public Uri McpEndpoint => _mcpEndpoint;

    public StdioMcpProxy(string baseUrl, TextWriter? stderr = null, string defaultMcpPath = "/mcp")
    {
        _mcpEndpoint = ResolveMcpEndpointUri(baseUrl, defaultMcpPath);
        _stderr = stderr ?? Console.Error;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public static Uri ResolveMcpEndpointUri(string baseUrl, string defaultMcpPath = "/mcp")
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("Base URL must not be empty.", nameof(baseUrl));
        }

        var normalized = baseUrl.Trim().TrimEnd('/');
        var uri = new Uri(normalized, UriKind.Absolute);
        var path = uri.AbsolutePath.TrimEnd('/');

        if (path.Equals("/mcp", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/mcp/", StringComparison.OrdinalIgnoreCase))
        {
            return uri;
        }

        var normalizedMcpPath = string.IsNullOrWhiteSpace(defaultMcpPath)
            ? "/mcp"
            : defaultMcpPath.Trim();
        if (!normalizedMcpPath.StartsWith('/'))
        {
            normalizedMcpPath = "/" + normalizedMcpPath;
        }

        return new Uri($"{normalized}{normalizedMcpPath}", UriKind.Absolute);
    }

    public async Task RunAsync(Stream stdin, Stream stdout, CancellationToken ct)
    {
        using var reader = new StreamReader(stdin, Utf8NoBom, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        await using var writer = new StreamWriter(stdout, Utf8NoBom, leaveOpen: true)
        {
            NewLine = "\n",
            AutoFlush = true
        };

        await _stderr.WriteLineAsync($"[office-agent-studio] stdio proxy ready -> {_mcpEndpoint}");

        var inFlight = new List<Task>();

        while (!ct.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            await _concurrencyGate.WaitAsync(ct);
            var capturedLine = line;
            var task = Task.Run(async () =>
            {
                try
                {
                    await ProcessLineAsync(capturedLine, writer, ct);
                }
                finally
                {
                    _concurrencyGate.Release();
                }
            }, ct);
            inFlight.Add(task);
            inFlight.RemoveAll(t => t.IsCompleted);
        }

        if (inFlight.Count > 0)
        {
            await Task.WhenAll(inFlight);
        }
    }

    private async Task ProcessLineAsync(string rawLine, StreamWriter writer, CancellationToken ct)
    {
        JsonNode? requestNode;
        try
        {
            requestNode = JsonNode.Parse(rawLine);
        }
        catch (JsonException ex)
        {
            await WriteJsonRpcErrorAsync(writer, id: null, -32700, $"Parse error: {ex.Message}", ct);
            return;
        }

        if (requestNode is not JsonObject reqObj)
        {
            await WriteJsonRpcErrorAsync(writer, id: null, -32600, "Invalid Request: expected JSON object.", ct);
            return;
        }

        var hasId = reqObj.TryGetPropertyValue("id", out var idNode);
        string? method;
        JsonNode paramsNode;
        string? toolName;
        try
        {
            method = reqObj["method"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(method))
            {
                if (hasId)
                {
                    await WriteJsonRpcErrorAsync(writer, idNode, -32600, "Invalid Request: missing method.", ct);
                }
                return;
            }

            if (!hasId) return;

            if (method == "ping")
            {
                await WriteJsonRpcResultAsync(writer, idNode, new JsonObject(), ct);
                return;
            }

            paramsNode = reqObj["params"] ?? new JsonObject();
            toolName = method == "tools/call"
                ? paramsNode["name"]?.GetValue<string>()
                : null;
        }
        catch (InvalidOperationException ex)
        {
            if (hasId)
            {
                await WriteJsonRpcErrorAsync(writer, idNode, -32600, $"Invalid Request: {ex.Message}", ct);
            }
            return;
        }

        try
        {
            using var httpReq = new HttpRequestMessage(HttpMethod.Post, _mcpEndpoint);
            httpReq.Headers.TryAddWithoutValidation("Mcp-Protocol-Version", ProtocolVersion);
            // Preserve the legacy method discriminator expected by the local HTTP bridge.
            // Streamable HTTP clients still receive the full JSON-RPC envelope below.
            httpReq.Headers.TryAddWithoutValidation("Mcp-Method", method);

            var currentSession = _sessionId;
            if (!string.IsNullOrWhiteSpace(currentSession))
            {
                httpReq.Headers.TryAddWithoutValidation("Mcp-Session-Id", currentSession);
            }

            if (paramsNode["_meta"] is JsonObject metaObj)
            {
                if (metaObj["traceparent"]?.GetValue<string>() is { Length: > 0 } tp)
                {
                    httpReq.Headers.TryAddWithoutValidation("traceparent", tp);
                }
                if (metaObj["tracestate"]?.GetValue<string>() is { Length: > 0 } ts)
                {
                    httpReq.Headers.TryAddWithoutValidation("tracestate", ts);
                }
                if (metaObj["approval_id"]?.GetValue<string>() is { Length: > 0 } metaApprovalId)
                {
                    httpReq.Headers.TryAddWithoutValidation("Mcp-Approval-Id", metaApprovalId);
                }
            }

            if (!httpReq.Headers.Contains("Mcp-Approval-Id") &&
                paramsNode["arguments"] is JsonObject argObj &&
                argObj["approval_id"]?.GetValue<string>() is { Length: > 0 } argApprovalId)
            {
                httpReq.Headers.TryAddWithoutValidation("Mcp-Approval-Id", argApprovalId);
            }

            // Standard MCP Streamable HTTP: forward full JSON-RPC 2.0 request envelope
            httpReq.Content = new StringContent(reqObj.ToJsonString(), Utf8NoBom, "application/json");
            httpReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            httpReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            using var httpResp = await _http.SendAsync(httpReq, ct);
            if (httpResp.Headers.TryGetValues("Mcp-Session-Id", out var sessionVals))
            {
                var sid = sessionVals.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(sid)) _sessionId = sid;
            }

            var body = await httpResp.Content.ReadAsStringAsync(ct);

            if (!httpResp.IsSuccessStatusCode)
            {
                await WriteJsonRpcErrorAsync(
                    writer,
                    idNode,
                    -32002,
                    $"Studio.Host returned HTTP {(int)httpResp.StatusCode}: {body}",
                    ct);
                return;
            }

            var mediaType = httpResp.Content.Headers.ContentType?.MediaType;
            if (string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                var ssePayloads = ExtractSseJsonPayloads(body);
                if (ssePayloads.Count == 0)
                {
                    await WriteJsonRpcResultAsync(writer, idNode, new JsonObject(), ct);
                    return;
                }
                foreach (var payload in ssePayloads)
                {
                    await WriteLineAtomicAsync(writer, payload, ct);
                }
                return;
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                await WriteJsonRpcResultAsync(writer, idNode, new JsonObject(), ct);
                return;
            }

            var parsedResp = JsonNode.Parse(body);
            if (parsedResp is JsonObject respObj && respObj.ContainsKey("jsonrpc"))
            {
                await WriteLineAtomicAsync(writer, respObj.ToJsonString(), ct);
            }
            else
            {
                await WriteJsonRpcResultAsync(writer, idNode, parsedResp, ct);
            }
        }
        catch (HttpRequestException ex)
        {
            await WriteJsonRpcErrorAsync(
                writer,
                idNode,
                -32001,
                $"Cannot reach running Studio.Host at {_mcpEndpoint}. Start Studio.Host and open the browser canvas first. ({ex.Message})",
                ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            await WriteJsonRpcErrorAsync(writer, idNode, -32003, "Studio.Host canvas request timed out.", ct);
        }
        catch (Exception ex)
        {
            await _stderr.WriteLineAsync($"[office-agent-studio] proxy error: {ex}");
            await WriteJsonRpcErrorAsync(writer, idNode, -32603, ex.Message, ct);
        }
    }

    private async Task WriteJsonRpcResultAsync(StreamWriter writer, JsonNode? id, JsonNode? result, CancellationToken ct)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["result"] = result?.DeepClone() ?? new JsonObject()
        };

        await WriteLineAtomicAsync(writer, envelope.ToJsonString(), ct);
    }

    private async Task WriteJsonRpcErrorAsync(StreamWriter writer, JsonNode? id, int code, string message, CancellationToken ct)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };

        await WriteLineAtomicAsync(writer, envelope.ToJsonString(), ct);
    }

    private async Task WriteLineAtomicAsync(StreamWriter writer, string jsonLine, CancellationToken ct)
    {
        await _stdoutLock.WaitAsync(ct);
        try
        {
            await writer.WriteLineAsync(jsonLine.AsMemory(), ct);
        }
        finally
        {
            _stdoutLock.Release();
        }
    }

    private static List<string> ExtractSseJsonPayloads(string sseBody)
    {
        var results = new List<string>();
        var sb = new StringBuilder();
        using var sr = new StringReader(sseBody);
        string? line;
        while ((line = sr.ReadLine()) is not null)
        {
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                var data = line.Length > 5 && line[5] == ' ' ? line[6..] : line[5..];
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(data);
            }
            else if (string.IsNullOrWhiteSpace(line) && sb.Length > 0)
            {
                results.Add(sb.ToString().Trim());
                sb.Clear();
            }
        }
        if (sb.Length > 0)
        {
            results.Add(sb.ToString().Trim());
        }
        return results;
    }

    public void Dispose()
    {
        _http.Dispose();
        _stdoutLock.Dispose();
        _concurrencyGate.Dispose();
    }
}
