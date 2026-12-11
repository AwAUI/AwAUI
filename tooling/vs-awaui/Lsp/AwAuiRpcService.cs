using System;
using System.Collections.Concurrent;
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
        Process? _fallbackProc;
        Stream? _fallbackStdin;
        int _nextId;
        string? _workspaceRoot;
        string? _customLspPath;

        private AwAuiRpcService() { }

        public void Configure(string? workspaceRoot, string? customLspPath)
        {
            if (!string.IsNullOrWhiteSpace(workspaceRoot)) _workspaceRoot = workspaceRoot;
            if (customLspPath is not null) _customLspPath = customLspPath;
        }

        public void AttachLspRpc(JsonRpc rpc)
        {
            _attachedLspRpc = rpc;
        }

        public void DetachLspRpc(JsonRpc rpc)
        {
            if (ReferenceEquals(_attachedLspRpc, rpc))
                _attachedLspRpc = null;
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
                string dbg = Path.Combine(_workspaceRoot!, "src", "tools", "AwAUI.LanguageServer", "bin", "Debug", "net11.0", "awaui-lsp.dll");
                if (File.Exists(dbg)) return ("dotnet", $"\"{dbg}\"");
                string rel = Path.Combine(_workspaceRoot!, "src", "tools", "AwAUI.LanguageServer", "bin", "Release", "net11.0", "awaui-lsp.dll");
                if (File.Exists(rel)) return ("dotnet", $"\"{rel}\"");
            }

            return ("awaui-lsp", string.Empty);
        }

        public static string ToFileUri(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return string.Empty;
            if (filePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return filePath;
            try
            {
                return new Uri(Path.GetFullPath(filePath)).AbsoluteUri;
            }
            catch
            {
                return "file:///" + filePath.Replace('\\', '/').TrimStart('/');
            }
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
            return InvokeObjectAsync("awaui/preview/close", new JObject { ["sessionId"] = sessionId }, ct);
        }

        // ------------------------------------------------------------------
        // F5 Debug Hot Reload RPCs
        // ------------------------------------------------------------------

        public Task<JObject?> StartHotReloadAsync(CancellationToken ct = default) =>
            InvokeObjectAsync("awaui/hotReload/start", new JObject(), ct);

        public Task<JObject?> GetHotReloadStatusAsync(CancellationToken ct = default) =>
            InvokeObjectAsync("awaui/hotReload/status", new JObject(), ct);

        public Task<JObject?> ApplyHotReloadFileAsync(string filePath, string? textOverride = null, CancellationToken ct = default)
        {
            var payload = new JObject { ["uri"] = ToFileUri(filePath) };
            if (textOverride is not null) payload["text"] = textOverride;
            return InvokeObjectAsync("awaui/hotReload/applyFile", payload, ct);
        }

        // ------------------------------------------------------------------
        // Transport
        // ------------------------------------------------------------------

        public async Task<JObject?> InvokeObjectAsync(string method, JObject @params, CancellationToken ct = default)
        {
            JsonRpc? attached = _attachedLspRpc;
            if (attached is not null && !attached.IsDisposed)
            {
                try
                {
                    JToken? token = await attached.InvokeWithParameterObjectAsync<JToken?>(method, @params, ct).ConfigureAwait(false);
                    return token as JObject;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Fall through to managed daemon if LSP channel was just recycled
                }
            }

            if (!await EnsureFallbackDaemonAsync(ct).ConfigureAwait(false))
                return new JObject { ["type"] = "error", ["error"] = "Failed to start awaui-lsp server. Ensure .NET 11 runtime is installed." };

            JToken? raw = await SendFallbackRequestAsync(method, @params, ct).ConfigureAwait(false);
            return raw as JObject;
        }

        async Task<bool> EnsureFallbackDaemonAsync(CancellationToken ct)
        {
            if (_fallbackProc is not null && !_fallbackProc.HasExited && _fallbackStdin is not null)
                return true;

            await _fallbackGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_fallbackProc is not null && !_fallbackProc.HasExited && _fallbackStdin is not null)
                    return true;

                (string fileName, string args) = ResolveLspCommand();
                var psi = new ProcessStartInfo(fileName, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                if (!string.IsNullOrWhiteSpace(_workspaceRoot) && Directory.Exists(_workspaceRoot))
                    psi.WorkingDirectory = _workspaceRoot!;

                Process? proc = Process.Start(psi);
                if (proc is null) return false;

                proc.ErrorDataReceived += (_, _) => { };
                proc.BeginErrorReadLine();

                _fallbackProc = proc;
                _fallbackStdin = proc.StandardInput.BaseStream;

                _ = Task.Run(() => ReadFallbackStdoutLoopAsync(proc.StandardOutput.BaseStream));

                var initParams = new JObject
                {
                    ["processId"] = Process.GetCurrentProcess().Id,
                    ["rootUri"] = string.IsNullOrWhiteSpace(_workspaceRoot) ? null : ToFileUri(_workspaceRoot!),
                };
                await SendFallbackRequestAsync("initialize", initParams, ct).ConfigureAwait(false);
                await SendFallbackNotificationAsync("initialized", new JObject(), ct).ConfigureAwait(false);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                _fallbackGate.Release();
            }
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

            await WriteFrameAsync(envelope.ToString(Formatting.None), ct).ConfigureAwait(false);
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
            if (stdin is null) return;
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

        async Task ReadFallbackStdoutLoopAsync(Stream stdout)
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
                foreach (var kv in _pending)
                    kv.Value.TrySetResult(new JObject { ["type"] = "error", ["error"] = "awaui-lsp exited." });
                _pending.Clear();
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

        public void Dispose()
        {
            try
            {
                if (_fallbackProc is not null && !_fallbackProc.HasExited)
                    _fallbackProc.Kill();
            }
            catch { }
            _fallbackProc?.Dispose();
            _fallbackProc = null;
            _fallbackStdin = null;
        }
    }
}
