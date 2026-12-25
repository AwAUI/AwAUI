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
    /// Root Visual Studio package.
    /// Intentionally lets Visual Studio's 100% NATIVE Core Text Editor open <c>.awaui</c> files
    /// (with native TextMate syntax highlighting, <see cref="AwAuiLanguageClient"/> LSP 3.17 IntelliSense,
    /// and our side-by-side <see cref="AwAuiRightPreviewMargin"/> / <see cref="AwAuiTopModeBarMargin"/>),
    /// plus a dockable <see cref="AwAuiPreviewToolWindow"/>, <see cref="AwAuiBuildSyncService"/>, and
    /// <see cref="AwAuiHotReloadMonitor"/>.
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuidString)]
    [ProvideAutoLoad(UIContextGuids80.SolutionExists, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(UIContextGuids80.Debugging, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(AwAuiPreviewToolWindow), Style = VsDockStyle.Tabbed, Window = "3ae79031-e1bc-11d0-8f78-00a0c9110057")]
    [ProvideOptionPage(typeof(AwAuiOptionsPage), "AwAUI", "General", 0, 0, true)]
    public sealed class AwAuiPackage : AsyncPackage
    {
        public const string PackageGuidString = "7d1e4a92-8b34-4f10-a6c2-5e30d8b1f402";
        public static readonly Guid CommandSetGuid = new Guid("4c8f2b15-1d63-4a89-9e77-8a11c3f62d50");

        public const int OpenPreviewWindowCommandId = 0x0100;
        public const int OpenPreviewFromEditorCommandId = 0x0101;
        public const int ApplyHotReloadCommandId = 0x0102;
        public const int CopyHotReloadEnvCommandId = 0x0103;

        public static AwAuiPackage? Current { get; private set; }

        public static async Task<AwAuiPackage?> EnsureLoadedAsync()
        {
            if (Current is not null) return Current;
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (Current is not null) return Current;
            if (GetGlobalService(typeof(SVsShell)) is IVsShell shell)
            {
                Guid pkgGuid = new Guid(PackageGuidString);
                if (ErrorHandler.Succeeded(shell.IsPackageLoaded(ref pkgGuid, out IVsPackage loaded)) && loaded is AwAuiPackage existing)
                {
                    Current = existing;
                    return existing;
                }
                if (ErrorHandler.Succeeded(shell.LoadPackage(ref pkgGuid, out IVsPackage pkg)) && pkg is AwAuiPackage awauiPkg)
                {
                    Current = awauiPkg;
                    return awauiPkg;
                }
            }
            return Current;
        }

        AwAuiBuildSyncService? _buildSync;
        AwAuiHotReloadMonitor? _hotReloadMonitor;

        public AwAuiOptionsPage Options => (AwAuiOptionsPage)GetDialogPage(typeof(AwAuiOptionsPage));

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            Current = this;
            await AwAuiOutputLog.InitializeAsync(this);

            var dte = await GetServiceAsync(typeof(DTE)) as DTE;
            string? solutionDir = !string.IsNullOrWhiteSpace(dte?.Solution?.FullName)
                ? Path.GetDirectoryName(dte!.Solution.FullName)
                : null;
            AwAuiRpcService.Instance.Configure(solutionDir, Options.CustomLspPath);
            AwAuiOutputLog.Info("Package", $"AwAUI Visual Studio extension initialized (solution={solutionDir ?? "<none>"}).");

            _buildSync = new AwAuiBuildSyncService(this, dte);
            _hotReloadMonitor = new AwAuiHotReloadMonitor(this, dte);

            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService mcs)
            {
                mcs.AddCommand(new MenuCommand((_, _) => _ = ShowPreviewToolWindowAsync(), new CommandID(CommandSetGuid, OpenPreviewWindowCommandId)));

                var openFromEditorCmd = new OleMenuCommand(
                    (_, _) => _ = ShowPreviewToolWindowAsync(),
                    new CommandID(CommandSetGuid, OpenPreviewFromEditorCommandId));
                openFromEditorCmd.BeforeQueryStatus += (sender, _) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (sender is OleMenuCommand cmd)
                    {
                        string? activePath = dte?.ActiveDocument?.FullName;
                        string? liveText = string.IsNullOrEmpty(activePath) ? null : AwAuiBuildSyncService.TryGetOpenBufferText(activePath!);
                        bool isPreviewable = AwAuiPreviewFileHelper.IsPreviewableFile(activePath, liveText);
                        cmd.Visible = isPreviewable;
                        cmd.Enabled = isPreviewable;
                    }
                };
                mcs.AddCommand(openFromEditorCmd);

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
                string? liveText = string.IsNullOrEmpty(activePath) ? null : AwAuiBuildSyncService.TryGetOpenBufferText(activePath!);
                if (!string.IsNullOrEmpty(activePath) && AwAuiPreviewFileHelper.IsPreviewableFile(activePath, liveText, allowAnyCSharp: true))
                {
                    previewWin.LoadDocument(activePath!);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (ReferenceEquals(Current, this)) Current = null;
                _buildSync?.Dispose();
                _hotReloadMonitor?.Dispose();
                AwAuiRpcService.Instance.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
