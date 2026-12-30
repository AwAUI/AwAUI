using System;
using System.ComponentModel.Composition;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AwAUI.VisualStudio.Lsp;
using AwAUI.VisualStudio.Options;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace AwAUI.VisualStudio.Designer
{
    internal static class AwAuiPreviewFileHelper
    {
        static readonly Regex s_previewAttrRegex = new Regex(
            @"\[\s*(?:[\w.:]+\.)?AwAuiPreview(?:Attribute)?\b",
            RegexOptions.Compiled);

        public static bool IsAwAuiFile(string? filePath) =>
            !string.IsNullOrWhiteSpace(filePath) && filePath!.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase);

        public static bool IsCSharpFile(string? filePath) =>
            !string.IsNullOrWhiteSpace(filePath) && filePath!.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

        public static bool HasPreviewAttribute(string? text) =>
            !string.IsNullOrEmpty(text)
            && text!.IndexOf("AwAuiPreview", StringComparison.Ordinal) >= 0
            && s_previewAttrRegex.IsMatch(text);

        public static bool IsPreviewableFile(string? filePath, string? textOverride = null, bool allowAnyCSharp = false)
        {
            if (IsAwAuiFile(filePath)) return true;
            if (!IsCSharpFile(filePath)) return false;
            if (allowAnyCSharp) return true;

            string? text = textOverride;
            if (text is null && !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    if (fi.Length <= 512 * 1024)
                        text = File.ReadAllText(filePath);
                }
                catch { }
            }
            return HasPreviewAttribute(text);
        }

        public static string? TryResolveDocumentPath(
            IWpfTextViewHost wpfTextViewHost,
            ITextDocumentFactoryService? docFactory,
            out ITextBuffer buffer)
        {
            buffer = wpfTextViewHost.TextView.TextDataModel.DocumentBuffer;
            if (docFactory is null) return null;
            if (docFactory.TryGetTextDocument(wpfTextViewHost.TextView.TextDataModel.DocumentBuffer, out ITextDocument doc))
            {
                buffer = wpfTextViewHost.TextView.TextDataModel.DocumentBuffer;
                return doc.FilePath;
            }
            if (docFactory.TryGetTextDocument(wpfTextViewHost.TextView.TextBuffer, out ITextDocument fallbackDoc))
            {
                buffer = wpfTextViewHost.TextView.TextBuffer;
                return fallbackDoc.FilePath;
            }
            return null;
        }
    }

    internal sealed class AwAuiEditorPreviewController
    {
        public static readonly object PropertyKey = new object();
        static bool? _sessionDefaultPreviewVisible;

        public static bool GetInitialPreviewVisible()
        {
            if (_sessionDefaultPreviewVisible.HasValue)
                return _sessionDefaultPreviewVisible.Value;
            return AwAuiPackage.Current?.Options.DefaultLayout != DefaultDesignerLayout.CodeOnly;
        }

        public event Action<bool>? SplitVisibilityChanged;
        public bool IsPreviewVisible { get; private set; }

        public AwAuiEditorPreviewController(bool initiallyVisible)
        {
            IsPreviewVisible = initiallyVisible;
        }

        public void SetPreviewVisible(bool visible)
        {
            _sessionDefaultPreviewVisible = visible;
            if (IsPreviewVisible == visible) return;
            IsPreviewVisible = visible;
            SplitVisibilityChanged?.Invoke(visible);
        }
    }

    /// <summary>
    /// Compact top bar attached to Visual Studio's 100% NATIVE Core Text Editor for <c>.awaui</c> files.
    /// Lets the user switch cleanly between pure native <c>Code</c> mode (syntax highlighting + LSP IntelliSense only)
    /// and <c>Split</c> live preview mode, or pop out the preview to a dockable ToolWindow.
    /// </summary>
    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name(AwAuiTopModeBarMargin.MarginName)]
    [Order(Before = PredefinedMarginNames.HorizontalScrollBar)]
    [MarginContainer(PredefinedMarginNames.Top)]
    [ContentType(AwAuiContentType.Name)]
    [ContentType("CSharp")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class AwAuiTopModeBarMarginProvider : IWpfTextViewMarginProvider
    {
        [Import(AllowDefault = true)]
        internal ITextDocumentFactoryService? TextDocumentFactoryService { get; set; }

        public IWpfTextViewMargin? CreateMargin(IWpfTextViewHost wpfTextViewHost, IWpfTextViewMargin marginContainer)
        {
            string? filePath = AwAuiPreviewFileHelper.TryResolveDocumentPath(wpfTextViewHost, TextDocumentFactoryService, out ITextBuffer buffer);
            bool isCSharp = AwAuiPreviewFileHelper.IsCSharpFile(filePath);
            if (isCSharp && !AwAuiPreviewFileHelper.HasPreviewAttribute(buffer.CurrentSnapshot.GetText()))
                return null;

            bool startWithPreview = !isCSharp && AwAuiEditorPreviewController.GetInitialPreviewVisible();
            var controller = wpfTextViewHost.TextView.Properties.GetOrCreateSingletonProperty(
                AwAuiEditorPreviewController.PropertyKey,
                () => new AwAuiEditorPreviewController(startWithPreview));
            return new AwAuiTopModeBarMargin(wpfTextViewHost, controller);
        }
    }

    internal sealed class AwAuiTopModeBarMargin : Border, IWpfTextViewMargin
    {
        public const string MarginName = "AwAuiTopModeBarMargin";

        readonly IWpfTextViewHost _host;
        readonly AwAuiEditorPreviewController _controller;
        readonly ToggleButton _codeBtn;
        readonly ToggleButton _splitBtn;
        bool _disposed;

        public AwAuiTopModeBarMargin(IWpfTextViewHost host, AwAuiEditorPreviewController controller)
        {
            _host = host;
            _controller = controller;

            BorderThickness = new Thickness(0, 0, 0, 1);
            Padding = new Thickness(8, 3, 8, 3);
            SetResourceReference(BackgroundProperty, VsBrushes.CommandBarGradientBeginKey);
            SetResourceReference(BorderBrushProperty, VsBrushes.ToolWindowBorderKey);

            var dock = new DockPanel { LastChildFill = false };
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _codeBtn = MakeModeToggle("Code Only", !controller.IsPreviewVisible);
            _splitBtn = MakeModeToggle("Split Preview", controller.IsPreviewVisible);

            _codeBtn.Click += (_, _) =>
            {
                _controller.SetPreviewVisible(false);
                SyncButtons();
                _host.TextView.VisualElement.Focus();
            };
            _splitBtn.Click += (_, _) =>
            {
                _controller.SetPreviewVisible(true);
                SyncButtons();
            };

            var popOutBtn = new Button
            {
                Content = "Pop Out Window",
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(6, 0, 0, 0),
                FontSize = 11,
                BorderThickness = new Thickness(1),
                ToolTip = "Open AwAUI Live Preview in a dockable ToolWindow (for second monitor / Pin)",
            };
            popOutBtn.SetResourceReference(Control.BackgroundProperty, VsBrushes.ToolWindowBackgroundKey);
            popOutBtn.SetResourceReference(Control.ForegroundProperty, VsBrushes.WindowTextKey);
            popOutBtn.SetResourceReference(Control.BorderBrushProperty, VsBrushes.ToolWindowBorderKey);
            popOutBtn.Click += (_, _) =>
            {
                _controller.SetPreviewVisible(false);
                SyncButtons();
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    AwAuiPackage? pkg = await AwAuiPackage.EnsureLoadedAsync();
                    if (pkg is not null)
                        await pkg.ShowPreviewToolWindowAsync();
                });
            };

            left.Children.Add(_codeBtn);
            left.Children.Add(_splitBtn);
            left.Children.Add(popOutBtn);
            dock.Children.Add(left);
            DockPanel.SetDock(left, Dock.Left);

            var hint = new TextBlock
            {
                Text = "AwAUI · Native Editor + Live Preview",
                FontSize = 11,
                Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Center,
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.WindowTextKey);
            dock.Children.Add(hint);
            DockPanel.SetDock(hint, Dock.Right);

            Child = dock;
            _controller.SplitVisibilityChanged += OnVisibilityChanged;
            SyncButtons();
        }

        static ToggleButton MakeModeToggle(string text, bool isChecked)
        {
            var btn = new ToggleButton
            {
                Content = text,
                IsChecked = isChecked,
                Padding = new Thickness(9, 2, 9, 2),
                Margin = new Thickness(0, 0, 3, 0),
                FontSize = 11,
                BorderThickness = new Thickness(1),
            };
            return btn;
        }

        void OnVisibilityChanged(bool _) => SyncButtons();

        void SyncButtons()
        {
            bool split = _controller.IsPreviewVisible;
            _codeBtn.IsChecked = !split;
            _splitBtn.IsChecked = split;

            ApplyToggleStyle(_codeBtn, !split);
            ApplyToggleStyle(_splitBtn, split);
        }

        static void ApplyToggleStyle(ToggleButton btn, bool active)
        {
            if (active)
            {
                btn.Background = new SolidColorBrush(Color.FromRgb(0, 122, 204));
                btn.Foreground = Brushes.White;
                btn.BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));
            }
            else
            {
                btn.SetResourceReference(Control.BackgroundProperty, VsBrushes.ToolWindowBackgroundKey);
                btn.SetResourceReference(Control.ForegroundProperty, VsBrushes.WindowTextKey);
                btn.SetResourceReference(Control.BorderBrushProperty, VsBrushes.ToolWindowBorderKey);
            }
        }

        public FrameworkElement VisualElement => this;
        public double MarginSize => ActualHeight;
        public bool Enabled => !_disposed;
        public ITextViewMargin? GetTextViewMargin(string marginName) =>
            string.Equals(marginName, MarginName, StringComparison.OrdinalIgnoreCase) ? this : null;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _controller.SplitVisibilityChanged -= OnVisibilityChanged;
        }
    }

    /// <summary>
    /// Side-by-side Live Preview margin docked directly onto Visual Studio's native <see cref="IWpfTextViewHost"/>.
    /// Preserves 100% native VS editing, typing, IME, IntelliSense, Copilot, breakpoints, and undo/redo,
    /// while streaming unsaved edits (150ms debounce) into the interactive <see cref="AwAuiDesignSurface"/>!
    /// </summary>
    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name(AwAuiRightPreviewMargin.MarginName)]
    [Order(After = PredefinedMarginNames.RightControl)]
    [MarginContainer(PredefinedMarginNames.Right)]
    [ContentType(AwAuiContentType.Name)]
    [ContentType("CSharp")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class AwAuiRightPreviewMarginProvider : IWpfTextViewMarginProvider
    {
        [Import]
        internal ITextDocumentFactoryService? TextDocumentFactoryService { get; set; }

        [Import(AllowDefault = true)]
        internal SVsServiceProvider? ServiceProvider { get; set; }

        public IWpfTextViewMargin? CreateMargin(IWpfTextViewHost wpfTextViewHost, IWpfTextViewMargin marginContainer)
        {
            string? filePath = AwAuiPreviewFileHelper.TryResolveDocumentPath(wpfTextViewHost, TextDocumentFactoryService, out ITextBuffer buffer);
            if (string.IsNullOrWhiteSpace(filePath))
                return null;

            bool isCSharp = AwAuiPreviewFileHelper.IsCSharpFile(filePath);
            if (isCSharp && !AwAuiPreviewFileHelper.HasPreviewAttribute(buffer.CurrentSnapshot.GetText()))
                return null;

            bool startWithPreview = !isCSharp && AwAuiEditorPreviewController.GetInitialPreviewVisible();
            var controller = wpfTextViewHost.TextView.Properties.GetOrCreateSingletonProperty(
                AwAuiEditorPreviewController.PropertyKey,
                () => new AwAuiEditorPreviewController(startWithPreview));

            return new AwAuiRightPreviewMargin(wpfTextViewHost, buffer, filePath!, controller, ServiceProvider);
        }
    }

    internal sealed class AwAuiRightPreviewMargin : Grid, IWpfTextViewMargin
    {
        public const string MarginName = "AwAuiRightPreviewMargin";

        static readonly Regex OpenTagRegex = new Regex(@"<(?<tag>[A-Za-z_][A-Za-z0-9_.-]*)(?<attrs>[^<>]*)", RegexOptions.Compiled);
        static readonly Regex IdAttrRegex = new Regex(@"\bid\s*=\s*""(?<v>[^""]+)""", RegexOptions.Compiled);
        static readonly Regex ClassAttrRegex = new Regex(@"\bclass\s*=\s*""(?<v>[^""]+)""", RegexOptions.Compiled);

        readonly IWpfTextViewHost _host;
        readonly ITextBuffer _buffer;
        readonly string _filePath;
        readonly AwAuiEditorPreviewController _controller;
        readonly IServiceProvider? _serviceProvider;
        readonly AwAuiDesignSurface _surface;
        readonly Thumb _resizeThumb;

        Microsoft.VisualStudio.Shell.SelectionContainer? _selectionContainer;
        double _paneWidth = 520;
        bool _openedOnce;
        bool _disposed;
        DateTime _lastCaretSyncUtc = DateTime.MinValue;

        public AwAuiRightPreviewMargin(
            IWpfTextViewHost host,
            ITextBuffer buffer,
            string filePath,
            AwAuiEditorPreviewController controller,
            IServiceProvider? serviceProvider)
        {
            _host = host;
            _buffer = buffer;
            _filePath = filePath;
            _controller = controller;
            _serviceProvider = serviceProvider;

            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _resizeThumb = new Thumb
            {
                Width = 6,
                Cursor = Cursors.SizeWE,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            _resizeThumb.SetResourceReference(Control.BackgroundProperty, VsBrushes.ToolWindowBorderKey);
            _resizeThumb.DragDelta += (_, e) =>
            {
                _paneWidth = Math.Max(260, Math.Min(1400, _paneWidth - e.HorizontalChange));
                Width = _paneWidth;
            };

            _surface = new AwAuiDesignSurface();
            _surface.SelectionChanged += OnSelectionChanged;
            _surface.NavigateToSourceRequested += OnNavigateToSource;
            _surface.BuildProjectRequested += OnBuildProjectRequested;
            AwAuiBuildSyncService.Register(_surface);
            AwAuiBuildSyncService.RegisterBuffer(_filePath, _buffer);

            VerticalAlignment = VerticalAlignment.Stretch;
            HorizontalAlignment = HorizontalAlignment.Stretch;

            SetColumn(_resizeThumb, 0);
            SetColumn(_surface, 1);
            Children.Add(_resizeThumb);
            Children.Add(_surface);

            _buffer.Changed += OnTextBufferChanged;
            _host.TextView.Caret.PositionChanged += OnCaretPositionChanged;
            _controller.SplitVisibilityChanged += OnSplitVisibilityChanged;

            ApplyVisibility(_controller.IsPreviewVisible);

            Loaded += (_, _) =>
            {
                if (_controller.IsPreviewVisible && !_openedOnce)
                {
                    _openedOnce = true;
                    _ = _surface.OpenDocumentAsync(_filePath, variantId: null, textOverride: _buffer.CurrentSnapshot.GetText());
                }
            };
        }

        void OnSplitVisibilityChanged(bool visible)
        {
            ApplyVisibility(visible);
            if (visible)
            {
                _openedOnce = true;
                _ = _surface.OpenDocumentAsync(_filePath, variantId: null, textOverride: _buffer.CurrentSnapshot.GetText());
            }
        }

        void ApplyVisibility(bool visible)
        {
            if (visible)
            {
                Visibility = Visibility.Visible;
                Width = _paneWidth;
            }
            else
            {
                Visibility = Visibility.Collapsed;
                Width = 0;
            }
        }

        void OnTextBufferChanged(object sender, TextContentChangedEventArgs e)
        {
            if (AwAuiPackage.Current?.Options.LiveUpdateWhileTyping == false) return;
            string text = e.After.GetText();
            if (_controller.IsPreviewVisible)
            {
                if (!_openedOnce)
                {
                    _openedOnce = true;
                    _ = _surface.OpenDocumentAsync(_filePath, variantId: null, textOverride: text);
                }
                else
                {
                    _surface.ScheduleLiveUpdate(_filePath, text, debounceMs: 150);
                }
            }
            AwAuiBuildSyncService.NotifyBufferChanged(_filePath, text, excludeSurface: _surface);
        }

        void OnSelectionChanged(AwAuiSelectionObject selection)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (_disposed) return;
                ITrackSelection? track = (_serviceProvider?.GetService(typeof(STrackSelection))
                    ?? Package.GetGlobalService(typeof(STrackSelection))) as ITrackSelection;
                if (track is not null)
                {
                    _selectionContainer ??= new Microsoft.VisualStudio.Shell.SelectionContainer();
                    _selectionContainer.SelectedObjects = new object[] { selection };
                    _selectionContainer.SelectableObjects = _selectionContainer.SelectedObjects;
                    track.OnSelectChange(_selectionContainer);
                }
            });
        }

        void OnCaretPositionChanged(object sender, CaretPositionChangedEventArgs e)
        {
            if (!_controller.IsPreviewVisible) return;
            if (AwAuiPackage.Current?.Options.SyncSelectionWithCode == false) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastCaretSyncUtc).TotalMilliseconds < 90) return;
            _lastCaretSyncUtc = now;

            try
            {
                SnapshotPoint pt = e.NewPosition.BufferPosition;
                string lineText = pt.GetContainingLine().GetText();
                Match m = OpenTagRegex.Match(lineText);
                if (m.Success)
                {
                    string tag = m.Groups["tag"].Value;
                    string attrs = m.Groups["attrs"].Value;
                    string? id = IdAttrRegex.Match(attrs) is { Success: true } idm ? idm.Groups["v"].Value : null;
                    string? cls = ClassAttrRegex.Match(attrs) is { Success: true } clm ? clm.Groups["v"].Value : null;
                    _surface.HighlightFromCodeCaret(tag, id, cls);
                }
            }
            catch { }
        }

        void OnNavigateToSource(string sourcePath, int? sourceLine, int? sourceColumn)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                try
                {
                    string full = Path.IsPathRooted(sourcePath) ? sourcePath : ResolveRelative(sourcePath);
                    string normalizedTarget = AwAuiBuildSyncService.NormalizePath(full);
                    string normalizedCurrent = AwAuiBuildSyncService.NormalizePath(_filePath);
                    if (!string.IsNullOrEmpty(normalizedTarget)
                        && string.Equals(normalizedTarget, normalizedCurrent, StringComparison.OrdinalIgnoreCase))
                    {
                        if (sourceLine.HasValue)
                        {
                            ITextSnapshot snap = _host.TextView.TextSnapshot;
                            if (snap.LineCount > 0)
                            {
                                int clampedLine = Math.Max(0, Math.Min(sourceLine.Value, snap.LineCount - 1));
                                ITextSnapshotLine snapLine = snap.GetLineFromLineNumber(clampedLine);
                                int clampedCol = Math.Max(0, Math.Min(sourceColumn ?? 0, snapLine.Length));
                                SnapshotPoint targetPt = snapLine.Start + clampedCol;
                                _host.TextView.Caret.MoveTo(targetPt);
                                _host.TextView.ViewScroller.EnsureSpanVisible(
                                    new SnapshotSpan(targetPt, 0),
                                    EnsureSpanVisibleOptions.AlwaysCenter);
                            }
                        }
                        _host.TextView.VisualElement.Focus();
                        return;
                    }
                    if (File.Exists(full))
                    {
                        AwAuiPackage? pkg = await AwAuiPackage.EnsureLoadedAsync();
                        if (pkg is not null)
                            await pkg.NavigateToFilePositionAsync(full, sourceLine, sourceColumn);
                    }
                }
                catch { }
            });
        }

        string ResolveRelative(string rel)
        {
            string? dir = Path.GetDirectoryName(_filePath);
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
                var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
                AwAuiBuildSyncService.TriggerBuild(dte);
            });
        }

        public FrameworkElement VisualElement => this;
        public double MarginSize => Visibility == Visibility.Visible ? ActualWidth : 0;
        public bool Enabled => !_disposed;
        public ITextViewMargin? GetTextViewMargin(string marginName) =>
            string.Equals(marginName, MarginName, StringComparison.OrdinalIgnoreCase) ? this : null;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _buffer.Changed -= OnTextBufferChanged;
            _host.TextView.Caret.PositionChanged -= OnCaretPositionChanged;
            _controller.SplitVisibilityChanged -= OnSplitVisibilityChanged;
            _surface.SelectionChanged -= OnSelectionChanged;
            _surface.NavigateToSourceRequested -= OnNavigateToSource;
            _surface.BuildProjectRequested -= OnBuildProjectRequested;
            AwAuiBuildSyncService.UnregisterBuffer(_filePath, _buffer);
            AwAuiBuildSyncService.Unregister(_surface);
            _surface.Dispose();
        }
    }
}
