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
/// Live Preview Orchestrator mounted as a custom handler on <see cref="LanguageServer"/> (Phase 3 + VS Designer).
/// Bridges VS Code Webviews, JetBrains Rider Split Editors, and Visual Studio WPF Split Designers to the
/// out-of-process <c>AwAUI.PreviewWorker</c> via a loopback WebSocket hub.
/// Supports multi-document <c>sessionId</c> isolation, standalone unbuilt single-file fallback,
/// WPF-style "Disable project code" safe mode, and unsaved <c>.awaui</c>/<c>.css</c> live hot-patching.
/// </summary>
public sealed class PreviewOrchestrator : CustomLspHandler, IDisposable
{
    sealed class SessionRecord
    {
        public string Uri { get; set; } = string.Empty;
        public string ComponentType { get; set; } = string.Empty;
        public bool IsStandalone { get; set; }
        public bool DisableProjectCode { get; set; }
    }

    readonly AwAuiLanguageService _languageService;
    readonly LoopbackWebSocketHub _hub = new();
    readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pendingReplies = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, SessionRecord> _sessions = new(StringComparer.Ordinal);
    readonly object _workerLock = new();

    Process? _workerProcess;
    WebSocketClientSession? _workerSession;
    TaskCompletionSource<bool>? _workerReady;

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
        string sessionId = @params.ValueKind == JsonValueKind.Object
            && @params.TryGetProperty("sessionId", out var sid)
            && sid.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(sid.GetString())
            ? sid.GetString()!
            : "default";

        switch (method)
        {
            case "awaui/preview/open":
            {
                string uri = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("uri", out var u) && u.ValueKind == JsonValueKind.String ? (u.GetString() ?? string.Empty) : string.Empty;
                string? variantId = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("variantId", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                string? text = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                bool disableProjectCode = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("disableProjectCode", out var dpc) && dpc.ValueKind == JsonValueKind.True;
                string responseJson = await OpenPreviewAsync(uri, variantId, cancellationToken, sessionId, text, disableProjectCode).ConfigureAwait(false);
                if (hasId) await WriteRawJsonResultAsync(transport, idElement, responseJson, cancellationToken).ConfigureAwait(false);
                break;
            }

            case "awaui/preview/command":
            {
                string rawCmd = @params.ValueKind == JsonValueKind.Object ? @params.GetRawText() : "{}";
                string responseJson = await ForwardCommandAsync(rawCmd, cancellationToken, sessionId).ConfigureAwait(false);
                if (hasId) await WriteRawJsonResultAsync(transport, idElement, responseJson, cancellationToken).ConfigureAwait(false);
                break;
            }

            case "awaui/preview/update":
            {
                string uri = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("uri", out var u) && u.ValueKind == JsonValueKind.String ? (u.GetString() ?? string.Empty) : string.Empty;
                string? text = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                string responseJson = await ApplyLiveEditAsync(uri, text, cancellationToken, sessionId).ConfigureAwait(false);
                if (hasId) await WriteRawJsonResultAsync(transport, idElement, responseJson, cancellationToken).ConfigureAwait(false);
                break;
            }

            case "awaui/preview/check":
            {
                string uri = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("uri", out var u) && u.ValueKind == JsonValueKind.String ? (u.GetString() ?? string.Empty) : string.Empty;
                string? text = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                string responseJson = await CheckPreviewableAsync(uri, text, cancellationToken).ConfigureAwait(false);
                if (hasId) await WriteRawJsonResultAsync(transport, idElement, responseJson, cancellationToken).ConfigureAwait(false);
                break;
            }

            case "awaui/preview/close":
            {
                bool hasExplicitSession = @params.ValueKind == JsonValueKind.Object
                    && @params.TryGetProperty("sessionId", out var closeSid)
                    && closeSid.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(closeSid.GetString());

                if (hasExplicitSession)
                {
                    await CloseSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    _sessions.Clear();
                    StopWorker();
                }

                if (hasId) await WriteRawJsonResultAsync(transport, idElement, "{\"closed\":true}", cancellationToken).ConfigureAwait(false);
                break;
            }

            default:
            {
                if (hasId)
                {
                    await transport.WriteMessageAsync(w =>
                    {
                        w.WriteStartObject();
                        w.WriteString("jsonrpc", "2.0");
                        w.WritePropertyName("id");
                        idElement.WriteTo(w);
                        w.WritePropertyName("error");
                        w.WriteStartObject();
                        w.WriteNumber("code", -32601);
                        w.WriteString("message", $"Unknown preview method: {method}");
                        w.WriteEndObject();
                        w.WriteEndObject();
                    }, cancellationToken).ConfigureAwait(false);
                }
                break;
            }
        }
    }

    public async Task<string> CheckPreviewableAsync(string uri, string? textOverride, CancellationToken ct)
    {
        string? filePath = AwAuiLanguageService.TryGetLocalPath(uri) ?? (File.Exists(uri) ? uri : null);
        if (string.IsNullOrEmpty(filePath))
            return JsonSerializer.Serialize(new { previewable = false, hasPreviewAttribute = false, componentType = (string?)null });

        if (filePath!.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
        {
            ProjectContext? project = _languageService.Workspace.GetOrLoadProjectForFile(filePath);
            string? typeName = project?.ResolveComponentFullTypeName(filePath, textOverride);
            return JsonSerializer.Serialize(new { previewable = true, hasPreviewAttribute = false, componentType = typeName });
        }

        if (filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            string content = textOverride ?? (File.Exists(filePath) ? await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false) : string.Empty);
            CSharpPreviewCandidate? candidate = CSharpPreviewDiscovery.FindPreviewType(content, filePath);
            return JsonSerializer.Serialize(new
            {
                previewable = candidate is not null,
                hasPreviewAttribute = candidate?.HasPreviewAttribute == true,
                componentType = candidate?.FullTypeName,
            });
        }

        return JsonSerializer.Serialize(new { previewable = false, hasPreviewAttribute = false, componentType = (string?)null });
    }

    public async Task<string> OpenPreviewAsync(
        string uri,
        string? variantId,
        CancellationToken ct,
        string sessionId = "default",
        string? textOverride = null,
        bool disableProjectCode = false)
    {
        string? filePath = AwAuiLanguageService.TryGetLocalPath(uri) ?? (File.Exists(uri) ? uri : null);
        if (string.IsNullOrEmpty(filePath))
            return JsonSerializer.Serialize(new { type = "error", error = "Invalid document URI for preview." });

        ProjectContext? project = _languageService.Workspace.GetOrLoadProjectForFile(filePath);
        bool isCSharp = filePath!.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
        bool hasBuiltTarget = !disableProjectCode
            && project is not null
            && !string.IsNullOrEmpty(project.TargetPath)
            && File.Exists(project.TargetPath);

        if (!await EnsureWorkerConnectedAsync(ct).ConfigureAwait(false))
        {
            return JsonSerializer.Serialize(new { type = "error", error = "Failed to start AwAUI.PreviewWorker process." });
        }

        string id = Guid.NewGuid().ToString("N");

        if (isCSharp)
        {
            return await OpenCSharpPreviewAsync(uri, filePath, project, hasBuiltTarget, variantId, textOverride, sessionId, id, ct).ConfigureAwait(false);
        }

        if (hasBuiltTarget)
        {
            string componentType = project!.ResolveComponentFullTypeName(filePath!, textOverride);

            _sessions[sessionId] = new SessionRecord
            {
                Uri = uri,
                ComponentType = componentType,
                IsStandalone = false,
                DisableProjectCode = false,
            };

            string mountCmd = JsonSerializer.Serialize(new
            {
                id,
                sessionId,
                cmd = "mount",
                assemblyPath = project.TargetPath,
                componentType,
                variantId,
                referencePaths = project.RuntimeReferencePaths,
            });

            string mountReply = await SendWorkerRequestAsync(id, mountCmd, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(textOverride) && File.Exists(filePath!))
            {
                try
                {
                    string onDisk = await File.ReadAllTextAsync(filePath!, ct).ConfigureAwait(false);
                    if (!string.Equals(onDisk, textOverride, StringComparison.Ordinal))
                    {
                        string patchReply = await ApplyLiveEditAsync(uri, textOverride, ct, sessionId).ConfigureAwait(false);
                        if (!patchReply.Contains("\"type\":\"compileError\"", StringComparison.Ordinal)
                            && !patchReply.Contains("\"type\":\"error\"", StringComparison.Ordinal))
                        {
                            return patchReply;
                        }
                    }
                }
                catch { }
            }
            return mountReply;
        }

        // Standalone single-file fallback (unbuilt project OR WPF-style "Disable project code" safe mode!)
        string content = textOverride ?? (File.Exists(filePath!) ? await File.ReadAllTextAsync(filePath!, ct).ConfigureAwait(false) : string.Empty);
        if (string.IsNullOrWhiteSpace(content))
        {
            return JsonSerializer.Serialize(new
            {
                type = "error",
                error = "Project assembly not built yet and file content is empty. Run `dotnet build` once to enable full project preview.",
            });
        }

        HotPatchCompileResult standalone = HotPatchCompiler.CompileStandalonePreview(content, filePath!, project, disableProjectCode);
        if (!standalone.Ok || standalone.DllBytes is null || standalone.TargetTypeName is null)
        {
            string hint = disableProjectCode
                ? $"Safe-mode preview compile error: {standalone.Error}"
                : $"Project not built yet (and standalone preview could not resolve all project types): {standalone.Error}";
            return JsonSerializer.Serialize(new { type = "error", error = hint, needsBuild = !disableProjectCode });
        }

        return await MountStandaloneAsync(standalone, uri, filePath!, project, sessionId, id, variantId, disableProjectCode, ct).ConfigureAwait(false);
    }

    async Task<string> MountStandaloneAsync(HotPatchCompileResult standalone, string uri, string filePath,
        ProjectContext? project, string sessionId, string id, string? variantId, bool disableProjectCode, CancellationToken ct)
    {
        _sessions[sessionId] = new SessionRecord
        {
            Uri = uri,
            ComponentType = standalone.TargetTypeName!,
            IsStandalone = true,
            DisableProjectCode = disableProjectCode,
        };

        if (!string.IsNullOrEmpty(standalone.TailwindCss) && !string.IsNullOrEmpty(standalone.TailwindKey))
        {
            await SendStylePatchToSessionAsync(sessionId, id + "_tw", standalone.TailwindKey!, standalone.TailwindCss!, isApp: true, ct).ConfigureAwait(false);
        }

        string? probeDir = !string.IsNullOrEmpty(project?.TargetPath)
            ? Path.GetDirectoryName(project!.TargetPath)
            : Path.GetDirectoryName(filePath);

        string mountBytesCmd = JsonSerializer.Serialize(new
        {
            id,
            sessionId,
            cmd = "mountBytes",
            dllBase64 = Convert.ToBase64String(standalone.DllBytes!),
            pdbBase64 = standalone.PdbBytes is { Length: > 0 } ? Convert.ToBase64String(standalone.PdbBytes) : null,
            componentType = standalone.TargetTypeName,
            variantId,
            probeDirectory = probeDir,
            referencePaths = project?.RuntimeReferencePaths,
        });

        return await SendWorkerRequestAsync(id, mountBytesCmd, ct).ConfigureAwait(false);
    }

    async Task<string> OpenCSharpPreviewAsync(
        string uri,
        string filePath,
        ProjectContext? project,
        bool hasBuiltTarget,
        string? variantId,
        string? textOverride,
        string sessionId,
        string id,
        CancellationToken ct)
    {
        string content = textOverride ?? (File.Exists(filePath) ? await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false) : string.Empty);
        if (string.IsNullOrWhiteSpace(content))
        {
            return JsonSerializer.Serialize(new
            {
                type = "error",
                error = "C# file content is empty. Add a Component class or [AwAuiPreview] method to preview.",
            });
        }

        CSharpPreviewCandidate? candidate = CSharpPreviewDiscovery.FindPreviewType(content, filePath);
        if (candidate is null)
        {
            return JsonSerializer.Serialize(new
            {
                type = "error",
                error = "No Component subclass or [AwAuiPreview] attribute found in this C# file.",
            });
        }

        bool hasUnsavedEdits = false;
        if (!string.IsNullOrEmpty(textOverride) && File.Exists(filePath))
        {
            try
            {
                string onDisk = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
                hasUnsavedEdits = !string.Equals(onDisk, textOverride, StringComparison.Ordinal);
            }
            catch { }
        }

        // 1. When built assembly exists and there are no unsaved edits, mount from the built assembly first
        //    so partial classes, internal project members, and project DI hosts work seamlessly.
        if (hasBuiltTarget && !hasUnsavedEdits)
        {
            _sessions[sessionId] = new SessionRecord
            {
                Uri = uri,
                ComponentType = candidate.FullTypeName,
                IsStandalone = false,
                DisableProjectCode = false,
            };

            string mountCmd = JsonSerializer.Serialize(new
            {
                id,
                sessionId,
                cmd = "mount",
                assemblyPath = project!.TargetPath,
                componentType = candidate.FullTypeName,
                variantId,
                referencePaths = project.RuntimeReferencePaths,
            });

            string mountReply = await SendWorkerRequestAsync(id, mountCmd, ct).ConfigureAwait(false);
            if (!mountReply.Contains("\"type\":\"error\"", StringComparison.Ordinal))
            {
                return mountReply;
            }
            // Fall through to standalone compilation if the new C# type hasn't been compiled into TargetPath yet.
        }

        // 2. Compile in-memory standalone C# preview assembly (works for unbuilt projects & live unsaved edits).
        HotPatchCompileResult standalone = HotPatchCompiler.CompileStandaloneCSharpPreview(content, filePath, project);
        if (!standalone.Ok || standalone.DllBytes is null || standalone.TargetTypeName is null)
        {
            // If unsaved edits failed standalone compile only due to partial/internal project types, try built assembly as fallback.
            if (hasBuiltTarget && hasUnsavedEdits)
            {
                return JsonSerializer.Serialize(new { type = "compileError", error = standalone.Error });
            }

            string hint = hasBuiltTarget
                ? $"C# preview compile error: {standalone.Error}"
                : $"Project not built yet (and standalone C# preview could not resolve all project types): {standalone.Error}";
            return JsonSerializer.Serialize(new { type = "error", error = hint, needsBuild = !hasBuiltTarget });
        }

        _sessions[sessionId] = new SessionRecord
        {
            Uri = uri,
            ComponentType = standalone.TargetTypeName,
            IsStandalone = true,
            DisableProjectCode = false,
        };

        if (!string.IsNullOrEmpty(standalone.TailwindCss) && !string.IsNullOrEmpty(standalone.TailwindKey))
        {
            await SendStylePatchToSessionAsync(sessionId, id + "_tw", standalone.TailwindKey!, standalone.TailwindCss!, isApp: true, ct).ConfigureAwait(false);
        }

        string? probeDir = !string.IsNullOrEmpty(project?.TargetPath)
            ? Path.GetDirectoryName(project!.TargetPath)
            : Path.GetDirectoryName(filePath);

        string mountId = Guid.NewGuid().ToString("N");
        string mountBytesCmd = JsonSerializer.Serialize(new
        {
            id = mountId,
            sessionId,
            cmd = "mountBytes",
            dllBase64 = Convert.ToBase64String(standalone.DllBytes),
            pdbBase64 = standalone.PdbBytes is { Length: > 0 } ? Convert.ToBase64String(standalone.PdbBytes) : null,
            componentType = standalone.TargetTypeName,
            variantId,
            probeDirectory = probeDir,
            referencePaths = project?.RuntimeReferencePaths,
        });

        return await SendWorkerRequestAsync(mountId, mountBytesCmd, ct).ConfigureAwait(false);
    }

    public async Task<string> ForwardCommandAsync(string commandJson, CancellationToken ct, string sessionId = "default")
    {
        if (_workerSession is null || !_workerSession.IsOpen)
            return JsonSerializer.Serialize(new { type = "noop", reason = "Preview session is not active yet." });

        string id = Guid.NewGuid().ToString("N");
        using JsonDocument doc = JsonDocument.Parse(commandJson);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteString("sessionId", sessionId);
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name is "id" or "sessionId") continue;
                prop.WriteTo(w);
            }
            w.WriteEndObject();
        }

        string payload = System.Text.Encoding.UTF8.GetString(ms.ToArray());
        string reply = await SendWorkerRequestAsync(id, payload, ct).ConfigureAwait(false);
        return EnrichInspectReplyWithSourceLocation(reply, sessionId);
    }

    string EnrichInspectReplyWithSourceLocation(string replyJson, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(replyJson)
            || !replyJson.Contains("\"inspectResult\"", StringComparison.Ordinal))
        {
            return replyJson;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(replyJson);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return replyJson;
            if (!root.TryGetProperty("type", out var typeEl) || !string.Equals(typeEl.GetString(), "inspectResult", StringComparison.Ordinal))
                return replyJson;
            if (!root.TryGetProperty("info", out var infoEl) || infoEl.ValueKind != JsonValueKind.Object)
                return replyJson;
            if (!infoEl.TryGetProperty("Found", out var foundEl) || foundEl.ValueKind != JsonValueKind.True)
                return replyJson;
            if (!infoEl.TryGetProperty("SourcePath", out var srcEl) || srcEl.ValueKind != JsonValueKind.String)
                return replyJson;

            string? sourcePath = srcEl.GetString();
            if (string.IsNullOrWhiteSpace(sourcePath))
                return replyJson;

            string? resolvedPath = ResolveInspectSourcePath(sourcePath!, sessionId);
            if (string.IsNullOrEmpty(resolvedPath))
                return replyJson;

            string? tag = infoEl.TryGetProperty("Tag", out var tagEl) && tagEl.ValueKind == JsonValueKind.String ? tagEl.GetString() : null;
            string? id = infoEl.TryGetProperty("Id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
            string? classes = infoEl.TryGetProperty("Classes", out var clsEl) && clsEl.ValueKind == JsonValueKind.String ? clsEl.GetString() : null;
            string? textPreview = infoEl.TryGetProperty("TextPreview", out var txtEl) && txtEl.ValueKind == JsonValueKind.String ? txtEl.GetString() : null;
            int tagOcc = infoEl.TryGetProperty("TagOccurrenceIndex", out var occEl) && occEl.TryGetInt32(out int ov) ? ov : -1;

            LspPosition? loc = _languageService.TryLocateElementInMarkup(resolvedPath!, tag, id, classes, textPreview, tagOcc);
            if (loc is null)
                return replyJson;

            using var outMs = new MemoryStream();
            using (var w = new Utf8JsonWriter(outMs))
            {
                w.WriteStartObject();
                foreach (JsonProperty prop in root.EnumerateObject())
                {
                    if (!string.Equals(prop.Name, "info", StringComparison.Ordinal))
                    {
                        prop.WriteTo(w);
                        continue;
                    }
                    w.WritePropertyName("info");
                    w.WriteStartObject();
                    foreach (JsonProperty ip in infoEl.EnumerateObject())
                    {
                        if (ip.Name is "SourceLine" or "SourceColumn") continue;
                        ip.WriteTo(w);
                    }
                    w.WriteNumber("SourceLine", loc.Value.Line);
                    w.WriteNumber("SourceColumn", loc.Value.Character);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(outMs.ToArray());
        }
        catch
        {
            return replyJson;
        }
    }

    string? ResolveInspectSourcePath(string sourcePath, string sessionId)
    {
        if (Path.IsPathRooted(sourcePath))
            return File.Exists(sourcePath) ? sourcePath : null;

        if (_sessions.TryGetValue(sessionId, out SessionRecord? rec) && !string.IsNullOrWhiteSpace(rec.Uri))
        {
            string? sessionFile = AwAuiLanguageService.TryGetLocalPath(rec.Uri);
            if (!string.IsNullOrEmpty(sessionFile))
            {
                ProjectContext? proj = _languageService.Workspace.GetOrLoadProjectForFile(sessionFile);
                if (proj is not null && !string.IsNullOrEmpty(proj.ProjectDir))
                {
                    string fromProj = Path.Combine(proj.ProjectDir, sourcePath);
                    if (File.Exists(fromProj)) return Path.GetFullPath(fromProj);
                }

                string? dir = Path.GetDirectoryName(sessionFile);
                while (!string.IsNullOrEmpty(dir))
                {
                    string candidate = Path.Combine(dir!, sourcePath);
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                    dir = Path.GetDirectoryName(dir);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(_languageService.WorkspaceRoot))
        {
            string fromRoot = Path.Combine(_languageService.WorkspaceRoot!, sourcePath);
            if (File.Exists(fromRoot)) return Path.GetFullPath(fromRoot);
        }

        return null;
    }

    public async Task<string> ApplyLiveEditAsync(string uri, string? textOverride, CancellationToken ct, string sessionId = "default")
    {
        if (_workerSession is null || !_workerSession.IsOpen)
        {
            return await OpenPreviewAsync(uri, variantId: null, ct, sessionId, textOverride, disableProjectCode: false).ConfigureAwait(false);
        }

        string? filePath = AwAuiLanguageService.TryGetLocalPath(uri) ?? (File.Exists(uri) ? uri : null);
        if (string.IsNullOrEmpty(filePath))
            return JsonSerializer.Serialize(new { type = "error", error = "Invalid file URI." });

        string content = textOverride ?? (File.Exists(filePath!) ? await File.ReadAllTextAsync(filePath!, ct).ConfigureAwait(false) : string.Empty);
        ProjectContext? project = _languageService.Workspace.GetOrLoadProjectForFile(filePath);
        string id = Guid.NewGuid().ToString("N");

        // L1 Fast Style Patch (<10ms)
        if (filePath!.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
        {
            bool isSidecarScoped = filePath.EndsWith(".awaui.css", StringComparison.OrdinalIgnoreCase);
            bool isSidecarGlobal = filePath.EndsWith(".awaui.global.css", StringComparison.OrdinalIgnoreCase);
            if ((isSidecarScoped || isSidecarGlobal) && project is not null)
            {
                string awauiPath = isSidecarScoped
                    ? filePath.Substring(0, filePath.Length - 4)
                    : filePath.Substring(0, filePath.Length - 11);
                string fullType = project.ResolveComponentFullTypeName(awauiPath);
                string finalCss = isSidecarScoped
                    ? AwAUI.Markup.Compiler.Styles.ScopedCss.Rewrite(content, AwAUI.Markup.Compiler.Styles.ScopedCss.ScopeAttributeFor(fullType))
                    : content;
                string sidecarCmd = JsonSerializer.Serialize(new
                {
                    id,
                    sessionId,
                    cmd = "stylePatch",
                    key = fullType,
                    css = finalCss,
                    isAppStyleSheet = false,
                    componentTypeName = fullType,
                    isGlobalComponentStyle = isSidecarGlobal,
                });
                return await SendWorkerRequestAsync(id, sidecarCmd, ct).ConfigureAwait(false);
            }
            return await SendStylePatchToSessionAsync(sessionId, id, $"preview:{Path.GetFileName(filePath)}", content, isApp: false, ct).ConfigureAwait(false);
        }

        // Pure C# live preview update (in-memory Roslyn recompile -> fresh collectible ALC mountBytes)
        if (filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            HotPatchCompileResult csCompiled = HotPatchCompiler.CompileStandaloneCSharpPreview(content, filePath, project);
            if (!csCompiled.Ok || csCompiled.DllBytes is null || csCompiled.TargetTypeName is null)
            {
                bool hasBuiltTarget = project is not null
                    && !string.IsNullOrEmpty(project.TargetPath)
                    && File.Exists(project.TargetPath);
                if (hasBuiltTarget && File.Exists(filePath))
                {
                    try
                    {
                        string onDisk = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
                        if (string.Equals(onDisk, content, StringComparison.Ordinal))
                        {
                            return await OpenPreviewAsync(uri, variantId: null, ct, sessionId, content, disableProjectCode: false).ConfigureAwait(false);
                        }
                    }
                    catch { }
                }
                return JsonSerializer.Serialize(new { type = "compileError", error = csCompiled.Error });
            }

            _sessions[sessionId] = new SessionRecord
            {
                Uri = uri,
                ComponentType = csCompiled.TargetTypeName,
                IsStandalone = true,
                DisableProjectCode = false,
            };

            if (!string.IsNullOrEmpty(csCompiled.TailwindCss) && !string.IsNullOrEmpty(csCompiled.TailwindKey))
            {
                await SendStylePatchToSessionAsync(sessionId, id + "_tw", csCompiled.TailwindKey!, csCompiled.TailwindCss!, isApp: true, ct).ConfigureAwait(false);
            }

            string? probeDir = !string.IsNullOrEmpty(project?.TargetPath)
                ? Path.GetDirectoryName(project!.TargetPath)
                : Path.GetDirectoryName(filePath);

            string mountBytesCmd = JsonSerializer.Serialize(new
            {
                id,
                sessionId,
                cmd = "mountBytes",
                dllBase64 = Convert.ToBase64String(csCompiled.DllBytes),
                pdbBase64 = csCompiled.PdbBytes is { Length: > 0 } ? Convert.ToBase64String(csCompiled.PdbBytes) : null,
                componentType = csCompiled.TargetTypeName,
                probeDirectory = probeDir,
                referencePaths = project?.RuntimeReferencePaths,
            });
            return await SendWorkerRequestAsync(id, mountBytesCmd, ct).ConfigureAwait(false);
        }

        if (!_sessions.TryGetValue(sessionId, out SessionRecord? rec))
            return await OpenPreviewAsync(uri, variantId: null, ct, sessionId, content).ConfigureAwait(false);

        // After a fallback, use the editor buffer even when the file has already been saved.
        // Reopening a built project would otherwise load its stale on-disk assembly.
        if (rec.IsStandalone)
        {
            var standalone = HotPatchCompiler.CompileStandalonePreview(content, filePath, project, rec.DisableProjectCode);
            if (!standalone.Ok) return JsonSerializer.Serialize(new { type = "compileError", error = standalone.Error });
            return await MountStandaloneAsync(standalone, uri, filePath, project, sessionId, id, null, rec.DisableProjectCode, ct).ConfigureAwait(false);
        }

        var (compiled, remount) = HotPatchCompiler.CompilePreviewEdit(content, filePath, project);
        if (!compiled.Ok || compiled.DllBytes is null || compiled.TargetTypeName is null)
        {
            return JsonSerializer.Serialize(new { type = "compileError", error = compiled.Error });
        }

        if (remount)
            return await MountStandaloneAsync(compiled, uri, filePath, project, sessionId, id, null, false, ct).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(compiled.TailwindCss) && !string.IsNullOrEmpty(compiled.TailwindKey))
        {
            await SendStylePatchToSessionAsync(sessionId, id + "_tw", compiled.TailwindKey!, compiled.TailwindCss!, isApp: true, ct).ConfigureAwait(false);
        }

        string patchCmd = JsonSerializer.Serialize(new
        {
            id,
            sessionId,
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

    async Task CloseSessionAsync(string sessionId, CancellationToken ct)
    {
        _sessions.TryRemove(sessionId, out _);
        if (_workerSession is { IsOpen: true })
        {
            string id = Guid.NewGuid().ToString("N");
            string cmd = JsonSerializer.Serialize(new { id, sessionId, cmd = "closeSession" });
            await SendWorkerRequestAsync(id, cmd, ct).ConfigureAwait(false);
        }
        if (_sessions.IsEmpty)
        {
            StopWorker();
        }
    }

    Task<string> SendStylePatchToSessionAsync(string sessionId, string id, string key, string css, bool isApp, CancellationToken ct)
    {
        string cmd = JsonSerializer.Serialize(new
        {
            id,
            sessionId,
            cmd = "stylePatch",
            key,
            css,
            isAppStyleSheet = isApp,
        });
        return SendWorkerRequestAsync(id, cmd, ct);
    }

    async Task<bool> EnsureWorkerConnectedAsync(CancellationToken ct)
    {
        if (_workerSession is { IsOpen: true }) return true;

        TaskCompletionSource<bool> readyTcs;
        bool startedNew = false;
        lock (_workerLock)
        {
            if (_workerSession is { IsOpen: true }) return true;

            // Coalesce concurrent callers waiting on an already-spawning worker process.
            if (_workerProcess is not null && !_workerProcess.HasExited && _workerReady is not null && !_workerReady.Task.IsCompleted)
            {
                readyTcs = _workerReady;
            }
            else
            {
                if (!_hub.IsRunning) _hub.Start();

                string? workerPath = ResolvePreviewWorkerPath();
                if (string.IsNullOrEmpty(workerPath)) return false;

                // Clean up any stale exited process before spawning a new one
                if (_workerProcess is not null)
                {
                    try { if (!_workerProcess.HasExited) _workerProcess.Kill(entireProcessTree: true); } catch { }
                    try { _workerProcess.Dispose(); } catch { }
                    _workerProcess = null;
                }

                _workerReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                readyTcs = _workerReady;

                var psi = new ProcessStartInfo(ResolveDotnetExecutable())
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add(workerPath!);
                psi.ArgumentList.Add("--connect");
                psi.ArgumentList.Add(_hub.EndpointUrl);
                psi.ArgumentList.Add("--parent-pid");
                psi.ArgumentList.Add(Environment.ProcessId.ToString());
                _workerProcess = Process.Start(psi);
                if (_workerProcess is null)
                {
                    _workerReady.TrySetResult(false);
                    return false;
                }
                startedNew = true;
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
            bool ok = await readyTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!ok && startedNew)
                StopWorker();
            return ok;
        }
        catch
        {
            if (startedNew)
                StopWorker();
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
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.PreviewWorker", "bin", "Debug", "net10.0", "awaui-preview.dll")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.PreviewWorker", "bin", "Release", "net11.0", "awaui-preview.dll")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.PreviewWorker", "bin", "Release", "net10.0", "awaui-preview.dll")),
        };

        foreach (string c in candidates)
            if (File.Exists(c)) return c;
        return null;
    }

    static string ResolveDotnetExecutable()
    {
        string? procPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(procPath) && File.Exists(procPath))
        {
            string fileName = Path.GetFileNameWithoutExtension(procPath);
            if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase))
                return procPath;
        }
        return "dotnet";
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
            w.WriteRawValue(string.IsNullOrWhiteSpace(rawResultJson) ? "null" : rawResultJson, skipInputValidation: false);
            w.WriteEndObject();
        }, ct);

    public void Dispose()
    {
        _sessions.Clear();
        StopWorker();
        _hub.Dispose();
    }
}
