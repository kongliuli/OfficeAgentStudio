using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Studio.Core.Bridge;

public sealed record CanvasRpcRequest(string RpcId, string Method, JsonElement Params);

public sealed record CanvasRpcResponse(string RpcId, bool Ok, JsonElement? Result, string? Error);

public sealed class CanvasRpcBridge
{
    private const int MaxReceiveMessageBytes = 32 * 1024 * 1024;
    private readonly ConcurrentDictionary<string, WebSocket> _sockets = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<CanvasRpcResponse>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task AttachCanvasAsync(string workspaceId, WebSocket socket, CancellationToken ct)
    {
        _sockets[workspaceId] = socket;
        var buffer = new byte[64 * 1024];

        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return;
                    if (ms.Length + result.Count > MaxReceiveMessageBytes)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Message exceeds 32MB limit", CancellationToken.None);
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var payload = Encoding.UTF8.GetString(ms.ToArray());
                var response = JsonSerializer.Deserialize<CanvasRpcResponse>(payload, JsonOptions);
                if (response is not null && _pending.TryRemove(response.RpcId, out var tcs))
                {
                    tcs.TrySetResult(response);
                }
            }
        }
        finally
        {
            _sockets.TryRemove(new KeyValuePair<string, WebSocket>(workspaceId, socket));
            if (socket.State == WebSocketState.Open)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Detached", CancellationToken.None);
            }
        }
    }

    public async Task<CanvasRpcResponse> InvokeAsync(
        string workspaceId,
        string method,
        JsonElement parameters,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (!_sockets.TryGetValue(workspaceId, out var socket) || socket.State != WebSocketState.Open)
        {
            throw new InvalidOperationException($"No active visual canvas attached for workspace '{workspaceId}'.");
        }

        var rpcId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<CanvasRpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[rpcId] = tcs;

        var requestBytes = JsonSerializer.SerializeToUtf8Bytes(
            new CanvasRpcRequest(rpcId, method, parameters),
            JsonOptions);

        await _sendLock.WaitAsync(ct);
        try
        {
            await socket.SendAsync(requestBytes, WebSocketMessageType.Text, true, ct);
        }
        catch
        {
            _pending.TryRemove(rpcId, out _);
            throw;
        }
        finally
        {
            _sendLock.Release();
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        using var reg = timeoutCts.Token.Register(() =>
        {
            if (_pending.TryRemove(rpcId, out var pendingTcs))
            {
                pendingTcs.TrySetCanceled(timeoutCts.Token);
            }
        });

        return await tcs.Task;
    }

    public async Task<bool> TryPushEventAsync(
        string workspaceId,
        string method,
        object payload,
        CancellationToken ct = default)
    {
        if (!_sockets.TryGetValue(workspaceId, out var socket) || socket.State != WebSocketState.Open)
        {
            return false;
        }

        var paramsElement = JsonSerializer.SerializeToElement(payload, JsonOptions);
        var frameBytes = JsonSerializer.SerializeToUtf8Bytes(
            new CanvasRpcRequest(string.Empty, method, paramsElement),
            JsonOptions);

        await _sendLock.WaitAsync(ct);
        try
        {
            if (socket.State != WebSocketState.Open) return false;
            await socket.SendAsync(frameBytes, WebSocketMessageType.Text, true, ct);
            return true;
        }
        finally
        {
            _sendLock.Release();
        }
    }
}
