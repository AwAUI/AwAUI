using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AwAUI.VisualStudio.Lsp;
using Newtonsoft.Json.Linq;

namespace AwAUI.VisualStudio.Designer
{
    /// <summary>
    /// WPF XAML Designer-inspired Live Preview Artboard for AwAUI (<c>.awaui</c>).
    /// Supports Design Mode (AdornerLayer selection, box-model margin/padding guides, bidirectional code sync, F4 Properties)
    /// and Interactive Mode (live pointer, wheel, keyboard &amp; IME input), Zoom/Pan, 8-edge Artboard resize grips,
    /// multi-variant switching, Dark/HC/RTL/DPR toggles, Safe Mode ("Disable project code"), and Live Props.
    /// </summary>
    public partial class AwAuiDesignSurface : UserControl, IDisposable
    {
        readonly string _sessionId = Guid.NewGuid().ToString("N");
        readonly List<string> _variantIds = new List<string>();
        readonly List<AwAuiLivePropItem> _liveProps = new List<AwAuiLivePropItem>();
        readonly List<PropControlEntry> _propControls = new List<PropControlEntry>();

        readonly object _cmdQueueLock = new object();
        readonly Queue<(JObject Cmd, bool Coalesceable)> _cmdQueue = new Queue<(JObject Cmd, bool Coalesceable)>();

        string? _currentFilePath;
        string? _activeVariantId;
        double _artboardWidth = 640;
        double _artboardHeight = 420;
        double _renderScale = 1.0;
        double _zoom = 1.0;
        bool _autoFitZoom = true;
        int _backdropIndex; // 0=Checker, 1=Light, 2=Dark
        bool _isDesignMode;
        bool _suppressEvents;
        bool _updatingPropsUi;
        bool _sessionOpened;
        bool _reattachReloadInFlight;
        bool _cmdPumpRunning;
        CancellationTokenSource? _liveEditCts;
        AwAuiInspectSnapshot? _lastHover;
        AwAuiInspectSnapshot? _selectedElement;
        bool _disposed;

        sealed class PropControlEntry
        {
            public string Name { get; }
            public string TypeName { get; }
            public FrameworkElement Control { get; }
            public string LastCommittedValue { get; set; }

            public PropControlEntry(string name, string typeName, FrameworkElement control, string initialValue)
            {
                Name = name;
                TypeName = typeName;
                Control = control;
                LastCommittedValue = initialValue;
            }
        }

        public AwAuiDesignSurface()
        {
            _suppressEvents = true;
            InitializeComponent();
            _suppressEvents = false;
            PreviewKeyDown += OnSurfaceKeyDown;
            PreviewKeyUp += OnSurfaceKeyUp;
            TextInput += OnSurfaceTextInput;
            AwAuiRpcService.Instance.RpcChannelReattached += OnRpcChannelReattached;
        }

        void OnRpcChannelReattached()
        {
            if (!_disposed && _sessionOpened && !string.IsNullOrWhiteSpace(_currentFilePath))
                _ = ReloadAsync();
        }

        public string SessionId => _sessionId;
        public string? CurrentFilePath => _currentFilePath;
        public bool IsPinned => PinToggle.IsChecked == true;

        public event Action<string, int?, int?>? NavigateToSourceRequested;
        public event Action<AwAuiSelectionObject>? SelectionChanged;
        public event Action? BuildProjectRequested;

        public void ShowPinButton(bool visible)
        {
            PinToggle.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public async Task OpenDocumentAsync(string filePath, string? variantId = null, string? textOverride = null)
        {
            if (_disposed || string.IsNullOrWhiteSpace(filePath)) return;
            bool fileChanged = !string.Equals(_currentFilePath, filePath, StringComparison.OrdinalIgnoreCase);
            _currentFilePath = filePath;
            if (fileChanged)
            {
                _activeVariantId = variantId;
                _lastHover = null;
                _selectedElement = null;
            }
            else if (variantId is not null)
            {
                _activeVariantId = variantId;
            }

            bool safeMode = false;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                SetStatus("Loading preview...");
                ClearAdorners();
                safeMode = DisableProjectCodeToggle.IsChecked == true;
            });

            AwAuiOutputLog.Info("Preview", $"Opening preview: {filePath} (session={_sessionId}, variant={variantId ?? _activeVariantId ?? "<default>"}, safeMode={safeMode})");
            JObject? reply;
            try
            {
                reply = await AwAuiRpcService.Instance
                    .OpenPreviewAsync(_sessionId, filePath, variantId ?? _activeVariantId, textOverride, safeMode)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AwAuiOutputLog.Error("Preview", $"OpenPreviewAsync threw for {filePath}", ex);
                await Dispatcher.InvokeAsync(() => ShowError(ex.Message, needsBuild: false));
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                if (reply is null)
                    ShowError("AwAUI preview server returned no response. Try rebuilding or reloading the preview.", needsBuild: false);
                else
                    ApplyReply(reply);
            });
        }

        public void ScheduleLiveUpdate(string filePath, string unsavedText, int debounceMs = 150)
        {
            if (_disposed || string.IsNullOrWhiteSpace(filePath)) return;
            if (string.IsNullOrWhiteSpace(_currentFilePath))
                _currentFilePath = filePath;

            _liveEditCts?.Cancel();
            _liveEditCts?.Dispose();
            var cts = new CancellationTokenSource();
            _liveEditCts = cts;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(debounceMs, cts.Token).ConfigureAwait(false);
                    if (cts.IsCancellationRequested) return;
                    JObject? reply = await AwAuiRpcService.Instance
                        .UpdatePreviewAsync(_sessionId, filePath, unsavedText, cts.Token)
                        .ConfigureAwait(false);
                    if (!cts.IsCancellationRequested)
                        await Dispatcher.InvokeAsync(() => ApplyReply(reply));
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    await Dispatcher.InvokeAsync(() => ShowError(ex.Message, needsBuild: false));
                }
            });
        }

        /// <summary>Code-to-Design bidirectional sync: highlights the rendered element matching the editor caret.</summary>
        public void HighlightFromCodeCaret(string? tag, string? elementId, string? className)
        {
            if (_disposed || !_isDesignMode || string.IsNullOrWhiteSpace(_currentFilePath)) return;
            var cmd = new JObject { ["cmd"] = "highlight" };
            if (!string.IsNullOrEmpty(tag)) cmd["tag"] = tag;
            if (!string.IsNullOrEmpty(elementId)) cmd["elementId"] = elementId;
            if (!string.IsNullOrEmpty(className)) cmd["className"] = className;

            _ = Task.Run(async () =>
            {
                try
                {
                    JObject? reply = await AwAuiRpcService.Instance.SendPreviewCommandAsync(_sessionId, cmd).ConfigureAwait(false);
                    if (reply?["info"] is JObject infoObj)
                    {
                        AwAuiInspectSnapshot snap = ParseInspect(infoObj);
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (snap.Found)
                            {
                                _selectedElement = snap;
                                RenderSelectionAdorner(snap);
                                RaiseSelectionChanged();
                            }
                        });
                    }
                }
                catch { }
            });
        }

        public async Task ReloadAsync(string? unsavedText = null)
        {
            string? filePath = _currentFilePath;
            if (_disposed || string.IsNullOrWhiteSpace(filePath)) return;

            string? variant = _activeVariantId;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                if (VariantCombo.SelectedIndex >= 0 && VariantCombo.SelectedIndex < _variantIds.Count)
                    variant = _variantIds[VariantCombo.SelectedIndex];
            });

            await OpenDocumentAsync(filePath!, variant, unsavedText).ConfigureAwait(false);
        }

        void ApplyReply(JObject? reply)
        {
            if (_disposed) return;
            if (reply is null)
            {
                ShowError("Preview server returned no response.", needsBuild: false);
                return;
            }
            string type = reply["type"]?.ToString() ?? string.Empty;

            if (type == "noop" || type == "ignored")
            {
                if (!_reattachReloadInFlight && !string.IsNullOrWhiteSpace(_currentFilePath))
                {
                    _reattachReloadInFlight = true;
                    _ = ReloadAsync();
                }
                return;
            }

            if (type == "error" || type == "compileError")
            {
                bool needsBuild = reply["needsBuild"]?.Value<bool>() == true;
                ShowError(reply["error"]?.ToString() ?? "Preview error.", needsBuild);
                return;
            }

            if (type == "inspectResult")
            {
                if (reply["info"] is JObject infoObj)
                {
                    AwAuiInspectSnapshot snap = ParseInspect(infoObj);
                    _lastHover = snap;
                    RenderHoverAdorner(snap);
                }
                return;
            }

            if (type == "frame")
            {
                _sessionOpened = true;
                _reattachReloadInFlight = false;
                string? err = reply["error"]?.Type == JTokenType.String ? reply["error"]!.ToString() : null;
                if (!string.IsNullOrEmpty(err))
                    ShowError(err!, needsBuild: false);
                else
                    HideError();

                if (reply["scale"] is JToken scTok && double.TryParse(scTok.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sc) && sc > 0)
                    _renderScale = sc;

                string? pngB64 = reply["pngBase64"]?.ToString();
                if (!string.IsNullOrEmpty(pngB64))
                {
                    byte[] bytes = Convert.FromBase64String(pngB64!);
                    var bmp = new BitmapImage();
                    using (var ms = new MemoryStream(bytes))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                    }
                    bmp.Freeze();
                    PreviewImage.Source = bmp;
                    double logicalW = bmp.PixelWidth / _renderScale;
                    double logicalH = bmp.PixelHeight / _renderScale;
                    PreviewImage.Width = logicalW;
                    PreviewImage.Height = logicalH;
                    AdornerCanvas.Width = logicalW;
                    AdornerCanvas.Height = logicalH;
                    _artboardWidth = logicalW;
                    _artboardHeight = logicalH;
                    if (_autoFitZoom) ApplyFitZoom();
                }

                string? cursorName = reply["cursor"]?.ToString();
                PreviewImage.Cursor = _isDesignMode ? Cursors.Arrow : MapWpfCursor(cursorName);

                int w = reply["width"]?.Value<int>() ?? (int)_artboardWidth;
                int h = reply["height"]?.Value<int>() ?? (int)_artboardHeight;
                long msTime = reply["frameMs"]?.Value<long>() ?? 0;
                SetStatus($"{w}×{h} · {msTime}ms · {(_isDesignMode ? "Design" : "Interactive")}");
                AwAuiOutputLog.Info("Preview", $"Rendered frame: {Path.GetFileName(_currentFilePath ?? string.Empty)} {w}x{h} @{_renderScale:0.##}x ({msTime}ms)");

                if (reply["variants"] is JArray variants && variants.Count > 0)
                {
                    _suppressEvents = true;
                    try
                    {
                        _variantIds.Clear();
                        VariantCombo.Items.Clear();
                        foreach (JToken v in variants)
                        {
                            string id = v["Id"]?.ToString() ?? string.Empty;
                            string name = v["Name"]?.ToString() ?? id;
                            int vw = v["Width"]?.Value<int>() ?? 640;
                            int vh = v["Height"]?.Value<int>() ?? 420;
                            _variantIds.Add(id);
                            VariantCombo.Items.Add($"{name} ({vw}×{vh})");
                        }

                        int selectedIdx = -1;
                        if (!string.IsNullOrEmpty(_activeVariantId))
                        {
                            selectedIdx = _variantIds.FindIndex(id => string.Equals(id, _activeVariantId, StringComparison.Ordinal));
                        }
                        if (selectedIdx < 0 && VariantCombo.Items.Count > 0)
                        {
                            selectedIdx = 0;
                            _activeVariantId = _variantIds[0];
                        }
                        if (selectedIdx >= 0)
                            VariantCombo.SelectedIndex = selectedIdx;
                    }
                    finally
                    {
                        _suppressEvents = false;
                    }
                }

                if (reply["props"] is JArray propsArr)
                {
                    RebuildPropsPanel(propsArr);
                    RaiseSelectionChanged();
                }
            }
        }

        void RebuildPropsPanel(JArray propsArr)
        {
            var incoming = new List<AwAuiLivePropItem>(propsArr.Count);
            foreach (JToken p in propsArr)
            {
                incoming.Add(new AwAuiLivePropItem
                {
                    Name = p["Name"]?.ToString() ?? string.Empty,
                    TypeName = p["TypeName"]?.ToString() ?? "String",
                    CurrentValue = p["CurrentValue"]?.ToString() ?? string.Empty,
                });
            }

            _liveProps.Clear();
            _liveProps.AddRange(incoming);

            bool schemaMatches = incoming.Count == _propControls.Count;
            if (schemaMatches)
            {
                for (int i = 0; i < incoming.Count; i++)
                {
                    if (!string.Equals(incoming[i].Name, _propControls[i].Name, StringComparison.Ordinal)
                        || !string.Equals(incoming[i].TypeName, _propControls[i].TypeName, StringComparison.OrdinalIgnoreCase))
                    {
                        schemaMatches = false;
                        break;
                    }
                }
            }

            if (schemaMatches)
            {
                _updatingPropsUi = true;
                try
                {
                    for (int i = 0; i < incoming.Count; i++)
                    {
                        AwAuiLivePropItem item = incoming[i];
                        PropControlEntry entry = _propControls[i];
                        if (entry.Control is CheckBox cb)
                        {
                            bool desired = string.Equals(item.CurrentValue, "true", StringComparison.OrdinalIgnoreCase);
                            if (!cb.IsKeyboardFocused && cb.IsChecked != desired)
                                cb.IsChecked = desired;
                            entry.LastCommittedValue = desired ? "true" : "false";
                        }
                        else if (entry.Control is TextBox tb)
                        {
                            if (!tb.IsKeyboardFocused)
                            {
                                if (!string.Equals(tb.Text, item.CurrentValue, StringComparison.Ordinal))
                                    tb.Text = item.CurrentValue;
                                entry.LastCommittedValue = item.CurrentValue;
                            }
                        }
                    }
                }
                finally
                {
                    _updatingPropsUi = false;
                }
                return;
            }

            _propControls.Clear();
            PropsPanel.Children.Clear();
            _updatingPropsUi = true;
            try
            {
                foreach (AwAuiLivePropItem item in incoming)
                {
                    var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{item.Name} ({item.TypeName})",
                        FontSize = 11,
                        Opacity = 0.8,
                        Margin = new Thickness(0, 0, 0, 2),
                    });

                    if (string.Equals(item.TypeName, "Boolean", StringComparison.OrdinalIgnoreCase))
                    {
                        bool isChecked = string.Equals(item.CurrentValue, "true", StringComparison.OrdinalIgnoreCase);
                        var cb = new CheckBox { IsChecked = isChecked };
                        var entry = new PropControlEntry(item.Name, item.TypeName, cb, isChecked ? "true" : "false");
                        cb.Checked += (_, _) => CommitLiveProp(entry, "true");
                        cb.Unchecked += (_, _) => CommitLiveProp(entry, "false");
                        _propControls.Add(entry);
                        row.Children.Add(cb);
                    }
                    else
                    {
                        var tb = new TextBox { Text = item.CurrentValue, Padding = new Thickness(4, 2, 4, 2) };
                        var entry = new PropControlEntry(item.Name, item.TypeName, tb, item.CurrentValue);
                        tb.LostFocus += (_, _) => CommitLiveProp(entry, tb.Text);
                        tb.KeyDown += (_, e) =>
                        {
                            if (e.Key == Key.Return)
                            {
                                CommitLiveProp(entry, tb.Text);
                                e.Handled = true;
                            }
                        };
                        _propControls.Add(entry);
                        row.Children.Add(tb);
                    }

                    PropsPanel.Children.Add(row);
                }
            }
            finally
            {
                _updatingPropsUi = false;
            }
        }

        void CommitLiveProp(PropControlEntry entry, string value)
        {
            if (_updatingPropsUi) return;
            if (string.Equals(entry.LastCommittedValue, value, StringComparison.Ordinal))
                return;
            entry.LastCommittedValue = value;
            SetLiveProp(entry.Name, value);
        }

        void SetLiveProp(string name, string value)
        {
            SendCommandFireAndForget(new JObject
            {
                ["cmd"] = "setProp",
                ["name"] = name,
                ["value"] = value,
            });
        }

        void SendCommandOrdered(JObject cmd, bool coalesceable = false)
        {
            if (_disposed || !_sessionOpened) return;

            bool startPump = false;
            lock (_cmdQueueLock)
            {
                if (coalesceable && _cmdQueue.Count > 0)
                {
                    // Coalesce ONLY consecutive tail move/inspect entries so pointer down/up NEVER get reordered or skipped!
                    var items = _cmdQueue.ToArray();
                    if (items[items.Length - 1].Coalesceable)
                    {
                        items[items.Length - 1] = (cmd, true);
                        _cmdQueue.Clear();
                        for (int i = 0; i < items.Length; i++)
                            _cmdQueue.Enqueue(items[i]);
                    }
                    else
                    {
                        _cmdQueue.Enqueue((cmd, true));
                    }
                }
                else
                {
                    _cmdQueue.Enqueue((cmd, coalesceable));
                }

                if (!_cmdPumpRunning)
                {
                    _cmdPumpRunning = true;
                    startPump = true;
                }
            }

            if (startPump)
                _ = Task.Run(PumpCommandQueueAsync);
        }

        async Task PumpCommandQueueAsync()
        {
            try
            {
                while (!_disposed)
                {
                    JObject? nextCmd = null;
                    lock (_cmdQueueLock)
                    {
                        if (_cmdQueue.Count == 0)
                        {
                            _cmdPumpRunning = false;
                            return;
                        }
                        nextCmd = _cmdQueue.Dequeue().Cmd;
                    }

                    if (nextCmd is null) continue;

                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                        JObject? reply = await AwAuiRpcService.Instance
                            .SendPreviewCommandAsync(_sessionId, nextCmd, cts.Token)
                            .ConfigureAwait(false);
                        if (reply is not null && !_disposed)
                            await Dispatcher.InvokeAsync(() => ApplyReply(reply));
                    }
                    catch (OperationCanceledException) { }
                    catch { }
                }
            }
            finally
            {
                lock (_cmdQueueLock)
                {
                    _cmdPumpRunning = false;
                }
            }
        }

        void SendCommandFireAndForget(JObject cmd) => SendCommandOrdered(cmd, coalesceable: false);

        void SendCoalescedMove(JObject cmd) => SendCommandOrdered(cmd, coalesceable: true);

        // ------------------------------------------------------------------
        // WPF Adorner Rendering (Hover + Selection + Box-Model Margin/Padding)
        // ------------------------------------------------------------------

        void RenderHoverAdorner(AwAuiInspectSnapshot snap)
        {
            if (!_isDesignMode || !snap.Found)
            {
                HoverRect.Visibility = Visibility.Collapsed;
                return;
            }
            Canvas.SetLeft(HoverRect, snap.X);
            Canvas.SetTop(HoverRect, snap.Y);
            HoverRect.Width = Math.Max(1, snap.Width);
            HoverRect.Height = Math.Max(1, snap.Height);
            HoverRect.Visibility = Visibility.Visible;
        }

        void RenderSelectionAdorner(AwAuiInspectSnapshot snap)
        {
            if (!_isDesignMode || !snap.Found)
            {
                ClearAdorners();
                return;
            }

            double w = Math.Max(1, snap.Width);
            double h = Math.Max(1, snap.Height);

            // Margin band strictly outside border box (orange)
            double mLeft = Math.Max(0, snap.MarginLeft);
            double mTop = Math.Max(0, snap.MarginTop);
            double mRight = Math.Max(0, snap.MarginRight);
            double mBottom = Math.Max(0, snap.MarginBottom);
            if (mLeft > 0 || mTop > 0 || mRight > 0 || mBottom > 0)
            {
                Canvas.SetLeft(MarginRect, snap.X - mLeft);
                Canvas.SetTop(MarginRect, snap.Y - mTop);
                MarginRect.Width = w + mLeft + mRight;
                MarginRect.Height = h + mTop + mBottom;
                MarginRect.BorderThickness = new Thickness(mLeft, mTop, mRight, mBottom);
                MarginRect.Visibility = Visibility.Visible;
            }
            else
            {
                MarginRect.Visibility = Visibility.Collapsed;
            }

            // Padding band strictly between border box and content box (green)
            double pLeft = Math.Max(0, snap.PaddingLeft);
            double pTop = Math.Max(0, snap.PaddingTop);
            double pRight = Math.Max(0, snap.PaddingRight);
            double pBottom = Math.Max(0, snap.PaddingBottom);
            if (pLeft > 0 || pTop > 0 || pRight > 0 || pBottom > 0)
            {
                if (pLeft + pRight > w)
                {
                    double sx = w / (pLeft + pRight);
                    pLeft *= sx;
                    pRight *= sx;
                }
                if (pTop + pBottom > h)
                {
                    double sy = h / (pTop + pBottom);
                    pTop *= sy;
                    pBottom *= sy;
                }
                Canvas.SetLeft(PaddingRect, snap.X);
                Canvas.SetTop(PaddingRect, snap.Y);
                PaddingRect.Width = w;
                PaddingRect.Height = h;
                PaddingRect.BorderThickness = new Thickness(pLeft, pTop, pRight, pBottom);
                PaddingRect.Visibility = Visibility.Visible;
            }
            else
            {
                PaddingRect.Visibility = Visibility.Collapsed;
            }

            // Blue selection adorner border
            Canvas.SetLeft(SelectionRect, snap.X);
            Canvas.SetTop(SelectionRect, snap.Y);
            SelectionRect.Width = w;
            SelectionRect.Height = h;
            SelectionRect.Visibility = Visibility.Visible;

            // Floating tag & size badge
            string cls = string.IsNullOrWhiteSpace(snap.Classes) ? string.Empty : "." + snap.Classes.Replace(" ", ".");
            string idPart = string.IsNullOrWhiteSpace(snap.Id) ? string.Empty : "#" + snap.Id;
            AdornerBadgeText.Text = $"<{snap.Tag}{idPart}{cls}> {snap.Width:0}×{snap.Height:0}";
            Canvas.SetLeft(AdornerBadge, Math.Max(0, snap.X));
            Canvas.SetTop(AdornerBadge, Math.Max(0, snap.Y - 22));
            AdornerBadge.Visibility = Visibility.Visible;
        }

        void ClearAdorners()
        {
            HoverRect.Visibility = Visibility.Collapsed;
            MarginRect.Visibility = Visibility.Collapsed;
            PaddingRect.Visibility = Visibility.Collapsed;
            SelectionRect.Visibility = Visibility.Collapsed;
            AdornerBadge.Visibility = Visibility.Collapsed;
        }

        void RaiseSelectionChanged()
        {
            SelectionChanged?.Invoke(new AwAuiSelectionObject(_selectedElement, _liveProps, SetLiveProp));
        }

        // ------------------------------------------------------------------
        // Pointer / Wheel / Keyboard Forwarding & Design Mode Selection
        // ------------------------------------------------------------------

        Point GetLogicalPreviewPoint(MouseEventArgs e)
        {
            Point pt = e.GetPosition(PreviewImage);
            double x = Math.Max(0, Math.Min(_artboardWidth, pt.X));
            double y = Math.Max(0, Math.Min(_artboardHeight, pt.Y));
            return new Point(x, y);
        }

        void PreviewImage_MouseMove(object sender, MouseEventArgs e)
        {
            Point pt = GetLogicalPreviewPoint(e);
            if (_isDesignMode)
            {
                SendCoalescedMove(new JObject { ["cmd"] = "inspect", ["x"] = pt.X, ["y"] = pt.Y });
            }
            else
            {
                int buttons = GetMouseButtonsMask(e);
                SendCoalescedMove(new JObject
                {
                    ["cmd"] = "pointer",
                    ["kind"] = "move",
                    ["x"] = pt.X,
                    ["y"] = pt.Y,
                    ["button"] = -1,
                    ["buttons"] = buttons,
                });
            }
        }

        void PreviewImage_MouseDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ArtboardContentHost.Focus();
            Keyboard.Focus(ArtboardContentHost);
            Point pt = GetLogicalPreviewPoint(e);
            if (_isDesignMode)
            {
                if (_lastHover is { Found: true })
                {
                    SelectInspectedElement(_lastHover);
                }
                else
                {
                    _ = InspectAndSelectAtAsync(pt.X, pt.Y);
                }
                return;
            }

            PreviewImage.CaptureMouse();
            int btn = MapMouseButton(e.ChangedButton);
            int buttons = GetMouseButtonsMask(e);
            // Ensure hit-testing hover/target is updated at the exact click point right before pointer down
            SendCommandOrdered(new JObject
            {
                ["cmd"] = "pointer",
                ["kind"] = "move",
                ["x"] = pt.X,
                ["y"] = pt.Y,
                ["button"] = -1,
                ["buttons"] = 0,
            }, coalesceable: false);
            SendCommandOrdered(new JObject
            {
                ["cmd"] = "pointer",
                ["kind"] = "down",
                ["x"] = pt.X,
                ["y"] = pt.Y,
                ["button"] = btn,
                ["buttons"] = buttons,
            }, coalesceable: false);
        }

        void PreviewImage_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (PreviewImage.IsMouseCaptured)
                PreviewImage.ReleaseMouseCapture();
            if (_isDesignMode) return;
            e.Handled = true;
            Point pt = GetLogicalPreviewPoint(e);
            SendCommandOrdered(new JObject
            {
                ["cmd"] = "pointer",
                ["kind"] = "up",
                ["x"] = pt.X,
                ["y"] = pt.Y,
                ["button"] = MapMouseButton(e.ChangedButton),
                ["buttons"] = GetMouseButtonsMask(e),
            }, coalesceable: false);
        }

        void SelectInspectedElement(AwAuiInspectSnapshot snap)
        {
            _selectedElement = snap;
            RenderSelectionAdorner(snap);
            RaiseSelectionChanged();
            if (!string.IsNullOrEmpty(snap.SourcePath))
                NavigateToSourceRequested?.Invoke(snap.SourcePath, snap.SourceLine, snap.SourceColumn);
        }

        async Task InspectAndSelectAtAsync(double x, double y)
        {
            if (_disposed || !_sessionOpened) return;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                JObject? reply = await AwAuiRpcService.Instance
                    .SendPreviewCommandAsync(_sessionId, new JObject { ["cmd"] = "inspect", ["x"] = x, ["y"] = y }, cts.Token)
                    .ConfigureAwait(false);
                if (_disposed || reply?["info"] is not JObject infoObj) return;
                AwAuiInspectSnapshot snap = ParseInspect(infoObj);
                if (!snap.Found) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || !_isDesignMode) return;
                    _lastHover = snap;
                    SelectInspectedElement(snap);
                });
            }
            catch { }
        }

        void PreviewImage_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_isDesignMode)
            {
                _lastHover = null;
                HoverRect.Visibility = Visibility.Collapsed;
                return;
            }
            SendCommandFireAndForget(new JObject
            {
                ["cmd"] = "pointer",
                ["kind"] = "leave",
                ["x"] = 0,
                ["y"] = 0,
                ["button"] = -1,
                ["buttons"] = 0,
            });
        }

        void PreviewImage_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control || _isDesignMode) return;
            e.Handled = true;
            Point pt = e.GetPosition(PreviewImage);
            SendCommandFireAndForget(new JObject
            {
                ["cmd"] = "wheel",
                ["x"] = pt.X,
                ["y"] = pt.Y,
                ["deltaY"] = -e.Delta,
                ["deltaX"] = 0,
            });
        }

        void OnSurfaceKeyDown(object sender, KeyEventArgs e)
        {
            if (_isDesignMode || !ArtboardContentHost.IsKeyboardFocusWithin) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            bool meta = (Keyboard.Modifiers & ModifierKeys.Windows) != 0;
            string domKey = MapWpfKeyToDom(key);

            if (IsNavigationKey(key))
                e.Handled = true;

            SendCommandFireAndForget(new JObject
            {
                ["cmd"] = "key",
                ["kind"] = "down",
                ["key"] = domKey,
                ["shift"] = shift,
                ["ctrl"] = ctrl,
                ["alt"] = alt,
                ["meta"] = meta,
            });

            // Setting e.Handled = true on Space suppresses WPF TextInput; forward " " so text inputs still receive spaces.
            if (key == Key.Space && !ctrl && !alt && !meta)
            {
                SendCommandFireAndForget(new JObject
                {
                    ["cmd"] = "text",
                    ["text"] = " ",
                });
            }
        }

        void OnSurfaceKeyUp(object sender, KeyEventArgs e)
        {
            if (_isDesignMode || !ArtboardContentHost.IsKeyboardFocusWithin) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            string domKey = MapWpfKeyToDom(key);

            if (IsNavigationKey(key))
                e.Handled = true;

            SendCommandFireAndForget(new JObject
            {
                ["cmd"] = "key",
                ["kind"] = "up",
                ["key"] = domKey,
                ["shift"] = (Keyboard.Modifiers & ModifierKeys.Shift) != 0,
                ["ctrl"] = (Keyboard.Modifiers & ModifierKeys.Control) != 0,
                ["alt"] = (Keyboard.Modifiers & ModifierKeys.Alt) != 0,
                ["meta"] = (Keyboard.Modifiers & ModifierKeys.Windows) != 0,
            });
        }

        void OnSurfaceTextInput(object sender, TextCompositionEventArgs e)
        {
            if (_isDesignMode || !ArtboardContentHost.IsKeyboardFocusWithin || string.IsNullOrEmpty(e.Text)) return;
            if (e.Text.Length == 1 && char.IsControl(e.Text[0])) return;
            e.Handled = true;
            SendCommandFireAndForget(new JObject
            {
                ["cmd"] = "text",
                ["text"] = e.Text,
            });
        }

        static bool IsNavigationKey(Key key) => key switch
        {
            Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down
                or Key.Space or Key.Return or Key.Back or Key.Delete
                or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Escape => true,
            _ => false,
        };

        static string MapWpfKeyToDom(Key key)
        {
            if (key >= Key.A && key <= Key.Z)
                return ((char)('a' + (key - Key.A))).ToString();
            if (key >= Key.D0 && key <= Key.D9)
                return ((char)('0' + (key - Key.D0))).ToString();
            if (key >= Key.NumPad0 && key <= Key.NumPad9)
                return ((char)('0' + (key - Key.NumPad0))).ToString();

            return key switch
            {
                Key.Return => "Enter",
                Key.Back => "Backspace",
                Key.Left => "ArrowLeft",
                Key.Right => "ArrowRight",
                Key.Up => "ArrowUp",
                Key.Down => "ArrowDown",
                Key.Escape => "Escape",
                Key.Tab => "Tab",
                Key.Delete => "Delete",
                Key.Home => "Home",
                Key.End => "End",
                Key.PageUp => "PageUp",
                Key.PageDown => "PageDown",
                Key.Space => " ",
                _ => key.ToString(),
            };
        }

        // ------------------------------------------------------------------
        // Artboard Zoom, Backdrop, Resize Grips, and Toolbar Events
        // ------------------------------------------------------------------

        void ArtboardScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_autoFitZoom) ApplyFitZoom();
        }

        void ApplyFitZoom()
        {
            if (ArtboardScroll.ActualWidth <= 40 || ArtboardScroll.ActualHeight <= 40) return;
            double availW = Math.Max(100, ArtboardScroll.ActualWidth - 36);
            double availH = Math.Max(100, ArtboardScroll.ActualHeight - 36);
            double fit = Math.Min(1.0, Math.Min(availW / Math.Max(1, _artboardWidth), availH / Math.Max(1, _artboardHeight)));
            SetZoom(Math.Max(0.15, Math.Min(2.0, fit)));
        }

        void ArtboardScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            _autoFitZoom = false;
            double factor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
            SetZoom(Math.Max(0.15, Math.Min(4.0, _zoom * factor)));
        }

        void SetZoom(double zoom)
        {
            _zoom = zoom;
            ArtboardZoomTransform.ScaleX = _zoom;
            ArtboardZoomTransform.ScaleY = _zoom;
            RenderOptions.SetBitmapScalingMode(PreviewImage,
                Math.Abs(_zoom - Math.Round(_zoom)) < 0.01 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        }

        void ZoomCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents || ZoomCombo.SelectedItem is not ComboBoxItem item) return;
            string text = item.Content?.ToString() ?? "Fit All";
            if (text == "Fit All")
            {
                _autoFitZoom = true;
                ApplyFitZoom();
            }
            else if (double.TryParse(text.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double pct))
            {
                _autoFitZoom = false;
                SetZoom(pct / 100.0);
            }
        }

        void BackdropButton_Click(object sender, RoutedEventArgs e)
        {
            _backdropIndex = (_backdropIndex + 1) % 3;
            switch (_backdropIndex)
            {
                case 0:
                    ArtboardBorder.Background = (Brush)FindResource("CheckerboardBrush");
                    BackdropButton.Content = "Checker";
                    break;
                case 1:
                    ArtboardBorder.Background = Brushes.White;
                    BackdropButton.Content = "Light";
                    break;
                case 2:
                    ArtboardBorder.Background = new SolidColorBrush(Color.FromRgb(18, 20, 24));
                    BackdropButton.Content = "Dark Bg";
                    break;
            }
        }

        void ResizeRightThumb_DragDelta(object sender, DragDeltaEventArgs e) => ApplyArtboardDragResize(e.HorizontalChange, 0);
        void ResizeBottomThumb_DragDelta(object sender, DragDeltaEventArgs e) => ApplyArtboardDragResize(0, e.VerticalChange);
        void ResizeCornerThumb_DragDelta(object sender, DragDeltaEventArgs e) => ApplyArtboardDragResize(e.HorizontalChange, e.VerticalChange);

        void ApplyArtboardDragResize(double dx, double dy)
        {
            _artboardWidth = Math.Max(160, Math.Min(2560, _artboardWidth + dx));
            _artboardHeight = Math.Max(120, Math.Min(1600, _artboardHeight + dy));
            PreviewImage.Width = _artboardWidth;
            PreviewImage.Height = _artboardHeight;
            AdornerCanvas.Width = _artboardWidth;
            AdornerCanvas.Height = _artboardHeight;
            ResizeHintText.Text = $"{(int)_artboardWidth} × {(int)_artboardHeight}";
            ResizeHintBadge.Visibility = Visibility.Visible;
        }

        void ResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            ResizeHintBadge.Visibility = Visibility.Collapsed;
            SendCommandFireAndForget(new JObject
            {
                ["cmd"] = "env",
                ["width"] = (int)_artboardWidth,
                ["height"] = (int)_artboardHeight,
            });
        }

        void DesignModeToggle_Click(object sender, RoutedEventArgs e)
        {
            _isDesignMode = true;
            DesignModeToggle.IsChecked = true;
            InteractiveModeToggle.IsChecked = false;
            PreviewImage.Cursor = Cursors.Arrow;
            if (_selectedElement is { Found: true }) RenderSelectionAdorner(_selectedElement);
        }

        void InteractiveModeToggle_Click(object sender, RoutedEventArgs e)
        {
            _isDesignMode = false;
            DesignModeToggle.IsChecked = false;
            InteractiveModeToggle.IsChecked = true;
            ClearAdorners();
        }

        void VariantCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents || string.IsNullOrWhiteSpace(_currentFilePath)) return;
            int idx = VariantCombo.SelectedIndex;
            if (idx >= 0 && idx < _variantIds.Count)
            {
                _activeVariantId = _variantIds[idx];
                _ = OpenDocumentAsync(_currentFilePath!, _activeVariantId);
            }
        }

        void SizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents || SizeCombo.SelectedItem is not ComboBoxItem item) return;
            string[] parts = (item.Content?.ToString() ?? "640x420").Split('x');
            if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
            {
                SendCommandFireAndForget(new JObject { ["cmd"] = "env", ["width"] = w, ["height"] = h });
            }
        }

        void ScaleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents || ScaleCombo.SelectedItem is not ComboBoxItem item) return;
            string raw = (item.Content?.ToString() ?? "1x").TrimEnd('x');
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double sc))
                SendCommandFireAndForget(new JObject { ["cmd"] = "env", ["scale"] = sc });
        }

        void EnvToggle_Click(object sender, RoutedEventArgs e)
        {
            SendCommandFireAndForget(new JObject
            {
                ["cmd"] = "env",
                ["dark"] = DarkToggle.IsChecked == true,
                ["highContrast"] = HighContrastToggle.IsChecked == true,
                ["rtl"] = RtlToggle.IsChecked == true,
            });
        }

        void StepAnimButton_Click(object sender, RoutedEventArgs e) =>
            SendCommandFireAndForget(new JObject { ["cmd"] = "stepAnimation", ["deltaMs"] = 16 });

        void PropsToggle_Click(object sender, RoutedEventArgs e) =>
            PropsColumn.Width = PropsToggle.IsChecked == true ? new GridLength(220) : new GridLength(0);

        void ReloadButton_Click(object sender, RoutedEventArgs e) => _ = ReloadAsync();

        void DisableProjectCodeToggle_Click(object sender, RoutedEventArgs e) => _ = ReloadAsync();

        void BuildProjectButton_Click(object sender, RoutedEventArgs e) => BuildProjectRequested?.Invoke();

        void ShowError(string msg, bool needsBuild)
        {
            _reattachReloadInFlight = false;
            AwAuiOutputLog.Error("Preview", $"{Path.GetFileName(_currentFilePath ?? string.Empty)}: {msg}" + (needsBuild ? " [needsBuild]" : string.Empty));
            ErrorText.Text = msg;
            BuildProjectButton.Visibility = needsBuild ? Visibility.Visible : Visibility.Collapsed;
            ErrorBanner.Visibility = Visibility.Visible;
            SetStatus(needsBuild ? "Build required" : "Preview error");
        }

        void HideError() => ErrorBanner.Visibility = Visibility.Collapsed;

        void SetStatus(string text) => StatusText.Text = text;

        static AwAuiInspectSnapshot ParseInspect(JObject info) => new AwAuiInspectSnapshot
        {
            Found = info["Found"]?.Value<bool>() == true,
            Tag = info["Tag"]?.ToString() ?? string.Empty,
            Id = info["Id"]?.ToString() ?? string.Empty,
            Classes = info["Classes"]?.ToString() ?? string.Empty,
            ComponentName = info["ComponentName"]?.ToString() ?? string.Empty,
            SourcePath = info["SourcePath"]?.ToString() ?? string.Empty,
            SourceLine = info["SourceLine"]?.Type == JTokenType.Integer ? info["SourceLine"]!.Value<int>() : (int?)null,
            SourceColumn = info["SourceColumn"]?.Type == JTokenType.Integer ? info["SourceColumn"]!.Value<int>() : (int?)null,
            X = info["X"]?.Value<double>() ?? 0,
            Y = info["Y"]?.Value<double>() ?? 0,
            Width = info["Width"]?.Value<double>() ?? 0,
            Height = info["Height"]?.Value<double>() ?? 0,
            Display = info["Display"]?.ToString() ?? string.Empty,
            Background = info["Background"]?.ToString() ?? string.Empty,
            MarginTop = info["MarginTop"]?.Value<double>() ?? 0,
            MarginRight = info["MarginRight"]?.Value<double>() ?? 0,
            MarginBottom = info["MarginBottom"]?.Value<double>() ?? 0,
            MarginLeft = info["MarginLeft"]?.Value<double>() ?? 0,
            PaddingTop = info["PaddingTop"]?.Value<double>() ?? 0,
            PaddingRight = info["PaddingRight"]?.Value<double>() ?? 0,
            PaddingBottom = info["PaddingBottom"]?.Value<double>() ?? 0,
            PaddingLeft = info["PaddingLeft"]?.Value<double>() ?? 0,
            TextPreview = info["TextPreview"]?.ToString() ?? string.Empty,
        };

        static int MapMouseButton(MouseButton btn) => btn switch
        {
            MouseButton.Left => 0,
            MouseButton.Middle => 1,
            MouseButton.Right => 2,
            _ => -1,
        };

        static int GetMouseButtonsMask(MouseEventArgs e)
        {
            int mask = 0;
            if (e.LeftButton == MouseButtonState.Pressed) mask |= 1;
            if (e.RightButton == MouseButtonState.Pressed) mask |= 2;
            if (e.MiddleButton == MouseButtonState.Pressed) mask |= 4;
            return mask;
        }

        static Cursor MapWpfCursor(string? cssCursor) => cssCursor switch
        {
            "pointer" => Cursors.Hand,
            "text" => Cursors.IBeam,
            "ew-resize" => Cursors.SizeWE,
            "ns-resize" => Cursors.SizeNS,
            "nwse-resize" => Cursors.SizeNWSE,
            "nesw-resize" => Cursors.SizeNESW,
            "move" => Cursors.SizeAll,
            "not-allowed" => Cursors.No,
            "wait" => Cursors.Wait,
            "crosshair" => Cursors.Cross,
            _ => Cursors.Arrow,
        };

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            AwAuiRpcService.Instance.RpcChannelReattached -= OnRpcChannelReattached;
            PreviewKeyDown -= OnSurfaceKeyDown;
            PreviewKeyUp -= OnSurfaceKeyUp;
            TextInput -= OnSurfaceTextInput;
            _liveEditCts?.Cancel();
            _liveEditCts?.Dispose();
            _ = AwAuiRpcService.Instance.ClosePreviewSessionAsync(_sessionId);
        }
    }
}
