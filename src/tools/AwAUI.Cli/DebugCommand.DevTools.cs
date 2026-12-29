using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.AgentDebug;

namespace AwAUI.Cli;

internal static partial class DebugCommand
{
    /// <summary>Upper bound for one protocol reply (screenshots and full trees can be large).</summary>
    const int MaxDevToolsMessage = 32 * 1024 * 1024;

    /// <summary>
    /// One JSON-RPC call over the window's loopback DevTools endpoint (the same protocol the DevTools panel uses),
    /// so agents and scripts get every domain without a second channel. Events received before the reply are ignored.
    /// </summary>
    static async Task CallDevToolsAsync(AgentWindow window, string method, string? parameters, string? target,
        TextWriter output, bool json, CancellationToken token)
    {
        if (window.DevTools is not { } endpoint || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != "ws" || !uri.IsLoopback)
            throw new DebugFailure("devtools_unavailable", "This window does not expose a DevTools endpoint (older runtime or AWAUI_AGENT_DEVTOOLS=0).");
        var result = await InvokeDevToolsEndpointAsync(uri, method, parameters, target, token).ConfigureAwait(false);
        if (json) output.WriteLine(new JsonObject { ["session"] = window.Id, ["method"] = method, ["result"] = result?.DeepClone() }.ToJsonString());
        else output.WriteLine(result?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "null");
    }

    internal static async Task<JsonNode?> InvokeDevToolsEndpointAsync(Uri uri, string method, string? parameters, string? target,
        CancellationToken token)
    {
        var (result, _) = await InvokeDevToolsWithBlobsAsync(uri, method, parameters, target, token).ConfigureAwait(false);
        return result;
    }

    internal static async Task<(JsonNode? Result, List<byte[]> Blobs)> InvokeDevToolsWithBlobsAsync(Uri uri, string method, string? parameters, string? target,
        CancellationToken token, string? pairingToken = null)
    {
        var request = BuildDevToolsRequest(method, parameters, target);
        ClientWebSocket? socket = null;
        try
        {
            // 对瞬态 HTTP 503（上一短连接尚未完成关闭）做短暂重试
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var candidate = new ClientWebSocket();
                try
                {
                    await candidate.ConnectAsync(uri, token).ConfigureAwait(false);
                    socket = candidate;
                    break;
                }
                catch (WebSocketException ex) when (attempt < 3 && ex.Message.Contains("503", StringComparison.Ordinal))
                {
                    candidate.Dispose();
                    await Task.Delay(40 * (attempt + 1), token).ConfigureAwait(false);
                }
                catch
                {
                    candidate.Dispose();
                    throw;
                }
            }
            using var ownedSocket = socket!;
            if (!string.IsNullOrEmpty(pairingToken) && !string.Equals(method, "App.hello", StringComparison.Ordinal))
            {
                var hello = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = -1,
                    ["method"] = "App.hello",
                    ["params"] = new JsonObject { ["client"] = "awaui.cli", ["protocolVersion"] = "1.0", ["token"] = pairingToken },
                };
                await SendAsync(ownedSocket, hello, token).ConfigureAwait(false);
                var helloReply = await ReceiveReplyAsync(ownedSocket, -1, token).ConfigureAwait(false);
                if (helloReply["error"] is JsonObject helloErr)
                    throw new DebugFailure("devtools_error", (helloErr["message"]?.GetValue<string>() ?? "DevTools handshake error") +
                        (helloErr["code"] is { } code ? " (" + code.ToJsonString() + ")" : "")) { Evidence = helloErr };
            }
            if (DomainEnableRequest(method, target) is { } enable)
            {
                await SendAsync(ownedSocket, enable, token).ConfigureAwait(false);
                var enableReply = await ReceiveReplyAsync(ownedSocket, 0, token).ConfigureAwait(false);
                if (enableReply["error"] is JsonObject enableErr)
                    throw new DebugFailure("devtools_error", (enableErr["message"]?.GetValue<string>() ?? "DevTools domain enable error") +
                        (enableErr["code"] is { } code ? " (" + code.ToJsonString() + ")" : "")) { Evidence = enableErr };
            }
            await SendAsync(ownedSocket, request, token).ConfigureAwait(false);
            var message = await ReceiveReplyAsync(ownedSocket, 1, token).ConfigureAwait(false);
            if (message["error"] is JsonObject error)
                throw new DebugFailure("devtools_error", (error["message"]?.GetValue<string>() ?? "DevTools error") +
                    (error["code"] is { } code ? " (" + code.ToJsonString() + ")" : "")) { Evidence = error };
            var blobs = new List<byte[]>();
            if (message["blobs"] is JsonArray blobMeta)
            {
                for (int i = 0; i < blobMeta.Count; i++)
                {
                    byte[]? data = await ReceiveBinaryAsync(ownedSocket, token).ConfigureAwait(false);
                    if (data is null) throw new IOException("The DevTools endpoint closed before sending expected binary blob.");
                    blobs.Add(data);
                }
            }
            var result = message["result"];
            try
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await ownedSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closeCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException) { }
            return (result, blobs);
        }
        catch (WebSocketException ex)
        {
            throw new IOException("DevTools endpoint unreachable (the window may have closed): " + ex.Message, ex);
        }
    }

    static async Task<byte[]?> ReceiveBinaryAsync(ClientWebSocket socket, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var message = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                message.Write(buffer, 0, result.Count);
                if (message.Length > MaxDevToolsMessage) throw new IOException("DevTools binary blob exceeds 32 MiB.");
                if (!result.EndOfMessage) continue;
                if (result.MessageType == WebSocketMessageType.Binary) return message.ToArray();
                message.SetLength(0);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    static Task SendAsync(ClientWebSocket socket, JsonObject message, CancellationToken token) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, token);

    static async Task<JsonObject> ReceiveReplyAsync(ClientWebSocket socket, int id, CancellationToken token)
    {
        while (true)
        {
            string? text = await ReceiveTextAsync(socket, token).ConfigureAwait(false)
                ?? throw new IOException("The DevTools endpoint closed the connection before replying.");
            if (JsonNode.Parse(text) is JsonObject message && message["id"] is JsonValue value &&
                value.TryGetValue<int>(out int replyId) && replyId == id) return message;
        }
    }

    /// <summary><c>Domain.enable</c> for <c>Domain.method</c>; null for App (always on) and for enable / disable themselves.</summary>
    internal static JsonObject? DomainEnableRequest(string method, string? target)
    {
        int dot = method.IndexOf('.');
        string domain = method[..dot], member = method[(dot + 1)..];
        if (domain == "App" || member is "enable" or "disable") return null;
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 0, ["method"] = domain + ".enable" };
        if (target is not null) request["target"] = target;
        return request;
    }

    internal static JsonObject BuildDevToolsRequest(string method, string? parameters, string? target)
    {
        if (string.IsNullOrWhiteSpace(method) || method.IndexOf('.') <= 0 || method.Length > 128)
            throw new ArgumentException("METHOD must be Domain.method, e.g. Tree.getDocument.");
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method };
        if (parameters is not null)
        {
            JsonNode? node;
            try { node = JsonNode.Parse(parameters); }
            catch (JsonException ex) { throw new ArgumentException("--params must be a JSON object: " + ex.Message); }
            if (node is not JsonObject obj) throw new ArgumentException("--params must be a JSON object.");
            request["params"] = obj;
        }
        if (target is not null) request["target"] = target;
        return request;
    }

    static async Task<string?> ReceiveTextAsync(ClientWebSocket socket, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var message = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                message.Write(buffer, 0, result.Count);
                if (message.Length > MaxDevToolsMessage) throw new IOException("DevTools reply exceeds 32 MiB.");
                if (!result.EndOfMessage) continue;
                if (result.MessageType == WebSocketMessageType.Text) return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0); // binary blob frames belong to other replies
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
