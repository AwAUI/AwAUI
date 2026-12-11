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
    public sealed class AwAuiLanguageClient : ILanguageClient, ILanguageClientCustomMessage2
    {
        Process? _process;
        JsonRpc? _rpc;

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
            (string fileName, string args) = AwAuiRpcService.Instance.ResolveLspCommand();
            var psi = new ProcessStartInfo(fileName, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            Process? proc = Process.Start(psi);
            if (proc is null)
                return Task.FromResult<Connection?>(null);

            proc.ErrorDataReceived += (_, _) => { };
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

        public Task OnServerInitializedAsync() => Task.CompletedTask;

        public Task<InitializationFailureContext?> OnServerInitializeFailedAsync(ILanguageClientInitializationInfo initializationState)
        {
            var ctx = new InitializationFailureContext
            {
                FailureMessage = $"AwAUI Language Server failed to initialize: {initializationState.StatusMessage}. Ensure .NET 11 runtime is installed.",
            };
            return Task.FromResult<InitializationFailureContext?>(ctx);
        }

        public Task AttachForCustomMessageAsync(JsonRpc rpc)
        {
            _rpc = rpc;
            AwAuiRpcService.Instance.AttachLspRpc(rpc);
            rpc.Disconnected += (_, _) => AwAuiRpcService.Instance.DetachLspRpc(rpc);
            return Task.CompletedTask;
        }
    }
}
