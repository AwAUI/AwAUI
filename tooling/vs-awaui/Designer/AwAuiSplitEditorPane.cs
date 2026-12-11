using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AwAUI.VisualStudio.Options;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;

namespace AwAUI.VisualStudio.Designer
{
    /// <summary>
    /// WPF XAML Designer-style Split Editor (<c>Design | Split | Code</c>, Horizontal/Vertical toggle,
    /// Swap Panes <c>⇄</c>) hosting Visual Studio's native <see cref="IVsCodeWindow"/> alongside
    /// <see cref="AwAuiDesignSurface"/> inside a single document tab.
    /// </summary>
    [ComVisible(true)]
    public sealed class AwAuiSplitEditorPane : WindowPane, IOleCommandTarget
    {
        static readonly Regex OpenTagRegex = new Regex(
            @"<(?<tag>[A-Za-z_][A-Za-z0-9_.-]*)(?<attrs>[^<>]*)",
            RegexOptions.Compiled);
        static readonly Regex IdAttrRegex = new Regex(@"\bid\s*=\s*""(?<v>[^""]+)""", RegexOptions.Compiled);
        static readonly Regex ClassAttrRegex = new Regex(@"\bclass\s*=\s*""(?<v>[^""]+)""", RegexOptions.Compiled);

        readonly AwAuiPackage _package;
        readonly string _filePath;
        readonly IVsTextLines _textBuffer;
        readonly IVsCodeWindow _codeWindow;
        readonly AwAuiDesignSurface _designSurface;
        readonly Grid _rootGrid;
        readonly Border _codeHostBorder;
        readonly Border _splitterBar;
        readonly GridSplitter _gridSplitter;

        IWpfTextViewHost? _wpfTextViewHost;
        ITextBuffer? _managedBuffer;
        Microsoft.VisualStudio.Shell.SelectionContainer? _selectionContainer;
        DefaultDesignerLayout _layout;
        bool _swapped;
        DateTime _lastCaretSyncUtc = DateTime.MinValue;

        public AwAuiSplitEditorPane(AwAuiPackage package, string filePath, IVsTextLines textBuffer, IVsCodeWindow codeWindow)
            : base(package)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _package = package;
            _filePath = filePath;
            _textBuffer = textBuffer;
            _codeWindow = codeWindow;
            _layout = package.Options.DefaultLayout;

            _designSurface = new AwAuiDesignSurface();
            _designSurface.NavigateToSourceRequested += OnNavigateToSource;
            _designSurface.SelectionChanged += OnDesignSelectionChanged;
            _designSurface.BuildProjectRequested += OnBuildProjectRequested;
            AwAuiBuildSyncService.Register(_designSurface);

            _codeHostBorder = new Border { Background = Brushes.Transparent };
            _gridSplitter = new GridSplitter
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = Brushes.Transparent,
                ShowsPreview = false,
            };
            _splitterBar = BuildWpfStyleSplitterBar();
            _rootGrid = new Grid();

            Content = _rootGrid;
            AttachNativeCodeEditorHost();
            ApplySplitLayout();

            _rootGrid.Loaded += (_, _) =>
            {
                if (_layout != DefaultDesignerLayout.CodeOnly)
                {
                    string? currentText = _managedBuffer?.CurrentSnapshot.GetText();
                    _ = _designSurface.OpenDocumentAsync(_filePath, variantId: null, textOverride: currentText);
                }
            };
        }

        void AttachNativeCodeEditorHost()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_codeWindow.GetPrimaryView(out IVsTextView vsView) == VSConstants.S_OK && vsView is not null)
            {
                var compModel = (IComponentModel?)Package.GetGlobalService(typeof(SComponentModel));
                var adapter = compModel?.GetService<IVsEditorAdaptersFactoryService>();
                _wpfTextViewHost = adapter?.GetWpfTextViewHost(vsView);
                if (_wpfTextViewHost is not null)
                {
                    _codeHostBorder.Child = _wpfTextViewHost.HostControl;
                    _managedBuffer = _wpfTextViewHost.TextView.TextBuffer;
                    _managedBuffer.Changed += OnTextBufferChanged;
                    _wpfTextViewHost.TextView.Caret.PositionChanged += OnCaretPositionChanged;
                }
            }
        }

        Border BuildWpfStyleSplitterBar()
        {
            var bar = new Border
            {
                Background = (Brush)Application.Current.TryFindResource(VsBrushes.CommandBarGradientBeginKey) ?? Brushes.DimGray,
                BorderBrush = (Brush)Application.Current.TryFindResource(VsBrushes.ToolWindowBorderKey) ?? Brushes.Gray,
                BorderThickness = new Thickness(0, 1, 0, 1),
                Padding = new Thickness(6, 2, 6, 2),
            };

            var dock = new DockPanel { LastChildFill = false };
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var btnDesign = MakeSplitterTab("Design", () => SetLayout(DefaultDesignerLayout.DesignOnly));
            var btnSplit = MakeSplitterTab("Split", () => SetLayout(_layout == DefaultDesignerLayout.SplitHorizontal ? DefaultDesignerLayout.SplitHorizontal : DefaultDesignerLayout.SplitVertical));
            var btnCode = MakeSplitterTab("Code", () => SetLayout(DefaultDesignerLayout.CodeOnly));
            var btnOrient = MakeSplitterTab("⇅ Orientation", () =>
            {
                _layout = _layout == DefaultDesignerLayout.SplitHorizontal
                    ? DefaultDesignerLayout.SplitVertical
                    : DefaultDesignerLayout.SplitHorizontal;
                ApplySplitLayout();
            });
            var btnSwap = MakeSplitterTab("⇄ Swap Panes", () =>
            {
                _swapped = !_swapped;
                ApplySplitLayout();
            });

            left.Children.Add(btnDesign);
            left.Children.Add(btnSplit);
            left.Children.Add(btnCode);
            left.Children.Add(new Separator { Margin = new Thickness(6, 2, 6, 2) });
            left.Children.Add(btnOrient);
            left.Children.Add(btnSwap);

            dock.Children.Add(left);
            DockPanel.SetDock(left, Dock.Left);

            var label = new TextBlock
            {
                Text = Path.GetFileName(_filePath),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Opacity = 0.75,
                Margin = new Thickness(0, 0, 6, 0),
            };
            dock.Children.Add(label);
            DockPanel.SetDock(label, Dock.Right);

            bar.Child = dock;
            return bar;
        }

        static Button MakeSplitterTab(string text, Action onClick)
        {
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 11,
            };
            btn.Click += (_, _) => onClick();
            return btn;
        }

        void SetLayout(DefaultDesignerLayout layout)
        {
            bool wasCodeOnly = _layout == DefaultDesignerLayout.CodeOnly;
            _layout = layout;
            ApplySplitLayout();
            if (wasCodeOnly && _layout != DefaultDesignerLayout.CodeOnly)
            {
                string? currentText = _managedBuffer?.CurrentSnapshot.GetText();
                _ = _designSurface.OpenDocumentAsync(_filePath, variantId: null, textOverride: currentText);
            }
        }

        void ApplySplitLayout()
        {
            _rootGrid.Children.Clear();
            _rootGrid.RowDefinitions.Clear();
            _rootGrid.ColumnDefinitions.Clear();

            UIElement firstPane = _swapped ? (UIElement)_codeHostBorder : _designSurface;
            UIElement secondPane = _swapped ? (UIElement)_designSurface : _codeHostBorder;

            if (_layout == DefaultDesignerLayout.CodeOnly)
            {
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(_splitterBar, 0);
                Grid.SetRow(_codeHostBorder, 1);
                _rootGrid.Children.Add(_splitterBar);
                _rootGrid.Children.Add(_codeHostBorder);
                return;
            }

            if (_layout == DefaultDesignerLayout.DesignOnly)
            {
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(_splitterBar, 0);
                Grid.SetRow(_designSurface, 1);
                _rootGrid.Children.Add(_splitterBar);
                _rootGrid.Children.Add(_designSurface);
                return;
            }

            if (_layout == DefaultDesignerLayout.SplitHorizontal)
            {
                // Classic WPF XAML Designer default: Design on top, Code on bottom (with draggable splitter + control bar)
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });

                Grid.SetRow(firstPane, 0);
                Grid.SetRow(_splitterBar, 1);
                Grid.SetRow(_gridSplitter, 2);
                Grid.SetRow(secondPane, 3);
                _gridSplitter.ResizeDirection = GridResizeDirection.Rows;
                _rootGrid.Children.Add(firstPane);
                _rootGrid.Children.Add(_splitterBar);
                _rootGrid.Children.Add(_gridSplitter);
                _rootGrid.Children.Add(secondPane);
            }
            else
            {
                // Side-by-side Split Vertical (Code left / Design right, or swapped)
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                _rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 180 });
                _rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
                _rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });

                Grid.SetRow(_splitterBar, 0);
                Grid.SetColumnSpan(_splitterBar, 3);

                UIElement leftPane = _swapped ? (UIElement)_designSurface : _codeHostBorder;
                UIElement rightPane = _swapped ? (UIElement)_codeHostBorder : _designSurface;

                Grid.SetRow(leftPane, 1); Grid.SetColumn(leftPane, 0);
                Grid.SetRow(_gridSplitter, 1); Grid.SetColumn(_gridSplitter, 1);
                Grid.SetRow(rightPane, 1); Grid.SetColumn(rightPane, 2);
                _gridSplitter.ResizeDirection = GridResizeDirection.Columns;

                _rootGrid.Children.Add(_splitterBar);
                _rootGrid.Children.Add(leftPane);
                _rootGrid.Children.Add(_gridSplitter);
                _rootGrid.Children.Add(rightPane);
            }
        }

        void OnTextBufferChanged(object sender, TextContentChangedEventArgs e)
        {
            if (_layout == DefaultDesignerLayout.CodeOnly) return;
            if (!_package.Options.LiveUpdateWhileTyping) return;
            _designSurface.ScheduleLiveUpdate(_filePath, e.After.GetText(), debounceMs: 150);
        }

        void OnCaretPositionChanged(object sender, CaretPositionChangedEventArgs e)
        {
            if (_layout == DefaultDesignerLayout.CodeOnly || !_package.Options.SyncSelectionWithCode) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastCaretSyncUtc).TotalMilliseconds < 90) return;
            _lastCaretSyncUtc = now;

            try
            {
                SnapshotPoint pt = e.NewPosition.BufferPosition;
                ITextSnapshotLine line = pt.GetContainingLine();
                string lineText = line.GetText();
                Match m = OpenTagRegex.Match(lineText);
                if (m.Success)
                {
                    string tag = m.Groups["tag"].Value;
                    string attrs = m.Groups["attrs"].Value;
                    string? id = IdAttrRegex.Match(attrs) is { Success: true } idm ? idm.Groups["v"].Value : null;
                    string? cls = ClassAttrRegex.Match(attrs) is { Success: true } clm ? clm.Groups["v"].Value : null;
                    _designSurface.HighlightFromCodeCaret(tag, id, cls);
                }
            }
            catch { }
        }

        void OnDesignSelectionChanged(AwAuiSelectionObject selection)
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
                    string targetPath = Path.IsPathRooted(sourcePath)
                        ? sourcePath
                        : ResolveRelativeSourcePath(sourcePath);

                    if (string.Equals(Path.GetFullPath(targetPath), Path.GetFullPath(_filePath), StringComparison.OrdinalIgnoreCase))
                    {
                        _wpfTextViewHost?.TextView.VisualElement.Focus();
                        return;
                    }

                    if (File.Exists(targetPath))
                    {
                        VsShellUtilities.OpenDocument(_package, targetPath, VSConstants.LOGVIEWID_Primary, out _, out _, out _);
                    }
                }
                catch { }
            });
        }

        string ResolveRelativeSourcePath(string relativePath)
        {
            string? dir = Path.GetDirectoryName(_filePath);
            while (!string.IsNullOrEmpty(dir))
            {
                string candidate = Path.Combine(dir!, relativePath);
                if (File.Exists(candidate)) return candidate;
                dir = Path.GetDirectoryName(dir);
            }
            return relativePath;
        }

        void OnBuildProjectRequested()
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var dte = await _package.GetServiceAsync(typeof(DTE)) as DTE;
                AwAuiBuildSyncService.TriggerBuild(dte);
            });
        }

        // Delegate editor commands (Save, Copy, Paste, Undo, Format, etc.) to the hosted IVsCodeWindow!
        int IOleCommandTarget.QueryStatus(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_codeWindow.GetPrimaryView(out IVsTextView view) == VSConstants.S_OK && view is IOleCommandTarget target)
                return target.QueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
            return (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_UNKNOWNGROUP;
        }

        int IOleCommandTarget.Exec(ref Guid pguidCmdGroup, uint nCmdID, uint nCmdexecopt, IntPtr pvaIn, IntPtr pvaOut)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_codeWindow.GetPrimaryView(out IVsTextView view) == VSConstants.S_OK && view is IOleCommandTarget target)
                return target.Exec(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut);
            return (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_UNKNOWNGROUP;
        }

        protected override void Dispose(bool disposing)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (disposing)
            {
                AwAuiBuildSyncService.Unregister(_designSurface);
                if (_managedBuffer is not null) _managedBuffer.Changed -= OnTextBufferChanged;
                if (_wpfTextViewHost is not null) _wpfTextViewHost.TextView.Caret.PositionChanged -= OnCaretPositionChanged;
                _designSurface.Dispose();
                try { _codeWindow.Close(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
