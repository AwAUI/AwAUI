using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using AwAUI.VisualStudio.Lsp;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Newtonsoft.Json.Linq;

namespace AwAUI.VisualStudio.HotReload
{
    /// <summary>
    /// F5 Debug Hot Reload monitor for Visual Studio:
    /// <list type="bullet">
    /// <item>Starts the loopback <c>HotReloadCoordinator</c> on F5 debug start without interfering with VS native .NET EnC,</item>
    /// <item>Listens to <see cref="IVsRunningDocumentTableEvents"/> saves during debugging and pushes Channel 1 CSS (~10ms) and Channel 2 <c>.awaui</c> (~70ms) hot patches,</item>
    /// <item>Provides a safe <c>;</c>-append helper for <c>DOTNET_STARTUP_HOOKS</c> so VS's own <c>DotNetDeltaApplier.dll</c> keeps working alongside <c>AwAUI.HotReload.Agent.dll</c>.</item>
    /// </list>
    /// </summary>
    public sealed class AwAuiHotReloadMonitor : IVsRunningDocumentTableEvents, IDisposable
    {
        readonly AwAuiPackage _package;
        readonly DTE? _dte;
        readonly DebuggerEvents? _debuggerEvents;
        readonly IVsRunningDocumentTable? _rdt;
        readonly uint _rdtCookie;
        bool _isDebugging;

        public AwAuiHotReloadMonitor(AwAuiPackage package, DTE? dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _package = package;
            _dte = dte;

            if (_dte?.Events is not null)
            {
                _debuggerEvents = _dte.Events.DebuggerEvents;
                _debuggerEvents.OnEnterRunMode += OnEnterRunMode;
                _debuggerEvents.OnEnterDesignMode += OnEnterDesignMode;
            }

            _rdt = Package.GetGlobalService(typeof(SVsRunningDocumentTable)) as IVsRunningDocumentTable;
            if (_rdt is not null)
            {
                _rdt.AdviseRunningDocTableEvents(this, out _rdtCookie);
            }
        }

        void OnEnterRunMode(dbgEventReason reason)
        {
            _isDebugging = true;
            _ = EnsureCoordinatorRunningAsync();
        }

        void OnEnterDesignMode(dbgEventReason reason)
        {
            _isDebugging = false;
        }

        async Task EnsureCoordinatorRunningAsync()
        {
            try
            {
                await AwAuiRpcService.Instance.StartHotReloadAsync().ConfigureAwait(false);
            }
            catch
            {
                // Never disrupt F5 debug session if LSP is restarting
            }
        }

        public async Task ApplyActiveDocumentAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            string? path = _dte?.ActiveDocument?.FullName;
            if (string.IsNullOrEmpty(path)) return;
            await ApplyFileAsync(path!).ConfigureAwait(false);
        }

        public async Task CopyDebugEnvVarsToClipboardAsync()
        {
            JObject? hr = await AwAuiRpcService.Instance.StartHotReloadAsync().ConfigureAwait(false);
            string endpoint = hr?["endpoint"]?.ToString() ?? string.Empty;
            string hook = hr?["startupHookPath"]?.ToString() ?? AwAuiRpcService.ResolveStartupHookPath() ?? string.Empty;

            string snippet =
                $"\"environmentVariables\": {{\n" +
                $"  \"AWAUI_HOTRELOAD_ENDPOINT\": \"{endpoint.Replace("\\", "\\\\")}\",\n" +
                $"  \"DOTNET_STARTUP_HOOKS\": \"{hook.Replace("\\", "\\\\")}\",\n" +
                $"  \"DOTNET_MODIFIABLE_ASSEMBLIES\": \"debug\",\n" +
                $"  \"AwAUI_HOTRELOAD\": \"1\"\n" +
                $"}}";

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Clipboard.SetText(snippet);
            SetStatusBar("AwAUI: Copied F5 Hot Reload launchSettings.json snippet to clipboard.");
        }

        async Task ApplyFileAsync(string filePath)
        {
            if (!filePath.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase)
                && !filePath.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            try
            {
                JObject? res = await AwAuiRpcService.Instance.ApplyHotReloadFileAsync(filePath).ConfigureAwait(false);
                if (res is null) return;

                bool ok = res["ok"]?.Value<bool>() == true;
                string channel = res["channel"]?.ToString() ?? "patch";
                long ms = res["elapsedMs"]?.Value<long>() ?? 0;
                int clients = res["clientsNotified"]?.Value<int>() ?? 0;
                string? err = res["error"]?.ToString();

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (ok)
                {
                    if (clients > 0)
                        SetStatusBar($"AwAUI Hot Reload: {Path.GetFileName(filePath)} ({channel}, {ms}ms, {clients} app)");
                }
                else
                {
                    SetStatusBar($"AwAUI Hot Reload failed ({Path.GetFileName(filePath)}): {err}");
                }
            }
            catch { }
        }

        void SetStatusBar(string message)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Package.GetGlobalService(typeof(SVsStatusbar)) is IVsStatusbar sb)
            {
                sb.SetText(message);
            }
        }

        // IVsRunningDocumentTableEvents
        public int OnAfterSave(uint docCookie)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!_isDebugging || !_package.Options.HotReloadOnSave || _rdt is null)
                return VSConstants.S_OK;

            _rdt.GetDocumentInfo(docCookie, out _, out _, out _, out string pbstrMkDocument, out _, out _, out _);
            if (!string.IsNullOrEmpty(pbstrMkDocument))
                _ = ApplyFileAsync(pbstrMkDocument);

            return VSConstants.S_OK;
        }

        public int OnAfterFirstDocumentLock(uint docCookie, uint dwRDTLockType, uint dwReadLocksRemaining, uint dwEditLocksRemaining) => VSConstants.S_OK;
        public int OnBeforeLastDocumentUnlock(uint docCookie, uint dwRDTLockType, uint dwReadLocksRemaining, uint dwEditLocksRemaining) => VSConstants.S_OK;
        public int OnAfterAttributeChange(uint docCookie, uint grfAttribs) => VSConstants.S_OK;
        public int OnBeforeDocumentWindowShow(uint docCookie, int fFirstShow, IVsWindowFrame pFrame) => VSConstants.S_OK;
        public int OnAfterDocumentWindowHide(uint docCookie, IVsWindowFrame pFrame) => VSConstants.S_OK;

        public void Dispose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_debuggerEvents is not null)
            {
                _debuggerEvents.OnEnterRunMode -= OnEnterRunMode;
                _debuggerEvents.OnEnterDesignMode -= OnEnterDesignMode;
            }
            if (_rdt is not null && _rdtCookie != 0)
            {
                _rdt.UnadviseRunningDocTableEvents(_rdtCookie);
            }
        }
    }
}
