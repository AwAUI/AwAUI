using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StreamJsonRpc;

namespace AwAUI.VisualStudio.Lsp
{
    /// <summary>
    /// Shared RPC client for custom <c>awaui/preview/*</c> and <c>awaui/hotReload/*</c> requests.
    /// Automatically reuses the active <see cref="AwAuiLanguageClient"/> <see cref="JsonRpc"/> channel when attached,
    /// and transparently falls back to a managed <c>awaui-lsp.dll</c> daemon if Preview or F5 starts first.
    /// </summary>
    public sealed class AwAuiRpcService : IDisposable
    {
        public static AwAuiRpcService Instance { get; } = new AwAuiRpcService();

        readonly SemaphoreSlim _fallbackGate = new SemaphoreSlim(1, 1);
        readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        readonly ConcurrentDictionary<int, TaskCompletionSource<JToken?>> _pending = new ConcurrentDictionary<int, TaskCompletionSource<JToken?>>();

        volatile JsonRpc? _attachedLspRpc;
        volatile TaskCompletionSource<bool>? _lspAttachWaiter;
        Process? _fallbackProc;
        Stream? _fallbackStdin;
        int _nextId;
        string? _workspaceRoot;
        string? _customLspPath;
        string? _lastFallbackStderr;

        private AwAuiRpcService() { }

        public string? WorkspaceRoot => _workspaceRoot;

        /// <summary>
        /// Raised when Visual Studio's native LSP channel attaches after a fallback daemon was active,
        /// allowing active preview sessions and hot reload monitors to re-register on the shared process.
        /// </summary>
        public event Action? RpcChannelReattached;

        public void Configure(string? workspaceRoot, string? customLspPath)
        {
            if (!string.IsNullOrWhiteSpace(workspaceRoot)) _workspaceRoot = workspaceRoot;
            if (customLspPath is not null)
            {
                bool changed = !string.Equals(_customLspPath, customLspPath, StringComparison.Ordinal);
                _customLspPath = customLspPath;
                if (changed)
                    StopFallbackDaemon();
            }
        }

        public void NotifyLspStarting()
        {
            _lspAttachWaiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void NotifyLspStartFailed()
        {
            _lspAttachWaiter?.TrySetResult(false);
        }

        public void AttachLspRpc(JsonRpc rpc)
        {
            _attachedLspRpc = rpc;
            _lspAttachWaiter?.TrySetResult(true);
            AwAuiOutputLog.Info("LSP", "Attached to Visual Studio native LSP JsonRpc channel.");

            // Prevent split-brain process leak: terminate any fallback daemon that started before LSP attached.
            if (StopFallbackDaemon())
            {
                AwAuiOutputLog.Info("LSP", "Stopped fallback awaui-lsp daemon; reattaching active sessions to native LSP channel.");
                Action? handler = RpcChannelReattached;
                if (handler is not null)
                {
                    _ = Task.Run(() =>
                    {
                        try { handler(); } catch { }
                    });
                }
            }
        }

        public void DetachLspRpc(JsonRpc rpc)
        {
            if (ReferenceEquals(_attachedLspRpc, rpc))
            {
                _attachedLspRpc = null;
                AwAuiOutputLog.Warn("LSP", "Detached from Visual Studio native LSP JsonRpc channel.");
            }
        }

        bool HasActiveChannel()
        {
            if (_attachedLspRpc is { IsDisposed: false }) return true;
            Process? proc = _fallbackProc;
            try
            {
                return proc is not null && !proc.HasExited && _fallbackStdin is not null;
            }
            catch
            {
                return false;
            }
        }

        public static string? ResolveBundledServerDirectory()
        {
            string? extDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(extDir)) return null;
            string serverDir = Path.Combine(extDir!, "server");
            return Directory.Exists(serverDir) ? serverDir : null;
        }

        public static string? ResolveStartupHookPath()
        {
            string? serverDir = ResolveBundledServerDirectory();
            if (!string.IsNullOrEmpty(serverDir))
            {
                string bundled = Path.Combine(serverDir!, "AwAUI.HotReload.Agent.dll");
                if (File.Exists(bundled)) return bundled;
            }
            return null;
        }

        public (string FileName, string Arguments) ResolveLspCommand()
        {
            if (!string.IsNullOrWhiteSpace(_customLspPath) && File.Exists(_customLspPath))
            {
                return _customLspPath!.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    ? ("dotnet", $"\"{_customLspPath}\"")
                    : (_customLspPath!, string.Empty);
            }

            string? serverDir = ResolveBundledServerDirectory();
            if (!string.IsNullOrEmpty(serverDir))
            {
                string dll = Path.Combine(serverDir!, "awaui-lsp.dll");
                if (File.Exists(dll)) return ("dotnet", $"\"{dll}\"");
                string exe = Path.Combine(serverDir!, "awaui-lsp.exe");
                if (File.Exists(exe)) return (exe, string.Empty);
            }

            if (!string.IsNullOrWhiteSpace(_workspaceRoot))
            {
                string dbg11 = Path.Combine(_workspaceRoot!, "src", "tools", "AwAUI.LanguageServer", "bin", "Debug", "net11.0", "awaui-lsp.dll");
                if (File.Exists(dbg11)) return ("dotnet", $"\"{dbg11}\"");
                string dbg10 = Path.Combine(_workspaceRoot!, "src", "tools", "AwAUI.LanguageServer", "bin", "Debug", "net10.0", "awaui-lsp.dll");
                if (File.Exists(dbg10)) return ("dotnet", $"\"{dbg10}\"");
                string rel11 = Path.Combine(_workspaceRoot!, "src", "tools", "AwAUI.LanguageServer", "bin", "Release", "net11.0", "awaui-lsp.dll");
                if (File.Exists(rel11)) return ("dotnet", $"\"{rel11}\"");
                string rel10 = Path.Combine(_workspaceRoot!, "src", "tools", "AwAUI.LanguageServer", "bin", "Release", "net10.0", "awaui-lsp.dll");
                if (File.Exists(rel10)) return ("dotnet", $"\"{rel10}\"");
            }

            return ("awaui-lsp", string.Empty);
        }

        public static string ToFileUri(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return string.Empty;
            if (filePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(filePath, UriKind.Absolute, out Uri? existingUri)
                && existingUri.IsFile)
            {
                return existingUri.AbsoluteUri;
            }

            string fullPath = Path.GetFullPath(filePath);
            return new Uri(fullPath).AbsoluteUri;
        }

        // ------------------------------------------------------------------
        // Preview RPCs (supports multi-tab sessionId + WPF Design Surface)
        // ------------------------------------------------------------------

        public Task<JObject?> OpenPreviewAsync(
            string sessionId,
            string filePath,
            string? variantId = null,
            string? textOverride = null,
            bool disableProjectCode = false,
            CancellationToken ct = default)
        {
            var payload = new JObject
            {
                ["sessionId"] = sessionId,
                ["uri"] = ToFileUri(filePath),
                ["disableProjectCode"] = disableProjectCode,
            };
            if (!string.IsNullOrEmpty(variantId)) payload["variantId"] = variantId;
            if (textOverride is not null) payload["text"] = textOverride;
            return InvokeObjectAsync("awaui/preview/open", payload, ct);
        }

        public Task<JObject?> UpdatePreviewAsync(string sessionId, string filePath, string text, CancellationToken ct = default)
        {
            var payload = new JObject
            {
                ["sessionId"] = sessionId,
                ["uri"] = ToFileUri(filePath),
                ["text"] = text,
            };
            return InvokeObjectAsync("awaui/preview/update", payload, ct);
        }

        public Task<JObject?> SendPreviewCommandAsync(string sessionId, JObject command, CancellationToken ct = default)
        {
            command["sessionId"] = sessionId;
            return InvokeObjectAsync("awaui/preview/command", command, ct);
        }

        public Task<JObject?> ClosePreviewSessionAsync(string sessionId, CancellationToken ct = default)
        {
            if (!HasActiveChannel())
                return Task.FromResult<JObject?>(null);
            return InvokeObjectAsync("awaui/preview/close", new JObject { ["sessionId"] = sessionId }, ct);
        }

        // ------------------------------------------------------------------
        // F5 Debug Hot Reload RPCs
        // ------------------------------------------------------------------

        public Task<JObject?> StartHotReloadAsync(CancellationToken ct = default) =>
            InvokeObjectAsync("awaui/hotReload/start", new JObject(), ct);

        public Task<JObject?> StopHotReloadAsync(CancellationToken ct = default)
        {
            if (!HasActiveChannel())
                return Task.FromResult<JObject?>(null);
            return InvokeObjectAsync("awaui/hotReload/stop", new JObject(), ct);
        }

        public Task<JObject?> GetHotReloadStatusAsync(CancellationToken ct = default) =>
            InvokeObjectAsync("awaui/hotReload/status", new JObject(), ct);

        public Task<JObject?> ApplyHotReloadFileAsync(string filePath, string? textOverride = null, CancellationToken ct = default)
        {
            var payload = new JObject { ["uri"] = ToFileUri(filePath) };
            if (textOverride is not null) payload["text"] = textOverride;
            return InvokeObjectAsync("awaui/hotReload/applyFile", payload, ct);
        }

        // ------------------------------------------------------------------
        // Navigation RPCs (.awaui <-> generated .awaui.g.cs <-> .awaui.cs)
        // ------------------------------------------------------------------

        public Task<JObject?> ToggleViewAsync(
            string filePath,
            int line,
            int character,
            string? textOverride = null,
            string? target = null,
            CancellationToken ct = default)
        {
            var payload = new JObject
            {
                ["uri"] = ToFileUri(filePath),
                ["position"] = new JObject
                {
                    ["line"] = Math.Max(0, line),
                    ["character"] = Math.Max(0, character),
                },
            };
            if (textOverride is not null) payload["text"] = textOverride;
            if (!string.IsNullOrWhiteSpace(target)) payload["target"] = target;
            return InvokeObjectAsync("awaui/navigate/toggleView", payload, ct);
        }

        // ------------------------------------------------------------------
        // Transport
        // ------------------------------------------------------------------

        public async Task<JObject?> InvokeObjectAsync(string method, JObject @params, CancellationToken ct = default)
        {
            if (_attachedLspRpc is null && _lspAttachWaiter is { } waiter && !waiter.Task.IsCompleted)
            {
                // Wait for VS's native LSP client to finish cold-start attaching so Preview + IntelliSense share one process.
                await Task.WhenAny(waiter.Task, Task.Delay(8000, ct)).ConfigureAwait(false);
            }

            JsonRpc? attached = _attachedLspRpc;
            if (attached is not null && !attached.IsDisposed)
            {
                (bool handled, JObject? result) = await InvokeOnAttachedAsync(attached, method, @params, ct).ConfigureAwait(false);
                if (handled)
                    return result;
            }

            if (!await EnsureFallbackStartedAsync(ct).ConfigureAwait(false))
            {
                // Native LSP may have finished attaching while waiting on _fallbackGate.
                attached = _attachedLspRpc;
                if (attached is not null && !attached.IsDisposed)
                {
                    (bool handled, JObject? result) = await InvokeOnAttachedAsync(attached, method, @params, ct).ConfigureAwait(false);
                    if (handled)
                        return result;
                }
                string detail = string.IsNullOrWhiteSpace(_lastFallbackStderr)
                    ? "Ensure .NET 10 or .NET 11 runtime is installed."
                    : _lastFallbackStderr!.Trim();
                AwAuiOutputLog.Error("RPC", $"{method} failed: could not start awaui-lsp server. {detail}");
                return new JObject { ["type"] = "error", ["error"] = $"Failed to start awaui-lsp server. {detail}" };
            }

            JToken? raw = await SendFallbackRequestAsync(method, @params, ct).ConfigureAwait(false);
            return raw as JObject;
        }

        async Task<(bool Handled, JObject? Result)> InvokeOnAttachedAsync(JsonRpc attached, string method, JObject @params, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                // Convert JObject/JToken tree to plain CLR Dictionary/List/primitives so both
                // SystemTextJsonFormatter (VS 17.12+ / VS 2026) and JsonMessageFormatter (Newtonsoft.Json)
                // serialize identical JSON objects instead of turning JValue (IEnumerable<JToken>) into [].
                object? clrParams = ToPlainClrValue(@params);
                object? raw = await attached.InvokeWithParameterObjectAsync<object?>(method, clrParams, ct).ConfigureAwait(false);
                JObject? parsed = ConvertRpcResultToJObject(raw);
                sw.Stop();
                if (!string.Equals(method, "awaui/preview/command", StringComparison.Ordinal))
                    AwAuiOutputLog.Info("RPC", $"{method} (attached, {sw.ElapsedMilliseconds}ms) -> {parsed?["type"]?.ToString() ?? (parsed is null ? "null" : "ok")}");
                return (true, parsed);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (RemoteInvocationException ex)
            {
                sw.Stop();
                AwAuiOutputLog.Error("RPC", $"{method} remote error ({sw.ElapsedMilliseconds}ms): {ex.Message}");
                // Server-side RPC errors must NOT be treated as a transport disconnect or spawn a duplicate fallback daemon.
                return (true, new JObject
                {
                    ["type"] = "error",
                    ["error"] = ex.Message,
                });
            }
            catch (ConnectionLostException ex)
            {
                AwAuiOutputLog.Warn("RPC", $"{method} lost attached LSP connection: {ex.Message}");
                DetachLspRpc(attached);
                return (false, null);
            }
            catch (ObjectDisposedException ex)
            {
                AwAuiOutputLog.Warn("RPC", $"{method} attached LSP channel disposed: {ex.Message}");
                DetachLspRpc(attached);
                return (false, null);
            }
            catch (IOException ex)
            {
                AwAuiOutputLog.Warn("RPC", $"{method} attached LSP IO error: {ex.Message}");
                DetachLspRpc(attached);
                return (false, null);
            }
        }

        internal static object? ToPlainClrValue(JToken? token)
        {
            if (token is null) return null;
            switch (token.Type)
            {
                case JTokenType.Null:
                case JTokenType.Undefined:
                    return null;
                case JTokenType.Object:
                {
                    var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (JProperty prop in ((JObject)token).Properties())
                        dict[prop.Name] = ToPlainClrValue(prop.Value);
                    return dict;
                }
                case JTokenType.Array:
                {
                    var arr = (JArray)token;
                    var list = new List<object?>(arr.Count);
                    foreach (JToken item in arr)
                        list.Add(ToPlainClrValue(item));
                    return list;
                }
                case JTokenType.Boolean:
                    return token.Value<bool>();
                case JTokenType.Integer:
                    return token.Value<long>();
                case JTokenType.Float:
                    return token.Value<double>();
                case JTokenType.String:
                case JTokenType.Uri:
                case JTokenType.Guid:
                case JTokenType.Date:
                case JTokenType.TimeSpan:
                    return token.ToString();
                default:
                    return (token as JValue)?.Value;
            }
        }

        internal static JObject? ConvertRpcResultToJObject(object? raw)
        {
            if (raw is null) return null;
            if (raw is JObject jo) return jo;
            if (raw is JToken jt) return jt as JObject;
            if (raw is string str)
            {
                string trimmed = str.Trim();
                return trimmed.StartsWith("{", StringComparison.Ordinal) ? JToken.Parse(trimmed) as JObject : null;
            }

            Type rawType = raw.GetType();
            if (string.Equals(rawType.FullName, "System.Text.Json.JsonElement", StringComparison.Ordinal))
            {
                MethodInfo? getRawText = rawType.GetMethod("GetRawText", Type.EmptyTypes);
                string? rawJson = getRawText is not null ? getRawText.Invoke(raw, null) as string : raw.ToString();
                if (string.IsNullOrWhiteSpace(rawJson) || string.Equals(rawJson, "null", StringComparison.Ordinal))
                    return null;
                return JToken.Parse(rawJson!) as JObject;
            }

            return JToken.FromObject(raw) as JObject;
        }

        async Task<bool> EnsureFallbackStartedAsync(CancellationToken ct)
        {
            if (_attachedLspRpc is { IsDisposed: false })
                return false;

            if (IsFallbackAlive())
                return true;

            await _fallbackGate.WaitAsync(ct).ConfigureAwait(false);
            Process? proc = null;
            try
            {
                if (_attachedLspRpc is { IsDisposed: false })
                    return false;

                if (IsFallbackAlive())
                    return true;

                (string fileName, string args) = ResolveLspCommand();
                AwAuiOutputLog.Info("LSP", $"Starting fallback awaui-lsp daemon: {fileName} {args}");
                var psi = new ProcessStartInfo(fileName, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                StripVisualStudioMsBuildEnv(psi);
                if (!string.IsNullOrWhiteSpace(_workspaceRoot) && Directory.Exists(_workspaceRoot))
                    psi.WorkingDirectory = _workspaceRoot!;

                _lastFallbackStderr = null;
                proc = Process.Start(psi);
                if (proc is null) return false;

                var stderrBuf = new StringBuilder();
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    AwAuiOutputLog.Warn("LSP-stderr", e.Data.Trim());
                    lock (stderrBuf)
                    {
                        if (stderrBuf.Length < 1024)
                        {
                            if (stderrBuf.Length > 0) stderrBuf.Append(' ');
                            stderrBuf.Append(e.Data.Trim());
                            _lastFallbackStderr = stderrBuf.ToString();
                        }
                    }
                };
                proc.BeginErrorReadLine();

                _fallbackProc = proc;
                _fallbackStdin = proc.StandardInput.BaseStream;

                _ = Task.Run(() => ReadFallbackStdoutLoopAsync(proc.StandardOutput.BaseStream, proc));

                var initParams = new JObject
                {
                    ["processId"] = Process.GetCurrentProcess().Id,
                    ["rootUri"] = string.IsNullOrWhiteSpace(_workspaceRoot) ? null : ToFileUri(_workspaceRoot!),
                };
                using var initTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                initTimeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
                JToken? initReply = await SendFallbackRequestAsync("initialize", initParams, initTimeoutCts.Token).ConfigureAwait(false);
                if (initReply is JObject errObj && string.Equals(errObj["type"]?.ToString(), "error", StringComparison.Ordinal))
                {
                    CleanupFallbackProcess(proc);
                    return false;
                }
                await SendFallbackNotificationAsync("initialized", new JObject(), initTimeoutCts.Token).ConfigureAwait(false);

                // If native LSP attached while we were initializing, tear down fallback immediately.
                if (_attachedLspRpc is { IsDisposed: false })
                {
                    CleanupFallbackProcess(proc);
                    return false;
                }

                return true;
            }
            catch
            {
                if (proc is not null)
                    CleanupFallbackProcess(proc);
                else
                    StopFallbackDaemon();
                return false;
            }
            finally
            {
                _fallbackGate.Release();
            }
        }

        bool IsFallbackAlive()
        {
            Process? proc = _fallbackProc;
            try
            {
                return proc is not null && !proc.HasExited && _fallbackStdin is not null;
            }
            catch
            {
                return false;
            }
        }

        void CleanupFallbackProcess(Process proc)
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _fallbackProc, null, proc), proc))
                _fallbackStdin = null;

            try
            {
                if (!proc.HasExited)
                    proc.Kill();
            }
            catch { }
            finally
            {
                try { proc.Dispose(); } catch { }
            }
        }

        bool StopFallbackDaemon()
        {
            Process? proc = Interlocked.Exchange(ref _fallbackProc, null);
            _fallbackStdin = null;
            if (proc is null) return false;

            try
            {
                if (!proc.HasExited)
                    proc.Kill();
            }
            catch { }
            finally
            {
                try { proc.Dispose(); } catch { }
            }

            foreach (var kv in _pending)
            {
                if (_pending.TryRemove(kv.Key, out var tcs))
                    tcs.TrySetResult(new JObject { ["type"] = "error", ["error"] = "Fallback awaui-lsp stopped." });
            }
            return true;
        }

        async Task<JToken?> SendFallbackRequestAsync(string method, JObject @params, CancellationToken ct)
        {
            int id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<JToken?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;

            var envelope = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = @params,
            };

            using var reg = ct.Register(() =>
            {
                if (_pending.TryRemove(id, out var pendingTcs))
                    pendingTcs.TrySetCanceled(ct);
            });

            try
            {
                await WriteFrameAsync(envelope.ToString(Formatting.None), ct).ConfigureAwait(false);
            }
            catch
            {
                _pending.TryRemove(id, out _);
                throw;
            }
            return await tcs.Task.ConfigureAwait(false);
        }

        Task SendFallbackNotificationAsync(string method, JObject @params, CancellationToken ct)
        {
            var envelope = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = @params,
            };
            return WriteFrameAsync(envelope.ToString(Formatting.None), ct);
        }

        async Task WriteFrameAsync(string json, CancellationToken ct)
        {
            Stream? stdin = _fallbackStdin;
            if (stdin is null) throw new IOException("Fallback awaui-lsp process is not running.");
            byte[] body = Encoding.UTF8.GetBytes(json);
            byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");

            await _writeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await stdin.WriteAsync(header, 0, header.Length, ct).ConfigureAwait(false);
                await stdin.WriteAsync(body, 0, body.Length, ct).ConfigureAwait(false);
                await stdin.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        async Task ReadFallbackStdoutLoopAsync(Stream stdout, Process ownerProc)
        {
            try
            {
                while (true)
                {
                    int contentLength = await ReadContentLengthAsync(stdout).ConfigureAwait(false);
                    if (contentLength <= 0) break;

                    byte[] payload = new byte[contentLength];
                    int offset = 0;
                    while (offset < contentLength)
                    {
                        int n = await stdout.ReadAsync(payload, offset, contentLength - offset).ConfigureAwait(false);
                        if (n <= 0) return;
                        offset += n;
                    }

                    string text = Encoding.UTF8.GetString(payload);
                    JObject msg = JObject.Parse(text);
                    if (msg["id"] is JValue idVal && int.TryParse(idVal.ToString(), out int id))
                    {
                        if (_pending.TryRemove(id, out var tcs))
                        {
                            if (msg["error"] is JObject errObj)
                            {
                                tcs.TrySetResult(new JObject
                                {
                                    ["type"] = "error",
                                    ["error"] = errObj["message"]?.ToString() ?? errObj.ToString(),
                                });
                            }
                            else
                            {
                                tcs.TrySetResult(msg["result"]);
                            }
                        }
                    }
                }
            }
            catch
            {
                // Daemon exited
            }
            finally
            {
                if (ReferenceEquals(_fallbackProc, ownerProc))
                {
                    foreach (var kv in _pending)
                    {
                        if (_pending.TryRemove(kv.Key, out var tcs))
                            tcs.TrySetResult(new JObject { ["type"] = "error", ["error"] = "awaui-lsp exited." });
                    }
                }
            }
        }

        static async Task<int> ReadContentLengthAsync(Stream stream)
        {
            int contentLength = -1;
            var lineBuf = new MemoryStream(64);
            var b = new byte[1];
            while (true)
            {
                lineBuf.SetLength(0);
                bool any = false;
                while (true)
                {
                    int r = await stream.ReadAsync(b, 0, 1).ConfigureAwait(false);
                    if (r == 0) return any ? contentLength : -1;
                    any = true;
                    if (b[0] == (byte)'\n') break;
                    if (b[0] != (byte)'\r') lineBuf.WriteByte(b[0]);
                }
                string line = Encoding.ASCII.GetString(lineBuf.GetBuffer(), 0, (int)lineBuf.Length);
                if (line.Length == 0) break;
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(line.Substring("Content-Length:".Length).Trim(), out int len))
                        contentLength = len;
                }
            }
            return contentLength;
        }

        internal static void StripVisualStudioMsBuildEnv(ProcessStartInfo psi)
        {
            string[] varsToClear =
            {
                "MSBUILD_EXE_PATH",
                "MSBuildSDKsPath",
                "MSBuildExtensionsPath",
                "MSBuildExtensionsPath32",
                "MSBuildExtensionsPath64",
                "MSBuildLoadMicrosoftTargetsReadOnly",
                "MSBuildUserExtensionsPath",
                "VSToolsPath",
                "VisualStudioVersion",
            };
            foreach (string name in varsToClear)
                psi.EnvironmentVariables.Remove(name);
        }

        public void Dispose()
        {
            StopFallbackDaemon();
        }
    }
}
