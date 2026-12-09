using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.LanguageServer;

internal readonly struct LspNullId;

/// <summary>JSON-RPC 2.0 请求 ID 的 C# 15 联合体（消除每次请求 <c>JsonElement.Clone()</c> 的缓冲区堆拷贝）。</summary>
internal union LspRequestId(long, string, LspNullId);

/// <summary>
/// AwAUI Language Server Protocol (LSP) message dispatcher over <see cref="JsonRpcTransport"/>.
/// </summary>
public sealed class LanguageServer
{
    readonly JsonRpcTransport _transport;
    readonly AwAuiLanguageService _service;
    bool _shutdownRequested;
    bool _exitRequested;

    public LanguageServer(JsonRpcTransport transport, AwAuiLanguageService? service = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _service = service ?? new AwAuiLanguageService();
    }

    public int ExitCode => _shutdownRequested ? 0 : 1;

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        while (!_exitRequested && !cancellationToken.IsCancellationRequested)
        {
            JsonDocument? doc;
            try
            {
                doc = await _transport.ReadMessageAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (doc is null)
            {
                break;
            }

            using (doc)
            {
                await HandleMessageAsync(doc.RootElement, cancellationToken).ConfigureAwait(false);
            }
        }

        return ExitCode;
    }

    internal async Task HandleMessageAsync(JsonElement root, CancellationToken cancellationToken)
    {
        if (!root.TryGetProperty("method", out var methodProp) || methodProp.ValueKind != JsonValueKind.String)
        {
            return;
        }

        string method = methodProp.GetString() ?? string.Empty;
        LspRequestId id = default;
        if (root.TryGetProperty("id", out var idProp))
        {
            id = idProp.ValueKind switch
            {
                JsonValueKind.Number when idProp.TryGetInt64(out long n) => n,
                JsonValueKind.String => idProp.GetString() ?? string.Empty,
                JsonValueKind.Null => default(LspNullId),
                _ => idProp.GetRawText(),
            };
        }
        JsonElement @params = root.TryGetProperty("params", out var paramsProp) ? paramsProp : default;

        switch (method)
        {
            case "initialize":
                if (id is not null)
                {
                    await SendInitializeResultAsync(id, cancellationToken).ConfigureAwait(false);
                }
                break;

            case "initialized":
                break;

            case "shutdown":
                _shutdownRequested = true;
                if (id is not null)
                {
                    await SendNullResultAsync(id, cancellationToken).ConfigureAwait(false);
                }
                break;

            case "exit":
                _exitRequested = true;
                break;

            case "textDocument/didOpen":
                await HandleDidOpenAsync(@params, cancellationToken).ConfigureAwait(false);
                break;

            case "textDocument/didChange":
                await HandleDidChangeAsync(@params, cancellationToken).ConfigureAwait(false);
                break;

            case "textDocument/didClose":
                await HandleDidCloseAsync(@params, cancellationToken).ConfigureAwait(false);
                break;

            case "textDocument/completion":
                if (id is not null)
                {
                    await HandleCompletionAsync(id, @params, cancellationToken).ConfigureAwait(false);
                }
                break;

            case "textDocument/hover":
                if (id is not null)
                {
                    await HandleHoverAsync(id, @params, cancellationToken).ConfigureAwait(false);
                }
                break;

            default:
                if (id is not null)
                {
                    await SendErrorAsync(id, -32601, $"Method not found: {method}", cancellationToken).ConfigureAwait(false);
                }
                break;
        }
    }

    Task SendInitializeResultAsync(LspRequestId id, CancellationToken cancellationToken)
    {
        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartObject("result");
            w.WriteStartObject("capabilities");
            w.WriteNumber("textDocumentSync", 1); // Full document sync
            w.WriteStartObject("completionProvider");
            w.WriteStartArray("triggerCharacters");
            w.WriteStringValue("@");
            w.WriteStringValue("<");
            w.WriteStringValue(" ");
            w.WriteStringValue(":");
            w.WriteStringValue("-");
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteBoolean("hoverProvider", true);
            w.WriteEndObject();
            w.WriteStartObject("serverInfo");
            w.WriteString("name", "AwAUI.LanguageServer");
            w.WriteString("version", "0.1.0");
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task SendNullResultAsync(LspRequestId id, CancellationToken cancellationToken)
    {
        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteNull("result");
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task SendErrorAsync(LspRequestId id, int code, string message, CancellationToken cancellationToken)
    {
        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartObject("error");
            w.WriteNumber("code", code);
            w.WriteString("message", message);
            w.WriteEndObject();
            w.WriteEndObject();
        }, cancellationToken);
    }

    async Task HandleDidOpenAsync(JsonElement @params, CancellationToken cancellationToken)
    {
        if (@params.ValueKind != JsonValueKind.Object) return;
        if (!@params.TryGetProperty("textDocument", out var td)) return;
        string? uri = td.TryGetProperty("uri", out var u) ? u.GetString() : null;
        string? text = td.TryGetProperty("text", out var t) ? t.GetString() : null;
        if (uri is null || text is null) return;

        IReadOnlyList<LspDiagnostic> diagnostics = _service.OpenDocument(uri, text);
        await PublishDiagnosticsAsync(uri, diagnostics, cancellationToken).ConfigureAwait(false);
    }

    async Task HandleDidChangeAsync(JsonElement @params, CancellationToken cancellationToken)
    {
        if (@params.ValueKind != JsonValueKind.Object) return;
        if (!@params.TryGetProperty("textDocument", out var td)) return;
        string? uri = td.TryGetProperty("uri", out var u) ? u.GetString() : null;
        if (uri is null) return;

        if (!@params.TryGetProperty("contentChanges", out var changes) || changes.ValueKind != JsonValueKind.Array) return;
        string? latestText = null;
        foreach (JsonElement change in changes.EnumerateArray())
        {
            if (change.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
            {
                latestText = t.GetString();
            }
        }

        if (latestText is null) return;

        IReadOnlyList<LspDiagnostic> diagnostics = _service.UpdateDocument(uri, latestText);
        await PublishDiagnosticsAsync(uri, diagnostics, cancellationToken).ConfigureAwait(false);
    }

    async Task HandleDidCloseAsync(JsonElement @params, CancellationToken cancellationToken)
    {
        if (@params.ValueKind != JsonValueKind.Object) return;
        if (!@params.TryGetProperty("textDocument", out var td)) return;
        string? uri = td.TryGetProperty("uri", out var u) ? u.GetString() : null;
        if (uri is null) return;

        _service.CloseDocument(uri);
        await PublishDiagnosticsAsync(uri, Array.Empty<LspDiagnostic>(), cancellationToken).ConfigureAwait(false);
    }

    Task HandleCompletionAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspCompletionItem> items = Array.Empty<LspCompletionItem>();
        if (TryGetTextDocumentPosition(@params, out string? uri, out LspPosition position) && uri is not null)
        {
            items = _service.GetCompletions(uri, position);
        }

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartArray("result");
            foreach (LspCompletionItem item in items)
            {
                w.WriteStartObject();
                w.WriteString("label", item.Label);
                w.WriteNumber("kind", item.Kind);
                w.WriteString("detail", item.Detail);
                w.WriteString("insertText", item.InsertText);
                w.WriteNumber("insertTextFormat", item.InsertTextFormat);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleHoverAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        LspHover? hover = null;
        if (TryGetTextDocumentPosition(@params, out string? uri, out LspPosition position) && uri is not null)
        {
            hover = _service.GetHover(uri, position);
        }

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            if (hover is null)
            {
                w.WriteNull("result");
            }
            else
            {
                w.WriteStartObject("result");
                w.WriteStartObject("contents");
                w.WriteString("kind", "markdown");
                w.WriteString("value", hover.Contents);
                w.WriteEndObject();
                if (hover.Range is LspRange range)
                {
                    WriteRange(w, "range", range);
                }
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task PublishDiagnosticsAsync(string uri, IReadOnlyList<LspDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteString("method", "textDocument/publishDiagnostics");
            w.WriteStartObject("params");
            w.WriteString("uri", uri);
            w.WriteStartArray("diagnostics");
            foreach (LspDiagnostic d in diagnostics)
            {
                w.WriteStartObject();
                WriteRange(w, "range", d.Range);
                w.WriteNumber("severity", d.Severity);
                w.WriteString("code", d.Code);
                w.WriteString("source", d.Source);
                w.WriteString("message", d.Message);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
        }, cancellationToken);
    }

    static bool TryGetTextDocumentPosition(JsonElement @params, out string? uri, out LspPosition position)
    {
        uri = null;
        position = default;
        if (@params.ValueKind != JsonValueKind.Object) return false;
        if (!@params.TryGetProperty("textDocument", out var td)) return false;
        uri = td.TryGetProperty("uri", out var u) ? u.GetString() : null;
        if (!@params.TryGetProperty("position", out var pos)) return false;
        int line = pos.TryGetProperty("line", out var l) ? l.GetInt32() : 0;
        int character = pos.TryGetProperty("character", out var c) ? c.GetInt32() : 0;
        position = new LspPosition(line, character);
        return uri is not null;
    }

    static void WriteId(Utf8JsonWriter w, LspRequestId id)
    {
        w.WritePropertyName("id");
        switch (id)
        {
            case long n:
                w.WriteNumberValue(n);
                break;
            case string s:
                w.WriteStringValue(s);
                break;
            case LspNullId:
            case null:
                w.WriteNullValue();
                break;
        }
    }

    static void WriteRange(Utf8JsonWriter w, string propertyName, LspRange range)
    {
        w.WriteStartObject(propertyName);
        w.WriteStartObject("start");
        w.WriteNumber("line", range.Start.Line);
        w.WriteNumber("character", range.Start.Character);
        w.WriteEndObject();
        w.WriteStartObject("end");
        w.WriteNumber("line", range.End.Line);
        w.WriteNumber("character", range.End.Character);
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
