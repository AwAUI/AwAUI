using System;
using System.IO;
using System.Runtime.InteropServices;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;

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
        ITextBuffer? _trackedBuffer;
        string? _trackedBufferPath;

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
            string? liveText = AwAuiBuildSyncService.TryGetOpenBufferText(filePath);
            _ = _surface.OpenDocumentAsync(filePath, variantId: null, textOverride: liveText);
            AttachActiveBufferIfMatching(filePath);
        }

        void OnWindowActivated(EnvDTE.Window gotFocus, EnvDTE.Window lostFocus)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string? docPath = gotFocus?.Document?.FullName;
            if (string.IsNullOrEmpty(docPath)) return;

            bool isCss = docPath!.EndsWith(".css", StringComparison.OrdinalIgnoreCase);
            bool isPreviewDoc = AwAuiPreviewFileHelper.IsPreviewableFile(docPath, AwAuiBuildSyncService.TryGetOpenBufferText(docPath));
            if (!isPreviewDoc && !isCss) return;

            if (isPreviewDoc && !_surface.IsPinned)
            {
                string currentNorm = AwAuiBuildSyncService.NormalizePath(_surface.CurrentFilePath ?? string.Empty);
                string nextNorm = AwAuiBuildSyncService.NormalizePath(docPath);
                if (!string.Equals(nextNorm, currentNorm, StringComparison.OrdinalIgnoreCase))
                {
                    LoadDocument(docPath);
                    return;
                }
            }

            // Track live buffer changes for both the active .awaui/[AwAuiPreview] .cs and any edited child .awaui/.css while pinned.
            AttachActiveBufferIfMatching(docPath);
        }

        void AttachActiveBufferIfMatching(string expectedPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (GetService(typeof(SVsTextManager)) is not IVsTextManager textMgr) return;
                if (!ErrorHandler.Succeeded(textMgr.GetActiveView(0, null, out IVsTextView vsView)) || vsView is null) return;
                if (GetService(typeof(SComponentModel)) is not IComponentModel compModel) return;

                IVsEditorAdaptersFactoryService? adapters = compModel.GetService<IVsEditorAdaptersFactoryService>();
                IWpfTextView? wpfView = adapters?.GetWpfTextView(vsView);
                ITextBuffer? buffer = wpfView?.TextDataModel.DocumentBuffer;
                if (buffer is null) return;

                ITextDocumentFactoryService? docFactory = compModel.GetService<ITextDocumentFactoryService>();
                string? bufferPath = null;
                if (docFactory is not null && docFactory.TryGetTextDocument(buffer, out ITextDocument textDoc))
                    bufferPath = textDoc.FilePath;

                if (string.IsNullOrWhiteSpace(bufferPath)) return;
                if (!string.Equals(
                        AwAuiBuildSyncService.NormalizePath(bufferPath!),
                        AwAuiBuildSyncService.NormalizePath(expectedPath),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (ReferenceEquals(_trackedBuffer, buffer))
                {
                    _trackedBufferPath = bufferPath;
                    return;
                }

                DetachTrackedBuffer();
                _trackedBuffer = buffer;
                _trackedBufferPath = bufferPath;
                _trackedBuffer.Changed += OnTrackedBufferChanged;
            }
            catch { }
        }

        void DetachTrackedBuffer()
        {
            if (_trackedBuffer is not null)
            {
                _trackedBuffer.Changed -= OnTrackedBufferChanged;
                _trackedBuffer = null;
                _trackedBufferPath = null;
            }
        }

        void OnTrackedBufferChanged(object sender, TextContentChangedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_trackedBufferPath)) return;
            if (AwAuiPackage.Current?.Options.LiveUpdateWhileTyping == false) return;
            _surface.ScheduleLiveUpdate(_trackedBufferPath!, e.After.GetText(), debounceMs: 150);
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

        void OnNavigateToSource(string sourcePath, int? sourceLine, int? sourceColumn)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                try
                {
                    string target = Path.IsPathRooted(sourcePath)
                        ? sourcePath
                        : ResolveFromActive(sourcePath);
                    if (File.Exists(target))
                    {
                        AwAuiPackage? pkg = await AwAuiPackage.EnsureLoadedAsync();
                        if (pkg is not null)
                            await pkg.NavigateToFilePositionAsync(target, sourceLine, sourceColumn);
                    }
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
                DetachTrackedBuffer();
                if (_windowEvents is not null) _windowEvents.WindowActivated -= OnWindowActivated;
                _surface.SelectionChanged -= OnSelectionChanged;
                _surface.NavigateToSourceRequested -= OnNavigateToSource;
                _surface.BuildProjectRequested -= OnBuildProjectRequested;
                AwAuiBuildSyncService.Unregister(_surface);
                _surface.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
