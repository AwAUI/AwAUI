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
using Microsoft.VisualStudio.TextManager.Interop;
using Newtonsoft.Json.Linq;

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
        public const int ToggleCodeViewCommandId = 0x0104;
        public const int OpenGeneratedCodeCommandId = 0x0105;
        public const int OpenCodeBehindCommandId = 0x0106;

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

                var toggleViewCmd = new OleMenuCommand(
                    (_, _) => _ = ToggleCodeViewAsync(dte, "auto"),
                    new CommandID(CommandSetGuid, ToggleCodeViewCommandId));
                toggleViewCmd.BeforeQueryStatus += (sender, _) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (sender is OleMenuCommand cmd)
                    {
                        string? activePath = dte?.ActiveDocument?.FullName;
                        bool supported = IsAwAuiNavigationFile(activePath);
                        cmd.Visible = supported;
                        cmd.Enabled = supported;
                    }
                };
                mcs.AddCommand(toggleViewCmd);

                var openGenCmd = new OleMenuCommand(
                    (_, _) => _ = ToggleCodeViewAsync(dte, "generated"),
                    new CommandID(CommandSetGuid, OpenGeneratedCodeCommandId));
                openGenCmd.BeforeQueryStatus += (sender, _) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (sender is OleMenuCommand cmd)
                    {
                        string? activePath = dte?.ActiveDocument?.FullName;
                        bool supported = AwAuiPreviewFileHelper.IsAwAuiFile(activePath) || IsAwAuiCodeBehindFile(activePath);
                        cmd.Visible = supported;
                        cmd.Enabled = supported;
                    }
                };
                mcs.AddCommand(openGenCmd);

                var openCbCmd = new OleMenuCommand(
                    (_, _) => _ = ToggleCodeViewAsync(dte, "codeBehind"),
                    new CommandID(CommandSetGuid, OpenCodeBehindCommandId));
                openCbCmd.BeforeQueryStatus += (sender, _) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (sender is OleMenuCommand cmd)
                    {
                        string? activePath = dte?.ActiveDocument?.FullName;
                        bool supported = HasSiblingCodeBehindFile(activePath) || IsAwAuiGeneratedFile(activePath);
                        cmd.Visible = supported;
                        cmd.Enabled = supported;
                    }
                };
                mcs.AddCommand(openCbCmd);
            }
        }

        static bool IsAwAuiCodeBehindFile(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !filePath!.EndsWith(".awaui.cs", StringComparison.OrdinalIgnoreCase))
                return false;
            return File.Exists(filePath.Substring(0, filePath.Length - 3));
        }

        static bool HasSiblingCodeBehindFile(string? filePath) =>
            AwAuiPreviewFileHelper.IsAwAuiFile(filePath) && File.Exists(filePath + ".cs");

        static bool IsAwAuiGeneratedFile(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            if (filePath!.EndsWith(".awaui.g.cs", StringComparison.OrdinalIgnoreCase)) return true;
            if (!filePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)) return false;
            string? liveText = AwAuiBuildSyncService.TryGetOpenBufferText(filePath);
            if (!string.IsNullOrEmpty(liveText))
            {
                string head = liveText!.Length > 4096 ? liveText.Substring(0, 4096) : liveText;
                return head.IndexOf(".awaui\"", StringComparison.OrdinalIgnoreCase) >= 0
                    || (head.IndexOf("ComponentSource(", StringComparison.Ordinal) >= 0
                        && head.IndexOf(".awaui", StringComparison.OrdinalIgnoreCase) >= 0);
            }
            return false;
        }

        static bool IsAwAuiNavigationFile(string? filePath) =>
            AwAuiPreviewFileHelper.IsAwAuiFile(filePath)
            || IsAwAuiCodeBehindFile(filePath)
            || IsAwAuiGeneratedFile(filePath);

        public async Task ToggleCodeViewAsync(DTE? dte, string target)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync();
            string? activePath = dte?.ActiveDocument?.FullName;
            if (string.IsNullOrWhiteSpace(activePath) || !IsAwAuiNavigationFile(activePath))
                return;

            int line = 0;
            int col = 0;
            if (dte?.ActiveDocument?.Selection is TextSelection sel && sel.ActivePoint is not null)
            {
                line = Math.Max(0, sel.ActivePoint.Line - 1);
                col = Math.Max(0, sel.ActivePoint.LineCharOffset - 1);
            }

            string? liveText = AwAuiBuildSyncService.TryGetOpenBufferText(activePath!);
            JObject? reply;
            try
            {
                reply = await AwAuiRpcService.Instance
                    .ToggleViewAsync(activePath!, line, col, liveText, target, DisposalToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AwAuiOutputLog.Warn("Nav", $"ToggleCodeViewAsync failed: {ex.Message}");
                return;
            }

            if (reply?["found"]?.Value<bool>() != true)
                return;

            string? uriStr = reply["uri"]?.ToString();
            if (string.IsNullOrWhiteSpace(uriStr))
                return;

            string targetPath = Uri.TryCreate(uriStr, UriKind.Absolute, out Uri? parsedUri) && parsedUri.IsFile
                ? parsedUri.LocalPath
                : uriStr!;
            if (!File.Exists(targetPath))
                return;

            int? targetLine = reply["range"]?["start"]?["line"]?.Value<int?>();
            int? targetCol = reply["range"]?["start"]?["character"]?.Value<int?>();
            await NavigateToFilePositionAsync(targetPath, targetLine, targetCol);
        }

        public async Task NavigateToFilePositionAsync(string filePath, int? line, int? column)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync();
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return;

            VsShellUtilities.OpenDocument(this, filePath, VSConstants.LOGVIEWID_Primary, out _, out _, out IVsWindowFrame? frame);
            if (frame is null)
                return;

            ErrorHandler.ThrowOnFailure(frame.Show());
            if (line.HasValue)
            {
                IVsTextView? textView = VsShellUtilities.GetTextView(frame);
                if (textView is not null)
                {
                    int targetLine = Math.Max(0, line.Value);
                    int targetCol = Math.Max(0, column ?? 0);
                    if (ErrorHandler.Succeeded(textView.GetBuffer(out IVsTextLines lines)) && lines is not null)
                    {
                        if (ErrorHandler.Succeeded(lines.GetLineCount(out int lineCount)) && lineCount > 0)
                            targetLine = Math.Min(targetLine, lineCount - 1);
                        if (ErrorHandler.Succeeded(lines.GetLengthOfLine(targetLine, out int lineLen)))
                            targetCol = Math.Min(targetCol, Math.Max(0, lineLen));
                    }
                    textView.SetCaretPos(targetLine, targetCol);
                    textView.CenterLines(targetLine, 1);
                }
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
