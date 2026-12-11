using System;
using System.IO;
using System.Runtime.InteropServices;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace AwAUI.VisualStudio.Designer
{
    /// <summary>
    /// Dockable Visual Studio ToolWindow (<c>View -&gt; Other Windows -&gt; AwAUI Live Preview</c>, <c>Ctrl+Alt+P</c>).
    /// Ideal for multi-monitor setups and Pin-locking a parent component while editing child components or CSS.
    /// </summary>
    [Guid("9a17c3e4-5b82-4d19-9f02-6c84a2d5e711")]
    public sealed class AwAuiPreviewToolWindow : ToolWindowPane
    {
        readonly AwAuiDesignSurface _surface;
        Microsoft.VisualStudio.Shell.SelectionContainer? _selectionContainer;
        WindowEvents? _windowEvents;

        public AwAuiPreviewToolWindow() : base(null)
        {
            Caption = "AwAUI Live Preview";
            _surface = new AwAuiDesignSurface();
            _surface.ShowPinButton(true);
            _surface.SelectionChanged += OnSelectionChanged;
            _surface.NavigateToSourceRequested += OnNavigateToSource;
            _surface.BuildProjectRequested += OnBuildProjectRequested;
            AwAuiBuildSyncService.Register(_surface);
            Content = _surface;
        }

        protected override void Initialize()
        {
            base.Initialize();
            ThreadHelper.ThrowIfNotOnUIThread();
            if (GetService(typeof(DTE)) is DTE dte && dte.Events is not null)
            {
                _windowEvents = dte.Events.WindowEvents;
                _windowEvents.WindowActivated += OnWindowActivated;
            }
        }

        public void LoadDocument(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            Caption = $"AwAUI Preview — {Path.GetFileName(filePath)}";
            _ = _surface.OpenDocumentAsync(filePath);
        }

        void OnWindowActivated(EnvDTE.Window gotFocus, EnvDTE.Window lostFocus)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_surface.IsPinned) return;
            string? docPath = gotFocus?.Document?.FullName;
            if (!string.IsNullOrEmpty(docPath)
                && docPath!.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(docPath, _surface.CurrentFilePath, StringComparison.OrdinalIgnoreCase))
            {
                LoadDocument(docPath);
            }
        }

        void OnSelectionChanged(AwAuiSelectionObject selection)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (GetService(typeof(STrackSelection)) is ITrackSelection track)
                {
                    _selectionContainer ??= new Microsoft.VisualStudio.Shell.SelectionContainer();
                    _selectionContainer.SelectedObjects = new object[] { selection };
                    _selectionContainer.SelectableObjects = _selectionContainer.SelectedObjects;
                    track.OnSelectChange(_selectionContainer);
                }
            });
        }

        void OnNavigateToSource(string sourcePath)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                try
                {
                    string target = Path.IsPathRooted(sourcePath)
                        ? sourcePath
                        : ResolveFromActive(sourcePath);
                    if (File.Exists(target) && AwAuiPackage.Current is not null)
                        VsShellUtilities.OpenDocument(AwAuiPackage.Current, target, VSConstants.LOGVIEWID_Primary, out _, out _, out _);
                }
                catch { }
            });
        }

        string ResolveFromActive(string rel)
        {
            string? dir = Path.GetDirectoryName(_surface.CurrentFilePath);
            while (!string.IsNullOrEmpty(dir))
            {
                string c = Path.Combine(dir!, rel);
                if (File.Exists(c)) return c;
                dir = Path.GetDirectoryName(dir);
            }
            return rel;
        }

        void OnBuildProjectRequested()
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                AwAuiBuildSyncService.TriggerBuild(GetService(typeof(DTE)) as DTE);
            });
        }

        protected override void Dispose(bool disposing)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (disposing)
            {
                if (_windowEvents is not null) _windowEvents.WindowActivated -= OnWindowActivated;
                AwAuiBuildSyncService.Unregister(_surface);
                _surface.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
