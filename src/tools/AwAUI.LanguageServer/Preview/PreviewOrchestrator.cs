using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.LanguageServer.HotReload;
using AwAUI.LanguageServer.Workspace;

namespace AwAUI.LanguageServer.Preview;

/// <summary>
/// Live Preview Orchestrator mounted as a custom handler on <see cref="LanguageServer"/> (Phase 3).
/// Bridges VS Code Webviews &amp; JetBrains Rider Split Editors to the out-of-process
/// <c>AwAUI.PreviewWorker</c> via a loopback WebSocket hub and streams unsaved <c>.awaui</c>/<c>.css</c>
/// edits directly through <see cref="HotPatchCompiler"/>.
/// </summary>
public sealed class PreviewOrchestrator : CustomLspHandler, IDisposable
{
    readonly AwAuiLanguageService _languageService;
    readonly LoopbackWebSocketHub _hub = new();
    readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pendingReplies = new(StringComparer.Ordinal);
    readonly object _workerLock = new();

    Process? _workerProcess;
    WebSocketClientSession? _workerSession;
    TaskCompletionSource<bool>? _workerReady;
    string? _activeUri;
    string? _activeTypeName;

    public PreviewOrchestrator(AwAuiLanguageService languageService)
    {
        _languageService = languageService ?? throw new ArgumentNullException(nameof(languageService));
        _hub.TextMessageReceived += OnHubMessage;
        _hub.ClientDisconnected += OnClientDisconnected;
    }

    public override bool CanHandle(string method) =>
        method.StartsWith("awaui/preview/", StringComparison.Ordinal);

    public override async Task HandleAsync(
        string method,
        bool hasId,
        JsonElement idElement,
        JsonElement @params,
        JsonRpcTransport transport,
        CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "awaui/preview/open":
            {
                string uri = @params.TryGetProperty("uri", out var u) ? (u.GetString() ?? string.Empty) : string.Empty;
                string? variantId = @params.TryGetProperty("variantId", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                string responseJson = await OpenPreviewAsync(uri, variantId, cancellationToken).ConfigureAwait(false);
                if (hasId) await WriteRawJsonResultAsync(transport, idElement, responseJson, cancellationToken).ConfigureAwait(false);
                break;
            }

            case "awaui/preview/command":
            {
                string rawCmd = @params.GetRawText();
                string responseJson = await ForwardCommandAsync(rawCmd, cancellationToken).ConfigureAwait(false);
                if (hasId) await WriteRawJsonResultAsync(transport, idElement, responseJson, cancellationToken).ConfigureAwait(false);
                break;
            }

            case "awaui/preview/update":
            {
                string uri = @params.TryGetProperty("uri", out var u) ? (u.GetString() ?? string.Empty) : string.Empty;
                string? text = @params.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                string responseJson = await ApplyLiveEditAsync(uri, text, cancellationToken).ConfigureAwait(false);
                if (hasId) await WriteRawJsonResultAsync(transport, idElement, responseJson, cancellationToken).ConfigureAwait(false);
                break;
            }

            case "awaui/preview/close":
            {
                StopWorker();
                if (hasId) await WriteRawJsonResultAsync(transport, idElement, "{\"closed\":true}", cancellationToken).ConfigureAwait(false);
                break;
            }
        }
    }

    public async Task<string> OpenPreviewAsync(string uri, string? variantId, CancellationToken ct)
    {
        string? filePath = AwAuiLanguageService.TryGetLocalPath(uri) ?? (File.Exists(uri) ? uri : null);
        if (string.IsNullOrEmpty(filePath))
            return JsonSerializer.Serialize(new { type = "error", error = "Invalid document URI for preview." });

        ProjectContext? project = _languageService.Workspace.GetOrLoadProjectForFile(filePath);
        if (project is null || string.IsNullOrEmpty(project.TargetPath) || !File.Exists(project.TargetPath))
        {
            return JsonSerializer.Serialize(new
            {
                type = "error",
                error = "Project assembly not built yet. Run `dotnet build` once so Live Preview can load the component assembly.",
            });
        }

        string ns = project.InferNamespace(filePath);
        string cls = ProjectContext.SanitizeIdentifier(Path.GetFileNameWithoutExtension(filePath));
        string componentType = $"{ns}.{cls}";

        if (!await EnsureWorkerConnectedAsync(ct).ConfigureAwait(false))
        {
            return JsonSerializer.Serialize(new { type = "error", error = "Failed to start AwAUI.PreviewWorker process." });
        }

        _activeUri = uri;
        _activeTypeName = componentType;

        string id = Guid.NewGuid().ToString("N");
        string mountCmd = JsonSerializer.Serialize(new
        {
            id,
            cmd = "mount",
            assemblyPath = project.TargetPath,
            componentType,
            variantId,
        });

        return await SendWorkerRequestAsync(id, mountCmd, ct).ConfigureAwait(false);
    }

    public async Task<string> ForwardCommandAsync(string commandJson, CancellationToken ct)
    {
        if (_workerSession is null || !_workerSession.IsOpen)
            return JsonSerializer.Serialize(new { type = "error", error = "Preview session is not active." });

        string id = Guid.NewGuid().ToString("N");
        using JsonDocument doc = JsonDocument.Parse(commandJson);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name == "id") continue;
                prop.WriteTo(w);
            }
            w.WriteEndObject();
        }

        string payload = System.Text.Encoding.UTF8.GetString(ms.ToArray());
        return await SendWorkerRequestAsync(id, payload, ct).ConfigureAwait(false);
    }

    public async Task<string> ApplyLiveEditAsync(string uri, string? textOverride, CancellationToken ct)
    {
        if (_workerSession is null || !_workerSession.IsOpen)
            return JsonSerializer.Serialize(new { type = "ignored", reason = "No active preview." });

        string? filePath = AwAuiLanguageService.TryGetLocalPath(uri) ?? (File.Exists(uri) ? uri : null);
        if (string.IsNullOrEmpty(filePath))
            return JsonSerializer.Serialize(new { type = "error", error = "Invalid file URI." });

        string content = textOverride ?? (File.Exists(filePath!) ? await File.ReadAllTextAsync(filePath!, ct).ConfigureAwait(false) : string.Empty);
        ProjectContext? project = _languageService.Workspace.GetOrLoadProjectForFile(filePath);
        string id = Guid.NewGuid().ToString("N");

        // L1 Fast Style Patch (<10ms)
        if (filePath!.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
        {
            string cmd = JsonSerializer.Serialize(new
            {
                id,
                cmd = "stylePatch",
                key = $"preview:{Path.GetFileName(filePath)}",
                css = content,
                isAppStyleSheet = false,
            });
            return await SendWorkerRequestAsync(id, cmd, ct).ConfigureAwait(false);
        }

        // L2 In-Memory Roslyn Hot-Swap Patch (~50ms, state-preserving!)
        HotPatchCompileResult compiled = HotPatchCompiler.CompileAwauiPatch(content, filePath, project);
        if (!compiled.Ok || compiled.DllBytes is null || compiled.TargetTypeName is null)
        {
            return JsonSerializer.Serialize(new { type = "compileError", error = compiled.Error });
        }

        if (!string.IsNullOrEmpty(compiled.TailwindCss) && !string.IsNullOrEmpty(compiled.TailwindKey))
        {
            string twId = id + "_tw";
            string twCmd = JsonSerializer.Serialize(new
            {
                id = twId,
                cmd = "stylePatch",
                key = compiled.TailwindKey,
                css = compiled.TailwindCss,
                isAppStyleSheet = true,
            });
            await SendWorkerRequestAsync(twId, twCmd, ct).ConfigureAwait(false);
        }

        string patchCmd = JsonSerializer.Serialize(new
        {
            id,
            cmd = "componentPatch",
            targetTypeName = compiled.TargetTypeName,
            patchId = compiled.PatchId,
            dllBase64 = Convert.ToBase64String(compiled.DllBytes),
            pdbBase64 = compiled.PdbBytes is { Length: > 0 } ? Convert.ToBase64String(compiled.PdbBytes) : null,
            scopedCss = compiled.ScopedCss,
            globalCss = compiled.GlobalCss,
            overrideStyles = compiled.OverrideStyles,
        });

        return await SendWorkerRequestAsync(id, patchCmd, ct).ConfigureAwait(false);
    }

    async Task<bool> EnsureWorkerConnectedAsync(CancellationToken ct)
    {
        if (_workerSession is { IsOpen: true }) return true;

        TaskCompletionSource<bool> readyTcs;
        lock (_workerLock)
        {
            if (_workerSession is { IsOpen: true }) return true;
            if (!_hub.IsRunning) _hub.Start();

            string? workerPath = ResolvePreviewWorkerPath();
            if (string.IsNullOrEmpty(workerPath)) return false;

            _workerReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            readyTcs = _workerReady;

            var psi = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add(workerPath!);
            psi.ArgumentList.Add("--connect");
            psi.ArgumentList.Add(_hub.EndpointUrl);
            _workerProcess = Process.Start(psi);
            if (_workerProcess is not null)
            {
                // Drain stdout/stderr asynchronously so chatty user components cannot fill the pipe and hang the worker.
                _workerProcess.OutputDataReceived += static (_, _) => { };
                _workerProcess.ErrorDataReceived += static (_, _) => { };
                _workerProcess.BeginOutputReadLine();
                _workerProcess.BeginErrorReadLine();
            }
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(10000);
        try
        {
            return await readyTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    async Task<string> SendWorkerRequestAsync(string id, string payload, CancellationToken ct)
    {
        WebSocketClientSession? session = _workerSession;
        if (session is null || !session.IsOpen)
            return JsonSerializer.Serialize(new { type = "error", error = "Preview worker disconnected." });

        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingReplies[id] = tcs;
        try
        {
            await session.SendTextAsync(payload, ct).ConfigureAwait(false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(10000);
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { type = "error", error = ex.Message });
        }
        finally
        {
            _pendingReplies.TryRemove(id, out _);
        }
    }

    void OnHubMessage(WebSocketClientSession session, string message)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(message);
            JsonElement root = doc.RootElement;
            string type = root.TryGetProperty("type", out var t) ? (t.GetString() ?? string.Empty) : string.Empty;
            if (type == "workerReady")
            {
                _workerSession = session;
                _workerReady?.TrySetResult(true);
                return;
            }

            if (root.TryGetProperty("id", out var idEl))
            {
                string id = idEl.ToString();
                if (_pendingReplies.TryRemove(id, out var tcs))
                    tcs.TrySetResult(message);
            }
        }
        catch { }
    }

    void OnClientDisconnected(WebSocketClientSession session)
    {
        if (ReferenceEquals(_workerSession, session))
        {
            _workerSession = null;
            foreach (var kv in _pendingReplies)
                kv.Value.TrySetResult("{\"type\":\"error\",\"error\":\"Preview worker disconnected.\"}");
            _pendingReplies.Clear();
        }
    }

    public static string? ResolvePreviewWorkerPath()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "awaui-preview.dll"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.PreviewWorker", "bin", "Debug", "net11.0", "awaui-preview.dll")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.PreviewWorker", "bin", "Release", "net11.0", "awaui-preview.dll")),
        };

        foreach (string c in candidates)
            if (File.Exists(c)) return c;
        return null;
    }

    void StopWorker()
    {
        lock (_workerLock)
        {
            _workerSession = null;
            if (_workerProcess is not null)
            {
                try { if (!_workerProcess.HasExited) _workerProcess.Kill(entireProcessTree: true); } catch { }
                _workerProcess.Dispose();
                _workerProcess = null;
            }
        }
    }

    static Task WriteRawJsonResultAsync(JsonRpcTransport transport, JsonElement idElement, string rawResultJson, CancellationToken ct) =>
        transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            idElement.WriteTo(w);
            w.WritePropertyName("result");
            using JsonDocument doc = JsonDocument.Parse(rawResultJson);
            doc.RootElement.WriteTo(w);
            w.WriteEndObject();
        }, ct);

    public void Dispose()
    {
        StopWorker();
        _hub.Dispose();
    }
}
