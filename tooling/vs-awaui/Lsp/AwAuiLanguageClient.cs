using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;
using StreamJsonRpc;

namespace AwAUI.VisualStudio.Lsp
{
    /// <summary>
    /// Native Visual Studio LSP 3.17 client for <c>.awaui</c> files, backed by the shared <c>awaui-lsp.dll</c>.
    /// Exposes the live <see cref="JsonRpc"/> channel via <see cref="ILanguageClientCustomMessage2"/> so
    /// Live Preview and F5 Hot Reload share the exact same Roslyn workspace process!
    /// </summary>
    [ContentType(AwAuiContentType.Name)]
    [Export(typeof(ILanguageClient))]
    public sealed class AwAuiLanguageClient : ILanguageClient, ILanguageClientCustomMessage2, IDisposable
    {
        readonly Queue<string> _recentStderr = new Queue<string>();
        Process? _process;
        JsonRpc? _rpc;
        bool _disposed;

        public string Name => "AwAUI Language Server";

        public IEnumerable<string>? ConfigurationSections => null;

        public object? InitializationOptions => null;

        public IEnumerable<string> FilesToWatch => new[]
        {
            "**/*.awaui",
            "**/*.awaui.cs",
            "**/*.awaui.css",
            "**/*.awaui.global.css",
            "**/*.css",
            "**/*.csproj",
        };

        public bool ShowNotificationOnInitializeFailed => true;

        public object? MiddleLayer => null;

        public object? CustomMessageTarget => null;

        public event AsyncEventHandler<EventArgs>? StartAsync;
        public event AsyncEventHandler<EventArgs>? StopAsync;

        public Task<Connection?> ActivateAsync(CancellationToken token)
        {
            TerminateProcess();
            AwAuiRpcService.Instance.NotifyLspStarting();
            (string fileName, string args) = AwAuiRpcService.Instance.ResolveLspCommand();
            AwAuiOutputLog.Info("LSP", $"Activating AwAUI Language Server: {fileName} {args} (cwd={AwAuiRpcService.Instance.WorkspaceRoot ?? "<default>"})");
            var psi = new ProcessStartInfo(fileName, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            AwAuiRpcService.StripVisualStudioMsBuildEnv(psi);

            string? workspaceRoot = AwAuiRpcService.Instance.WorkspaceRoot;
            if (!string.IsNullOrWhiteSpace(workspaceRoot) && Directory.Exists(workspaceRoot))
                psi.WorkingDirectory = workspaceRoot!;

            Process? proc;
            try
            {
                proc = Process.Start(psi);
            }
            catch (Exception ex)
            {
                AwAuiOutputLog.Error("LSP", $"Failed to start AwAUI Language Server ({fileName} {args})", ex);
                AwAuiRpcService.Instance.NotifyLspStartFailed();
                return Task.FromResult<Connection?>(null);
            }

            if (proc is null)
            {
                AwAuiRpcService.Instance.NotifyLspStartFailed();
                return Task.FromResult<Connection?>(null);
            }

            proc.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                AwAuiOutputLog.Warn("LSP-stderr", e.Data);
                lock (_recentStderr)
                {
                    _recentStderr.Enqueue(e.Data);
                    while (_recentStderr.Count > 12) _recentStderr.Dequeue();
                }
            };
            proc.BeginErrorReadLine();
            _process = proc;

            var connection = new Connection(proc.StandardOutput.BaseStream, proc.StandardInput.BaseStream);
            return Task.FromResult<Connection?>(connection);
        }

        public async Task OnLoadedAsync()
        {
            if (StartAsync is not null)
                await StartAsync.InvokeAsync(this, EventArgs.Empty).ConfigureAwait(false);
        }

        public Task OnServerInitializedAsync()
        {
            AwAuiOutputLog.Info("LSP", "AwAUI Language Server initialized.");
            return Task.CompletedTask;
        }

        public Task<InitializationFailureContext?> OnServerInitializeFailedAsync(ILanguageClientInitializationInfo initializationState)
        {
            AwAuiRpcService.Instance.NotifyLspStartFailed();
            TerminateProcess();
            string stderrSummary;
            lock (_recentStderr)
            {
                stderrSummary = _recentStderr.Count > 0 ? " | " + string.Join(" ; ", _recentStderr) : string.Empty;
            }
            string failure = $"AwAUI Language Server failed to initialize: {initializationState.StatusMessage}{stderrSummary}. Ensure .NET 10 or .NET 11 runtime is installed.";
            AwAuiOutputLog.Error("LSP", failure);
            var ctx = new InitializationFailureContext
            {
                FailureMessage = failure,
            };
            return Task.FromResult<InitializationFailureContext?>(ctx);
        }

        public Task AttachForCustomMessageAsync(JsonRpc rpc)
        {
            _rpc = rpc;
            AwAuiRpcService.Instance.AttachLspRpc(rpc);
            rpc.Disconnected += (_, _) =>
            {
                AwAuiRpcService.Instance.DetachLspRpc(rpc);
                _ = Task.Run(TerminateProcess);
            };
            return Task.CompletedTask;
        }

        public async Task RequestStopAsync()
        {
            if (StopAsync is not null)
            {
                try
                {
                    await StopAsync.InvokeAsync(this, EventArgs.Empty).ConfigureAwait(false);
                }
                catch { }
            }
            TerminateProcess();
        }

        void TerminateProcess()
        {
            Process? proc = Interlocked.Exchange(ref _process, null);
            if (proc is null) return;
            try
            {
                if (!proc.HasExited)
                {
                    if (!proc.WaitForExit(300))
                        proc.Kill();
                }
            }
            catch { }
            finally
            {
                try { proc.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            JsonRpc? rpc = Interlocked.Exchange(ref _rpc, null);
            if (rpc is not null)
                AwAuiRpcService.Instance.DetachLspRpc(rpc);
            TerminateProcess();
        }
    }
}
