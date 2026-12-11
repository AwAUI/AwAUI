using System;
using System.ComponentModel.Design;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.VisualStudio.Designer;
using AwAUI.VisualStudio.HotReload;
using AwAUI.VisualStudio.Lsp;
using AwAUI.VisualStudio.Options;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace AwAUI.VisualStudio
{
    /// <summary>
    /// Root Visual Studio package registering:
    /// <list type="bullet">
    /// <item><see cref="AwAuiSplitEditorFactory"/>: WPF XAML Designer-style Split Editor on double-clicking <c>.awaui</c>,</item>
    /// <item><see cref="AwAuiPreviewToolWindow"/>: Dockable Live Preview ToolWindow (with multi-monitor + Pin support),</item>
    /// <item><see cref="AwAuiOptionsPage"/>: Tools -&gt; Options -&gt; AwAUI,</item>
    /// <item><see cref="AwAuiBuildSyncService"/>: Automatic ALC reload on project build completion,</item>
    /// <item><see cref="AwAuiHotReloadMonitor"/>: F5 Debug Hot Reload save watcher &amp; Debug commands.</item>
    /// </list>
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuidString)]
    [ProvideAutoLoad(UIContextGuids80.SolutionExists, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(UIContextGuids80.Debugging, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(AwAuiPreviewToolWindow), Style = VsDockStyle.Tabbed, Window = "3ae79031-e1bc-11d0-8f78-00a0c9110057")]
    [ProvideOptionPage(typeof(AwAuiOptionsPage), "AwAUI", "General", 0, 0, true)]
    [ProvideEditorFactory(typeof(AwAuiSplitEditorFactory), 110, TrustLevel = __VSEDITORTRUSTLEVEL.ETL_AlwaysTrusted)]
    [ProvideEditorExtension(typeof(AwAuiSplitEditorFactory), ".awaui", 100)]
    [ProvideEditorLogicalView(typeof(AwAuiSplitEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
    [ProvideEditorLogicalView(typeof(AwAuiSplitEditorFactory), VSConstants.LOGVIEWID.TextView_string)]
    public sealed class AwAuiPackage : AsyncPackage
    {
        public const string PackageGuidString = "7d1e4a92-8b34-4f10-a6c2-5e30d8b1f402";
        public static readonly Guid CommandSetGuid = new Guid("4c8f2b15-1d63-4a89-9e77-8a11c3f62d50");

        public const int OpenPreviewWindowCommandId = 0x0100;
        public const int OpenPreviewFromEditorCommandId = 0x0101;
        public const int ApplyHotReloadCommandId = 0x0102;
        public const int CopyHotReloadEnvCommandId = 0x0103;

        public static AwAuiPackage? Current { get; private set; }

        AwAuiBuildSyncService? _buildSync;
        AwAuiHotReloadMonitor? _hotReloadMonitor;

        public AwAuiOptionsPage Options => (AwAuiOptionsPage)GetDialogPage(typeof(AwAuiOptionsPage));

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            Current = this;

            var dte = await GetServiceAsync(typeof(DTE)) as DTE;
            string? solutionDir = !string.IsNullOrWhiteSpace(dte?.Solution?.FullName)
                ? Path.GetDirectoryName(dte!.Solution.FullName)
                : null;
            AwAuiRpcService.Instance.Configure(solutionDir, Options.CustomLspPath);

            // Register WPF-style Split Designer EditorFactory for .awaui
            RegisterEditorFactory(new AwAuiSplitEditorFactory(this));

            // Wire BuildEvents auto-reload & F5 Debug Hot Reload monitor
            _buildSync = new AwAuiBuildSyncService(this, dte);
            _hotReloadMonitor = new AwAuiHotReloadMonitor(this, dte);

            // Register Menu Commands
            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService mcs)
            {
                mcs.AddCommand(new MenuCommand((_, _) => _ = ShowPreviewToolWindowAsync(), new CommandID(CommandSetGuid, OpenPreviewWindowCommandId)));
                mcs.AddCommand(new MenuCommand((_, _) => _ = ShowPreviewToolWindowAsync(), new CommandID(CommandSetGuid, OpenPreviewFromEditorCommandId)));
                mcs.AddCommand(new MenuCommand((_, _) => _ = _hotReloadMonitor.ApplyActiveDocumentAsync(), new CommandID(CommandSetGuid, ApplyHotReloadCommandId)));
                mcs.AddCommand(new MenuCommand((_, _) => _ = _hotReloadMonitor.CopyDebugEnvVarsToClipboardAsync(), new CommandID(CommandSetGuid, CopyHotReloadEnvCommandId)));
            }
        }

        public async Task ShowPreviewToolWindowAsync()
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync();
            ToolWindowPane? window = await ShowToolWindowAsync(typeof(AwAuiPreviewToolWindow), 0, true, DisposalToken);
            if (window?.Frame is IVsWindowFrame frame)
            {
                ErrorHandler.ThrowOnFailure(frame.Show());
            }

            if (window is AwAuiPreviewToolWindow previewWin)
            {
                var dte = await GetServiceAsync(typeof(DTE)) as DTE;
                string? activePath = dte?.ActiveDocument?.FullName;
                if (!string.IsNullOrEmpty(activePath) && activePath!.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
                {
                    previewWin.LoadDocument(activePath!);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _buildSync?.Dispose();
                _hotReloadMonitor?.Dispose();
                AwAuiRpcService.Instance.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
