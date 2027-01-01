using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.LanguageServer.Analysis;

namespace AwAUI.LanguageServer;

internal readonly struct LspNullId;

/// <summary>JSON-RPC 2.0 请求 ID 的 C# 15 联合体。</summary>
internal union LspRequestId(long, string, LspNullId);

/// <summary>
/// Extension point for custom <c>awaui/*</c> JSON-RPC requests/notifications
/// (e.g., Phase 2 Hot Reload Coordinator and Phase 3 Live Preview Orchestrator).
/// </summary>
public abstract class CustomLspHandler
{
    public abstract bool CanHandle(string method);
    public abstract Task HandleAsync(
        string method,
        bool hasId,
        JsonElement idElement,
        JsonElement @params,
        JsonRpcTransport transport,
        CancellationToken cancellationToken);
}

/// <summary>
/// AwAUI Language Server Protocol (LSP 3.17) message dispatcher over <see cref="JsonRpcTransport"/>.
/// </summary>
public sealed class LanguageServer
{
    readonly JsonRpcTransport _transport;
    readonly AwAuiLanguageService _service;
    readonly List<CustomLspHandler> _customHandlers = new();
    bool _clientSupportsDynamicFileWatch;
    bool _shutdownRequested;
    bool _exitRequested;

    public LanguageServer(JsonRpcTransport transport, AwAuiLanguageService? service = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _service = service ?? new AwAuiLanguageService();
    }

    public AwAuiLanguageService Service => _service;
    public JsonRpcTransport Transport => _transport;
    public int ExitCode => _shutdownRequested ? 0 : 1;

    public void RegisterHandler(CustomLspHandler handler)
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        _customHandlers.Add(handler);
    }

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
            catch (Exception ex) when (ex is System.IO.InvalidDataException or JsonException)
            {
                continue;
            }

            if (doc is null)
                break;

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
            return;

        string method = methodProp.GetString() ?? string.Empty;
        bool hasId = root.TryGetProperty("id", out JsonElement idProp);
        LspRequestId id = default;
        if (hasId)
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

        // Reject requests after shutdown (per LSP 3.17 specification)
        if (_shutdownRequested && method != "exit")
        {
            if (hasId)
                await SendErrorAsync(id, -32600, "Server is shutting down.", cancellationToken).ConfigureAwait(false);
            return;
        }

        // Check custom handlers (`awaui/hotReload/*`, `awaui/preview/*`, etc.)
        try
        {
            foreach (CustomLspHandler handler in _customHandlers)
            {
                if (handler.CanHandle(method))
                {
                    await handler.HandleAsync(method, hasId, idProp, @params, _transport, cancellationToken).ConfigureAwait(false);
                    return;
                }
            }

            switch (method)
            {
                case "initialize":
                    HandleInitializeParams(@params);
                    if (hasId) await SendInitializeResultAsync(id, cancellationToken).ConfigureAwait(false);
                    break;

                case "initialized":
                    if (_clientSupportsDynamicFileWatch)
                        await SendRegisterWatchedFilesAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case "shutdown":
                    _shutdownRequested = true;
                    if (hasId) await SendNullResultAsync(id, cancellationToken).ConfigureAwait(false);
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

                case "textDocument/didSave":
                    await HandleDidSaveAsync(@params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/didClose":
                    await HandleDidCloseAsync(@params, cancellationToken).ConfigureAwait(false);
                    break;

                case "$/cancelRequest":
                    break;

                case "workspace/didChangeWatchedFiles":
                    await HandleDidChangeWatchedFilesAsync(@params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/completion":
                    if (hasId) await HandleCompletionAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/hover":
                    if (hasId) await HandleHoverAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/definition":
                    if (hasId) await HandleDefinitionAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/references":
                    if (hasId) await HandleReferencesAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/prepareRename":
                    if (hasId) await HandlePrepareRenameAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/rename":
                    if (hasId) await HandleRenameAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/formatting":
                    if (hasId) await HandleFormattingAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "awaui/formatDocument":
                    if (hasId) await HandleAwAuiFormatDocumentAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "awaui/navigate/toggleView":
                    if (hasId) await HandleAwAuiNavigateToggleViewAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/codeAction":
                    if (hasId) await HandleCodeActionAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/documentColor":
                    if (hasId) await HandleDocumentColorAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/colorPresentation":
                    if (hasId) await HandleColorPresentationAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/semanticTokens/full":
                    if (hasId) await HandleSemanticTokensFullAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/linkedEditingRange":
                    if (hasId) await HandleLinkedEditingRangeAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/foldingRange":
                    if (hasId) await HandleFoldingRangeAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                case "textDocument/documentSymbol":
                    if (hasId) await HandleDocumentSymbolAsync(id, @params, cancellationToken).ConfigureAwait(false);
                    break;

                default:
                    if (hasId) await SendErrorAsync(id, -32601, $"Method not found: {method}", cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (hasId)
            {
                await SendErrorAsync(id, -32603, $"Internal error in {method}: {ex.Message}", cancellationToken).ConfigureAwait(false);
            }
        }
    }

    void HandleInitializeParams(JsonElement @params)
    {
        if (@params.ValueKind != JsonValueKind.Object) return;

        if (@params.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Object
            && caps.TryGetProperty("workspace", out var ws) && ws.ValueKind == JsonValueKind.Object
            && ws.TryGetProperty("didChangeWatchedFiles", out var watch) && watch.ValueKind == JsonValueKind.Object
            && watch.TryGetProperty("dynamicRegistration", out var dyn) && dyn.ValueKind == JsonValueKind.True)
        {
            _clientSupportsDynamicFileWatch = true;
        }

        if (@params.TryGetProperty("workspaceFolders", out var folders) && folders.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement f in folders.EnumerateArray())
            {
                if (f.TryGetProperty("uri", out var u) && u.ValueKind == JsonValueKind.String)
                {
                    _service.SetWorkspaceRoot(u.GetString());
                    return;
                }
            }
        }

        if (@params.TryGetProperty("rootUri", out var rootUri) && rootUri.ValueKind == JsonValueKind.String)
        {
            _service.SetWorkspaceRoot(rootUri.GetString());
        }
        else if (@params.TryGetProperty("rootPath", out var rootPath) && rootPath.ValueKind == JsonValueKind.String)
        {
            _service.SetWorkspaceRoot(rootPath.GetString());
        }
    }

    Task SendRegisterWatchedFilesAsync(CancellationToken cancellationToken) =>
        _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteString("id", "awaui-register-watched-files");
            w.WriteString("method", "client/registerCapability");
            w.WriteStartObject("params");
            w.WriteStartArray("registrations");
            w.WriteStartObject();
            w.WriteString("id", "awaui-watched-files");
            w.WriteString("method", "workspace/didChangeWatchedFiles");
            w.WriteStartObject("registerOptions");
            w.WriteStartArray("watchers");
            foreach (string glob in new[]
            {
                "**/*.awaui",
                "**/*.cs",
                "**/*.css",
                "**/*.csproj",
                "**/Directory.Build.props",
                "**/Directory.Packages.props",
                "**/obj/project.assets.json",
            })
            {
                w.WriteStartObject();
                w.WriteString("globPattern", glob);
                w.WriteNumber("kind", 7); // Create (1) | Change (2) | Delete (4)
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
        }, cancellationToken);

    Task SendInitializeResultAsync(LspRequestId id, CancellationToken cancellationToken)
    {
        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartObject("result");
            w.WriteStartObject("capabilities");
            w.WriteStartObject("textDocumentSync");
            w.WriteBoolean("openClose", true);
            w.WriteNumber("change", 2); // Incremental (also accepts full text changes)
            w.WriteStartObject("save");
            w.WriteBoolean("includeText", true);
            w.WriteEndObject();
            w.WriteEndObject();

            w.WriteStartObject("completionProvider");
            w.WriteStartArray("triggerCharacters");
            foreach (string ch in new[] { "@", "<", " ", ":", "-", ".", "\"", "'", "/", "[" })
                w.WriteStringValue(ch);
            w.WriteEndArray();
            w.WriteEndObject();

            w.WriteBoolean("hoverProvider", true);
            w.WriteBoolean("definitionProvider", true);
            w.WriteBoolean("referencesProvider", true);
            w.WriteStartObject("renameProvider");
            w.WriteBoolean("prepareProvider", true);
            w.WriteEndObject();
            w.WriteBoolean("documentFormattingProvider", true);
            w.WriteBoolean("codeActionProvider", true);
            w.WriteBoolean("colorProvider", true);
            w.WriteBoolean("linkedEditingRangeProvider", true);
            w.WriteBoolean("foldingRangeProvider", true);
            w.WriteBoolean("documentSymbolProvider", true);

            w.WriteStartObject("semanticTokensProvider");
            w.WriteStartObject("legend");
            w.WriteStartArray("tokenTypes");
            foreach (string tt in SemanticTokensProvider.TokenTypes) w.WriteStringValue(tt);
            w.WriteEndArray();
            w.WriteStartArray("tokenModifiers");
            foreach (string tm in SemanticTokensProvider.TokenModifiers) w.WriteStringValue(tm);
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteBoolean("full", true);
            w.WriteEndObject();

            w.WriteEndObject();
            w.WriteStartObject("serverInfo");
            w.WriteString("name", "AwAUI.LanguageServer");
            w.WriteString("version", typeof(LanguageServer).Assembly.GetName().Version?.ToString());
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task SendNullResultAsync(LspRequestId id, CancellationToken cancellationToken) =>
        _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteNull("result");
            w.WriteEndObject();
        }, cancellationToken);

    Task SendErrorAsync(LspRequestId id, int code, string message, CancellationToken cancellationToken) =>
        _transport.WriteMessageAsync(w =>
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
        if (!@params.TryGetProperty("contentChanges", out var changesEl) || changesEl.ValueKind != JsonValueKind.Array)
            return;

        var changes = new List<LspTextChange>();
        foreach (JsonElement change in changesEl.EnumerateArray())
        {
            if (!change.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String) continue;
            LspRange? range = change.TryGetProperty("range", out var rEl) && rEl.ValueKind == JsonValueKind.Object
                ? ReadRange(rEl)
                : null;
            changes.Add(new LspTextChange(range, t.GetString() ?? string.Empty));
        }

        if (changes.Count == 0) return;

        IReadOnlyList<LspDiagnostic> diagnostics = _service.ApplyChanges(uri, changes);
        await PublishDiagnosticsAsync(uri, diagnostics, cancellationToken).ConfigureAwait(false);
    }

    async Task HandleDidSaveAsync(JsonElement @params, CancellationToken cancellationToken)
    {
        if (@params.ValueKind != JsonValueKind.Object) return;
        if (!@params.TryGetProperty("textDocument", out var td)) return;
        string? uri = td.TryGetProperty("uri", out var u) ? u.GetString() : null;
        if (uri is null) return;

        if (@params.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
        {
            IReadOnlyList<LspDiagnostic> diags = _service.UpdateDocument(uri, t.GetString() ?? string.Empty);
            await PublishDiagnosticsAsync(uri, diags, cancellationToken).ConfigureAwait(false);
        }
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

    async Task HandleDidChangeWatchedFilesAsync(JsonElement @params, CancellationToken cancellationToken)
    {
        if (@params.ValueKind != JsonValueKind.Object) return;
        if (!@params.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array) return;
        bool anyChanged = false;
        foreach (JsonElement ch in changes.EnumerateArray())
        {
            if (ch.TryGetProperty("uri", out var u) && u.ValueKind == JsonValueKind.String)
            {
                if (_service.OnWatchedFileChanged(u.GetString() ?? string.Empty))
                    anyChanged = true;
            }
        }
        if (anyChanged)
        {
            foreach (var (openUri, diags) in _service.RefreshOpenDocumentsDiagnostics())
            {
                await PublishDiagnosticsAsync(openUri, diags, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    Task HandleCompletionAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspCompletionItem> items = Array.Empty<LspCompletionItem>();
        if (TryGetTextDocumentPosition(@params, out string? uri, out LspPosition position) && uri is not null)
            items = _service.GetCompletions(uri, position);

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
                if (!string.IsNullOrEmpty(item.Documentation))
                {
                    w.WriteStartObject("documentation");
                    w.WriteString("kind", "markdown");
                    w.WriteString("value", item.Documentation);
                    w.WriteEndObject();
                }
                if (!string.IsNullOrEmpty(item.SortText)) w.WriteString("sortText", item.SortText);
                if (!string.IsNullOrEmpty(item.FilterText)) w.WriteString("filterText", item.FilterText);
                if (item.TextEdit is LspTextEdit te)
                {
                    w.WritePropertyName("textEdit");
                    WriteTextEdit(w, te);
                }
                if (item.AdditionalTextEdits is { Count: > 0 })
                {
                    w.WriteStartArray("additionalTextEdits");
                    foreach (LspTextEdit ate in item.AdditionalTextEdits) WriteTextEdit(w, ate);
                    w.WriteEndArray();
                }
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
            hover = _service.GetHover(uri, position);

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
                if (hover.Range is LspRange range) WriteRange(w, "range", range);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleDefinitionAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspLocation> locs = Array.Empty<LspLocation>();
        if (TryGetTextDocumentPosition(@params, out string? uri, out LspPosition position) && uri is not null)
            locs = _service.GetDefinitions(uri, position);

        return WriteLocationsAsync(id, locs, cancellationToken);
    }

    Task HandleReferencesAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspLocation> locs = Array.Empty<LspLocation>();
        if (TryGetTextDocumentPosition(@params, out string? uri, out LspPosition position) && uri is not null)
        {
            bool includeDecl = @params.TryGetProperty("context", out var ctx)
                && ctx.TryGetProperty("includeDeclaration", out var inc)
                && inc.ValueKind == JsonValueKind.True;
            locs = _service.GetReferences(uri, position, includeDecl);
        }

        return WriteLocationsAsync(id, locs, cancellationToken);
    }

    Task HandlePrepareRenameAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        LspPrepareRenameResult? prep = null;
        if (TryGetTextDocumentPosition(@params, out string? uri, out LspPosition position) && uri is not null)
            prep = _service.PrepareRename(uri, position);

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            if (prep is null)
            {
                w.WriteNull("result");
            }
            else
            {
                w.WriteStartObject("result");
                WriteRange(w, "range", prep.Range);
                w.WriteString("placeholder", prep.Placeholder);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleRenameAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        LspWorkspaceEdit? edit = null;
        if (TryGetTextDocumentPosition(@params, out string? uri, out LspPosition position) && uri is not null
            && @params.TryGetProperty("newName", out var nn) && nn.ValueKind == JsonValueKind.String)
        {
            edit = _service.Rename(uri, position, nn.GetString() ?? string.Empty);
        }

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            if (edit is null)
            {
                w.WriteNull("result");
            }
            else
            {
                w.WritePropertyName("result");
                WriteWorkspaceEdit(w, edit);
            }
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleFormattingAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspTextEdit> edits = Array.Empty<LspTextEdit>();
        if (TryGetTextDocumentUri(@params, out string? uri) && uri is not null)
        {
            int tabSize = 4;
            bool insertSpaces = true;
            if (@params.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Object)
            {
                if (opts.TryGetProperty("tabSize", out var ts) && ts.TryGetInt32(out int t) && t > 0) tabSize = t;
                if (opts.TryGetProperty("insertSpaces", out var ins) && ins.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    insertSpaces = ins.GetBoolean();
            }
            edits = _service.FormatDocument(uri, tabSize, insertSpaces);
        }

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartArray("result");
            foreach (LspTextEdit e in edits) WriteTextEdit(w, e);
            w.WriteEndArray();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleAwAuiFormatDocumentAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        string? uri = null;
        string? text = null;
        int tabSize = 4;
        bool insertSpaces = true;

        if (@params.ValueKind == JsonValueKind.Object)
        {
            if (@params.TryGetProperty("uri", out var u) && u.ValueKind == JsonValueKind.String)
                uri = u.GetString();
            else if (TryGetTextDocumentUri(@params, out string? tdUri))
                uri = tdUri;

            if (@params.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String)
                text = tEl.GetString();

            if (@params.TryGetProperty("tabSize", out var tsTop) && tsTop.TryGetInt32(out int tt) && tt > 0)
                tabSize = tt;
            if (@params.TryGetProperty("insertSpaces", out var insTop) && insTop.ValueKind is JsonValueKind.True or JsonValueKind.False)
                insertSpaces = insTop.GetBoolean();

            if (@params.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Object)
            {
                if (opts.TryGetProperty("tabSize", out var ts) && ts.TryGetInt32(out int t) && t > 0) tabSize = t;
                if (opts.TryGetProperty("insertSpaces", out var ins) && ins.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    insertSpaces = ins.GetBoolean();
            }
        }

        AwAuiFormatTextResult result = _service.FormatText(uri, text, tabSize, insertSpaces);
        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartObject("result");
            w.WriteBoolean("ok", result.Ok);
            w.WriteBoolean("changed", result.Changed);
            w.WriteString("formatted", result.Formatted);
            if (!string.IsNullOrEmpty(result.Error))
                w.WriteString("error", result.Error);
            w.WriteEndObject();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleAwAuiNavigateToggleViewAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        string? uri = null;
        string? text = null;
        string? target = null;
        LspPosition position = new(0, 0);

        if (@params.ValueKind == JsonValueKind.Object)
        {
            if (@params.TryGetProperty("uri", out var u) && u.ValueKind == JsonValueKind.String)
                uri = u.GetString();
            else if (TryGetTextDocumentUri(@params, out string? tdUri))
                uri = tdUri;

            if (@params.TryGetProperty("position", out var posEl) && posEl.ValueKind == JsonValueKind.Object)
            {
                int line = posEl.TryGetProperty("line", out var l) && l.TryGetInt32(out int lv) ? lv : 0;
                int ch = posEl.TryGetProperty("character", out var c) && c.TryGetInt32(out int cv) ? cv : 0;
                position = new LspPosition(line, ch);
            }

            if (@params.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String)
                text = tEl.GetString();

            if (@params.TryGetProperty("target", out var targetEl) && targetEl.ValueKind == JsonValueKind.String)
                target = targetEl.GetString();
        }

        AwAuiNavigationResult result = string.IsNullOrWhiteSpace(uri)
            ? new AwAuiNavigationResult(false, Reason: "Missing document URI.")
            : _service.ToggleView(uri!, position, text, target);

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartObject("result");
            w.WriteBoolean("found", result.Found);
            if (!string.IsNullOrEmpty(result.Uri)) w.WriteString("uri", result.Uri);
            if (result.Range is LspRange r) WriteRange(w, "range", r);
            if (!string.IsNullOrEmpty(result.Kind)) w.WriteString("kind", result.Kind);
            w.WriteBoolean("isGenerated", result.IsGenerated);
            if (!string.IsNullOrEmpty(result.SourceUri)) w.WriteString("sourceUri", result.SourceUri);
            if (!string.IsNullOrEmpty(result.Label)) w.WriteString("label", result.Label);
            if (!string.IsNullOrEmpty(result.Reason)) w.WriteString("reason", result.Reason);
            w.WriteEndObject();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleCodeActionAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspCodeAction> actions = Array.Empty<LspCodeAction>();
        if (TryGetTextDocumentUri(@params, out string? uri) && uri is not null
            && @params.TryGetProperty("range", out var rEl) && rEl.ValueKind == JsonValueKind.Object)
        {
            actions = _service.GetCodeActions(uri, ReadRange(rEl));
        }

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartArray("result");
            foreach (LspCodeAction action in actions)
            {
                w.WriteStartObject();
                w.WriteString("title", action.Title);
                w.WriteString("kind", action.Kind);
                if (action.IsPreferred) w.WriteBoolean("isPreferred", true);
                if (action.Edit is not null)
                {
                    w.WritePropertyName("edit");
                    WriteWorkspaceEdit(w, action.Edit);
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleDocumentColorAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspColorInformation> colors = Array.Empty<LspColorInformation>();
        if (TryGetTextDocumentUri(@params, out string? uri) && uri is not null)
            colors = _service.GetDocumentColors(uri);

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartArray("result");
            foreach (LspColorInformation ci in colors)
            {
                w.WriteStartObject();
                WriteRange(w, "range", ci.Range);
                w.WriteStartObject("color");
                w.WriteNumber("red", ci.Color.Red);
                w.WriteNumber("green", ci.Color.Green);
                w.WriteNumber("blue", ci.Color.Blue);
                w.WriteNumber("alpha", ci.Color.Alpha);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleColorPresentationAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspColorPresentation> pres = Array.Empty<LspColorPresentation>();
        if (@params.ValueKind == JsonValueKind.Object
            && @params.TryGetProperty("color", out var cEl)
            && @params.TryGetProperty("range", out var rEl))
        {
            var color = new LspColor(
                cEl.TryGetProperty("red", out var r) ? r.GetDouble() : 0,
                cEl.TryGetProperty("green", out var g) ? g.GetDouble() : 0,
                cEl.TryGetProperty("blue", out var b) ? b.GetDouble() : 0,
                cEl.TryGetProperty("alpha", out var a) ? a.GetDouble() : 1);
            pres = _service.GetColorPresentations(color, ReadRange(rEl));
        }

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartArray("result");
            foreach (LspColorPresentation p in pres)
            {
                w.WriteStartObject();
                w.WriteString("label", p.Label);
                if (p.TextEdit is LspTextEdit te)
                {
                    w.WritePropertyName("textEdit");
                    WriteTextEdit(w, te);
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleSemanticTokensFullAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        int[] data = Array.Empty<int>();
        if (TryGetTextDocumentUri(@params, out string? uri) && uri is not null)
            data = _service.GetSemanticTokens(uri);

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartObject("result");
            w.WriteStartArray("data");
            foreach (int v in data) w.WriteNumberValue(v);
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleLinkedEditingRangeAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        LspLinkedEditingRanges? linked = null;
        if (TryGetTextDocumentPosition(@params, out string? uri, out LspPosition pos) && uri is not null)
            linked = _service.GetLinkedEditingRanges(uri, pos);

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            if (linked is null)
            {
                w.WriteNull("result");
            }
            else
            {
                w.WriteStartObject("result");
                w.WriteStartArray("ranges");
                foreach (LspRange r in linked.Ranges) WriteRangeObject(w, r);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleFoldingRangeAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspFoldingRange> folds = Array.Empty<LspFoldingRange>();
        if (TryGetTextDocumentUri(@params, out string? uri) && uri is not null)
            folds = _service.GetFoldingRanges(uri);

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartArray("result");
            foreach (LspFoldingRange f in folds)
            {
                w.WriteStartObject();
                w.WriteNumber("startLine", f.StartLine);
                w.WriteNumber("endLine", f.EndLine);
                if (!string.IsNullOrEmpty(f.Kind)) w.WriteString("kind", f.Kind);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task HandleDocumentSymbolAsync(LspRequestId id, JsonElement @params, CancellationToken cancellationToken)
    {
        IReadOnlyList<LspDocumentSymbol> syms = Array.Empty<LspDocumentSymbol>();
        if (TryGetTextDocumentUri(@params, out string? uri) && uri is not null)
            syms = _service.GetDocumentSymbols(uri);

        return _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartArray("result");
            foreach (LspDocumentSymbol s in syms) WriteDocumentSymbol(w, s);
            w.WriteEndArray();
            w.WriteEndObject();
        }, cancellationToken);
    }

    Task WriteLocationsAsync(LspRequestId id, IReadOnlyList<LspLocation> locations, CancellationToken cancellationToken) =>
        _transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartArray("result");
            foreach (LspLocation loc in locations)
            {
                w.WriteStartObject();
                w.WriteString("uri", loc.Uri);
                WriteRange(w, "range", loc.Range);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }, cancellationToken);

    Task PublishDiagnosticsAsync(string uri, IReadOnlyList<LspDiagnostic> diagnostics, CancellationToken cancellationToken) =>
        _transport.WriteMessageAsync(w =>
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

    static void WriteDocumentSymbol(Utf8JsonWriter w, LspDocumentSymbol sym)
    {
        w.WriteStartObject();
        w.WriteString("name", sym.Name);
        w.WriteString("detail", sym.Detail);
        w.WriteNumber("kind", sym.Kind);
        WriteRange(w, "range", sym.Range);
        WriteRange(w, "selectionRange", sym.SelectionRange);
        if (sym.Children is { Count: > 0 })
        {
            w.WriteStartArray("children");
            foreach (LspDocumentSymbol c in sym.Children) WriteDocumentSymbol(w, c);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    static void WriteWorkspaceEdit(Utf8JsonWriter w, LspWorkspaceEdit edit)
    {
        w.WriteStartObject();
        w.WriteStartObject("changes");
        foreach (var kv in edit.Changes)
        {
            w.WriteStartArray(kv.Key);
            foreach (LspTextEdit te in kv.Value) WriteTextEdit(w, te);
            w.WriteEndArray();
        }
        w.WriteEndObject();
        w.WriteEndObject();
    }

    static void WriteTextEdit(Utf8JsonWriter w, LspTextEdit edit)
    {
        w.WriteStartObject();
        WriteRange(w, "range", edit.Range);
        w.WriteString("newText", edit.NewText);
        w.WriteEndObject();
    }

    static bool TryGetTextDocumentUri(JsonElement @params, out string? uri)
    {
        uri = null;
        if (@params.ValueKind != JsonValueKind.Object) return false;
        if (!@params.TryGetProperty("textDocument", out var td)) return false;
        uri = td.TryGetProperty("uri", out var u) ? u.GetString() : null;
        return uri is not null;
    }

    static bool TryGetTextDocumentPosition(JsonElement @params, out string? uri, out LspPosition position)
    {
        uri = null;
        position = default;
        if (!TryGetTextDocumentUri(@params, out uri)) return false;
        if (!@params.TryGetProperty("position", out var pos)) return false;
        int line = pos.TryGetProperty("line", out var l) ? l.GetInt32() : 0;
        int character = pos.TryGetProperty("character", out var c) ? c.GetInt32() : 0;
        position = new LspPosition(line, character);
        return true;
    }

    static LspRange ReadRange(JsonElement rangeEl)
    {
        LspPosition start = ReadPosition(rangeEl.TryGetProperty("start", out var s) ? s : default);
        LspPosition end = ReadPosition(rangeEl.TryGetProperty("end", out var e) ? e : default);
        return new LspRange(start, end);
    }

    static LspPosition ReadPosition(JsonElement posEl)
    {
        if (posEl.ValueKind != JsonValueKind.Object) return default;
        int line = posEl.TryGetProperty("line", out var l) ? l.GetInt32() : 0;
        int ch = posEl.TryGetProperty("character", out var c) ? c.GetInt32() : 0;
        return new LspPosition(line, ch);
    }

    static void WriteId(Utf8JsonWriter w, LspRequestId id)
    {
        w.WritePropertyName("id");
        switch (id)
        {
            case long n: w.WriteNumberValue(n); break;
            case string s: w.WriteStringValue(s); break;
            case LspNullId:
            case null: w.WriteNullValue(); break;
        }
    }

    static void WriteRange(Utf8JsonWriter w, string propertyName, LspRange range)
    {
        w.WritePropertyName(propertyName);
        WriteRangeObject(w, range);
    }

    static void WriteRangeObject(Utf8JsonWriter w, LspRange range)
    {
        w.WriteStartObject();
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
