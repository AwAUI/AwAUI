using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI;

// 输入框的编辑：输入法客户端的接入、编辑键、剪贴板、指针定位与选择。
public sealed partial class InputManager
{
    TextInputMethod? _textInput;
    InputTextClient? _activeClient;
    Element? _activeCustomElement;
    ITextInputClient? _activeCustomClient;

    // 最近一次通知平台时的状态（只在变化时调用 NotifyStateChanged）
    bool _notifyPending;
    bool _hasNotifiedOptions;
    TextInputOptions _notifiedOptions;
    TextInputRange _notifiedSelection;
    TextInputRange? _notifiedComposition;
    Rect _notifiedCaret;
    int _notifiedLength;

    // 指针选择
    InputElement? _dragInput;
    long _dragPointer = long.MinValue;
    int _dragMode;
    int _dragAnchorStart, _dragAnchorEnd;
    SelectionDragAutoScroll? _inputAutoScroll;
    InputElement? _lastClickInput;
    TimeSpan _lastClickTime;
    Point _lastClickPosition;
    int _clickCount;

    /// <summary>多击（双击选词、三击全选）的最大间隔与位移。</summary>
    static readonly TimeSpan MultiClickInterval = TimeSpan.FromMilliseconds(500);
    const float MultiClickDistance = 4;

    /// <summary>预编辑文本的长度上限（UTF-16 码元）；更长的部分被截断，不切开代理对。</summary>
    public const int MaxCompositionLength = 4096;

    /// <summary>
    /// 窗口的输入法桥（<see cref="WindowImpl.TextInput"/>，宿主设置）。焦点所在的输入框作为客户端交给它；
    /// 为 null 时输入框只经 <see cref="DispatchTextInput"/> 接收文本。
    /// </summary>
    public TextInputMethod? TextInputMethod
    {
        get => _textInput;
        set
        {
            if (ReferenceEquals(_textInput, value)) return;
            _textInput?.SetClient(null);
            _textInput = value;
            _activeClient = null;
            _activeCustomElement = null;
            _activeCustomClient = null;
            if (value is not null && _root.FocusManager.FocusedElement is { } focused)
            {
                if (focused is InputElement input) AttachClient(input);
                else if (focused.CustomTextInputClient is { } custom) AttachCustomClient(focused, custom);
            }
        }
    }

    /// <summary>剪贴板（宿主设置为 <see cref="WindowImpl.Clipboard"/>）；为 null 时复制、剪切、粘贴快捷键不做任何事。</summary>
    public Clipboard? Clipboard { get; set; }

    /// <summary>当前交给输入法桥的输入框（诊断与测试用）。</summary>
    public InputElement? TextInputTarget => _activeClient?.Element;

    /// <summary>当前交给输入法桥的元素（含 <see cref="InputElement"/> 与提供 <see cref="Element.CustomTextInputClient"/> 的自定义元素）。</summary>
    public Element? ActiveTextInputElement => (Element?)_activeClient?.Element ?? _activeCustomElement;

    // ------------------------------------------------------------ 内容缩放

    double _contentScale = 1.0;
    ContentScaledTextInputClient? _scaledClient;

    /// <summary>
    /// 窗口内容缩放（<see cref="UIHost.ContentScale"/>，宿主设置）。不为 1 时交给输入法桥的客户端被包装为
    /// 把插入点与文本边界从内容坐标换算回窗口客户区坐标的代理，候选窗因此仍贴着插入点。
    /// </summary>
    internal double ContentScale
    {
        get => _contentScale;
        set
        {
            if (!(value > 0) || double.IsInfinity(value)) value = 1.0;
            if (value == _contentScale) return;
            bool wrappingChanged = (value == 1.0) != (_contentScale == 1.0);
            _contentScale = value;
            if (_textInput is not { } tim) return;
            ITextInputClient? current = (ITextInputClient?)_activeClient ?? _activeCustomClient;
            if (current is null) return;
            // 包装与否变化时把新的客户端交给平台；只是倍数变化时代理实时读取倍数，通知插入点矩形变化即可
            if (wrappingChanged) tim.SetClient(ExposeClient(current));
            _notifyPending = true;
            _root.RequestFrame();
        }
    }

    ITextInputClient ExposeClient(ITextInputClient client)
    {
        if (_contentScale == 1.0) return client;
        if (_scaledClient is { } scaled && ReferenceEquals(scaled.Inner, client)) return scaled;
        return _scaledClient = new ContentScaledTextInputClient(this, client);
    }

    /// <summary>把客户端的内容坐标几何换算到窗口客户区坐标的代理（其余成员原样转发）。</summary>
    sealed class ContentScaledTextInputClient(InputManager owner, ITextInputClient inner) : ITextInputClient
    {
        public ITextInputClient Inner => inner;
        public TextInputOptions Options => inner.Options;
        public int Length => inner.Length;

        public TextInputRange Selection
        {
            get => inner.Selection;
            set => inner.Selection = value;
        }

        public TextInputRange? Composition => inner.Composition;
        public string GetText(TextInputRange range) => inner.GetText(range);
        public Rect GetCaretRect() => UIHost.ScaleRect(inner.GetCaretRect(), owner._contentScale);
        public Rect GetTextBounds(TextInputRange range) => UIHost.ScaleRect(inner.GetTextBounds(range), owner._contentScale);
        public void SetComposition(string text, TextInputRange selection) => inner.SetComposition(text, selection);
        public void Commit(string text) => inner.Commit(text);
        public void ReplaceRange(TextInputRange range, string text) => inner.ReplaceRange(range, text);
    }

    // ------------------------------------------------------------ 焦点与客户端

    /// <summary>焦点进入 <paramref name="element"/>（焦点事件派发之前）。</summary>
    internal void OnFocusEntered(Element element)
    {
        RevealFocus(element);
        if (element is NativeViewHostElement nativeHost)
        {
            // 原生子视图（如 WebView）接管输入法：确保 AwAUI 自身 IME 已断开，避免双输入法冲突（design/31 §2.2）
            if (_activeClient is not null || _activeCustomClient is not null || _textInput?.Client is not null) DetachClient();
            nativeHost.OnElementFocused();
            return;
        }
        if (element is InputElement input)
        {
            // 键盘 / 程序聚焦：插入点在末尾（保留已有的非空选区，例如程序先 SelectAll 再聚焦）
            if (input.SelectionStart == input.SelectionEnd) input.SetSelectionCore(input.Value.Length, input.Value.Length);
            AttachClient(input);
            return;
        }
        if (element.CustomTextInputClient is { } custom)
        {
            AttachCustomClient(element, custom);
            return;
        }
        if (_activeClient is not null || _activeCustomClient is not null) DetachClient();
    }

    void AttachClient(InputElement input)
    {
        _activeCustomElement = null;
        _activeCustomClient = null;
        _activeClient = input.TextInputClient;
        _notifiedOptions = _activeClient.Options;
        _hasNotifiedOptions = true;
        _notifyPending = true;
        if (_textInput is null) return;
        _textInput.SetClient(ExposeClient(_activeClient));
        if (!input.ReadOnly && !input.IsDisabled) _textInput.Show();
    }

    void AttachCustomClient(Element element, ITextInputClient client)
    {
        _activeClient = null;
        _activeCustomElement = element;
        _activeCustomClient = client;
        var options = client.Options;
        _notifiedOptions = options;
        _hasNotifiedOptions = true;
        _notifyPending = true;
        if (_textInput is null) return;
        _textInput.SetClient(ExposeClient(client));
        if (!options.IsReadOnly && !element.IsDisabled) _textInput.Show();
    }

    void DetachClient()
    {
        _activeClient = null;
        _activeCustomElement = null;
        _activeCustomClient = null;
        _hasNotifiedOptions = false;
        if (_textInput is null) return;
        _textInput.SetClient(null);
        _textInput.Hide();
    }

    internal void OnCustomTextInputClientChanged(Element element)
    {
        if (!ReferenceEquals(_root.FocusManager.FocusedElement, element)) return;
        if (element is InputElement or NativeViewHostElement) return;
        if (element.CustomTextInputClient is { } custom)
            AttachCustomClient(element, custom);
        else if (ReferenceEquals(_activeCustomElement, element))
            DetachClient();
    }

    internal void NotifyCustomTextInputStateChanged(Element element)
    {
        if (!ReferenceEquals(_activeCustomElement, element) || _activeCustomClient is null) return;
        _notifyPending = true;
        _root.RequestFrame();
    }

    internal void ResetCustomTextInputComposition(Element element)
    {
        if (ReferenceEquals(_activeCustomElement, element)) _textInput?.ResetComposition();
    }

    void OnCustomFocusLeaving(Element element)
    {
        if (ReferenceEquals(_activeCustomElement, element)) DetachClient();
    }

    void OnInputFocusLeaving(InputElement input)
    {
        // 与浏览器一致：失去焦点时按原样提交预编辑文本
        if (input.IsComposing) FinishComposition(input, commit: true, notifyPlatform: true);
        if (ReferenceEquals(_activeClient?.Element, input)) DetachClient();
        if (ReferenceEquals(_dragInput, input))
        {
            StopInputAutoScroll();
            _dragInput = null;
        }
    }

    void OnTextSubtreeRemoved(Element removed)
    {
        if (_activeClient is { } c && removed.IsInclusiveAncestorOf(c.Element))
        {
            // 焦点随子树一起静默消失（不派发事件）：预编辑文本也静默丢弃，元素以后被重新插入时不会显示过期的组合
            if (c.Element.IsComposing)
            {
                int at = c.Element.CompositionStart;
                c.Element.SetCompositionState("", 0, 0, 0);
                c.Element.SetSelectionCore(at, at);
            }
            DetachClient();
        }
        if (_activeCustomElement is { } ce && removed.IsInclusiveAncestorOf(ce)) DetachClient();
        if (_dragInput is not null && removed.IsInclusiveAncestorOf(_dragInput))
        {
            StopInputAutoScroll();
            _dragInput = null;
        }
        if (_lastClickInput is not null && removed.IsInclusiveAncestorOf(_lastClickInput)) _lastClickInput = null;
    }

    bool IsActive(InputElement e) => ReferenceEquals(_activeClient?.Element, e);

    /// <summary>值被程序改变而放弃了组合：让平台也放弃。</summary>
    internal void OnCompositionDiscarded(InputElement e)
    {
        if (IsActive(e)) _textInput?.ResetComposition();
    }

    /// <summary>
    /// 辅助技术（屏幕阅读器、语音输入、自动化）经无障碍 SetValue 改写整个值：按用户编辑处理，而不是程序赋值。
    /// 进行中的组合被放弃，值整体替换（单行清洗、记入撤销历史），并派发 <c>input</c>；元素没有焦点时随后派发
    /// <c>change</c>（有焦点时由失焦照常派发）。与浏览器对无障碍 setValue 的处理一致：受控输入框的
    /// <c>OnInput</c> 因此能把新值写回状态，下一次重建不会把辅助技术的修改还原。
    /// </summary>
    internal void ApplyAssistiveValue(InputElement e, string value)
    {
        if (e.IsComposing)
        {
            e.SetCompositionState("", 0, 0, 0);
            OnCompositionDiscarded(e);
        }
        string before = e.Value;
        ReplaceValueRange(e, 0, before.Length, value ?? "", keepComposition: false);
        if (!e.IsFocused && e.IsAttached && !string.Equals(before, e.Value, StringComparison.Ordinal))
            Dispatch(e, new InputEvent("change", e.Value), EventKind.Change, null);
    }

    /// <summary>输入选项变化（如切换为密码框、改变 inputmode/lang）：重新交给输入法桥以应用新选项。</summary>
    internal void OnTextInputOptionsChanged(InputElement e)
    {
        if (!IsActive(e) || _textInput is null) return;
        if (e.IsComposing) FinishComposition(e, commit: true, notifyPlatform: true);
        _textInput.SetClient(null);
        _textInput.SetClient(ExposeClient(e.TextInputClient));
        _notifiedOptions = e.TextInputClient.Options;
        _hasNotifiedOptions = true;
        _notifyPending = true;
    }

    /// <summary>
    /// 每帧（布局与绘制之后）由宿主调用：客户端的选区、组合或插入点矩形变化时通知平台（输入法据此移动候选窗）。
    /// </summary>
    public void AfterFrame()
    {
        if (_textInput is not { } tim) return;
        ITextInputClient? client;
        Element? owner;
        if (_activeClient is { } ic)
        {
            client = ic;
            owner = ic.Element;
        }
        else if (_activeCustomClient is { } cc && _activeCustomElement is { } ce)
        {
            client = cc;
            owner = ce;
        }
        else return;

        if (!owner.IsAttached) return;
        var options = client.Options;
        if (!_hasNotifiedOptions || !options.Equals(_notifiedOptions))
        {
            if (owner is InputElement ie) OnTextInputOptionsChanged(ie);
            else
            {
                tim.SetClient(null);
                tim.SetClient(ExposeClient(client));
                _notifiedOptions = options;
                _hasNotifiedOptions = true;
                _notifyPending = true;
            }
        }
        var comp = client.Composition;
        // 指针按下且持有捕获的拖动选区期间（无活动 IME 组合）推迟平台 IME 坐标失效通知，
        // 避免高频拖动时反复触发原生输入法同步 IPC；抬起后在 PointerUp 立即补发一次最终状态。
        if (comp is null && _lastPointerButtons != PointerButtons.None && _captures.Count > 0)
        {
            _notifyPending = true;
            return;
        }
        var sel = client.Selection;
        var caret = client.GetCaretRect();
        int len = client.Length;
        if (!_notifyPending && sel == _notifiedSelection && comp == _notifiedComposition && caret == _notifiedCaret && len == _notifiedLength) return;
        _notifyPending = false;
        _notifiedSelection = sel;
        _notifiedComposition = comp;
        _notifiedCaret = caret;
        _notifiedLength = len;
        tim.NotifyStateChanged();
    }

    // ------------------------------------------------------------ 编辑操作（都在派发入口之内调用）

    /// <summary>结束组合：<paramref name="commit"/> 为 true 时预编辑文本按原样成为值的一部分（派发 <c>input</c>），否则丢弃。</summary>
    internal void FinishComposition(InputElement e, bool commit, bool notifyPlatform = true)
    {
        if (!e.IsComposing) return;
        string text = e.CompositionText;
        int start = e.CompositionStart;
        e.SetCompositionState("", 0, 0, 0);
        if (commit && !e.ReadOnly && !e.IsDisabled) ReplaceValueRange(e, start, start, text, keepComposition: false);
        else e.SetSelectionCore(start, start);
        NotifyComposition(e, EventKind.CompositionEnd, "compositionend", commit ? text : "");
        if (notifyPlatform && IsActive(e)) _textInput?.ResetComposition();
    }

    /// <summary>输入法设置预编辑文本（空文本即取消组合）。组合开始时先删除选中的文本。</summary>
    internal void UpdateComposition(InputElement e, string text, int selStart, int selEnd)
    {
        text = Truncate(text, MaxCompositionLength);
        if (text.Length == 0)
        {
            if (!e.IsComposing) return;
            int at = e.CompositionStart;
            e.SetCompositionState("", 0, 0, 0);
            e.SetSelectionCore(at, at);
            NotifyComposition(e, EventKind.CompositionEnd, "compositionend", "");
            return;
        }
        bool wasComposing = e.IsComposing;
        int start;
        if (wasComposing) start = e.CompositionStart;
        else
        {
            if (e.SelectionStart != e.SelectionEnd) ReplaceValueRange(e, e.SelectionStart, e.SelectionEnd, "", keepComposition: false);
            start = e.SelectionStart;
        }
        if (!e.IsAttached) return;
        e.SetSelectionCore(start, start);
        e.SetCompositionState(text, start, selStart, selEnd);
        if (!wasComposing) NotifyComposition(e, EventKind.CompositionStart, "compositionstart", text);
        NotifyComposition(e, EventKind.CompositionUpdate, "compositionupdate", text);
    }

    internal void NotifySelectionChanged(InputElement e)
    {
        if (!e.IsAttached || !HasHandlerOnPath(e, EventKind.SelectionChange, null)) return;
        Dispatch(e, new TextSelectionEvent(e.SelectionStart, e.SelectionEnd, e.SelectedText), EventKind.SelectionChange, null);
    }

    void NotifyComposition(InputElement e, EventKind kind, string type, string data)
    {
        if (!e.IsAttached || !HasHandlerOnPath(e, kind, null)) return;
        Dispatch(e, new CompositionEvent(type, data), kind, null);
    }

    /// <summary>提交文本：替换预编辑文本（没有组合时替换选区），派发 <c>input</c>。</summary>
    internal void CommitText(InputElement e, string text)
    {
        if (e.IsComposing)
        {
            int start = e.CompositionStart;
            e.SetCompositionState("", 0, 0, 0);
            ReplaceValueRange(e, start, start, text, keepComposition: false);
            NotifyComposition(e, EventKind.CompositionEnd, "compositionend", text);
            return;
        }
        ReplaceValueRange(e, e.SelectionStart, e.SelectionEnd, text, keepComposition: false);
    }

    /// <summary>把值中的 [start, end) 替换为 <paramref name="text"/>（单行清洗），插入点移到新文本之后；值变化时派发 <c>input</c>。</summary>
    internal void ReplaceValueRange(InputElement e, int start, int end, string text, bool keepComposition)
    {
        text = e.SanitizeInsertedText(text);
        string v = e.Value;
        start = TextEditing.Snap(v, start);
        end = TextEditing.Snap(v, end);
        if (end < start) (start, end) = (end, start);
        // 结果长度受剪贴板上限约束（Clipboard.MaxTextLength），防止重复粘贴无界增长
        if ((long)v.Length - (end - start) + text.Length > Platform.Clipboard.MaxTextLength)
            text = Truncate(text, Math.Max(0, Platform.Clipboard.MaxTextLength - (v.Length - (end - start))));
        string nv = string.Concat(v.Substring(0, start), text, v.Substring(end));
        int caret = start + text.Length;
        int caretBefore = e.SelectionFocus;
        bool changed;
        if (keepComposition && e.IsComposing)
        {
            string comp = e.CompositionText;
            int cs = e.CompositionStart, ss = e.CompositionSelectionStart, se = e.CompositionSelectionEnd;
            if (cs >= end) cs += text.Length - (end - start);
            else if (cs > start) cs = caret;
            changed = e.SetEditState(nv, cs, cs);
            e.SetCompositionState(comp, cs, ss, se);
        }
        else
        {
            changed = e.SetEditState(nv, caret, caret);
            // 组合中的中间编辑不是独立的撤销组：提交时（keepComposition = false）才记录
            if (changed)
            {
                // 换行结束当前编辑组（与浏览器的文本域一致），连续键入不含换行时合并为一组
                var kind = text.IndexOf('\n') >= 0 ? TextEditHistory.EditKind.Other
                    : end - start == 0 && text.Length > 0 ? TextEditHistory.EditKind.Insert
                    : text.Length == 0 && end > start ? TextEditHistory.EditKind.Delete
                    : TextEditHistory.EditKind.Other;
                e.History.Record(e.Value, e.SelectionAnchor, e.SelectionFocus, kind, caretBefore, caret);
            }
        }
        if (changed && e.IsAttached) Dispatch(e, new InputEvent("input", e.Value), EventKind.Input, null);
    }

    static string Truncate(string s, int max)
    {
        if (s.Length <= max) return s;
        int n = max;
        if (n > 0 && char.IsHighSurrogate(s[n - 1])) n--;
        return s.Substring(0, n);
    }

    // ------------------------------------------------------------ 编辑键

    // Native paste carries a snapshot. A keyboard shortcut reads the clipboard only on demand.
    internal bool HandlePaste(string? text, IReadOnlyList<StorageFile> files)
    {
        _root.BeginDispatch();
        try
        {
            var target = _root.FocusManager.FocusedElement ?? _root.RootElement;
            if (!target.IsAttached) return false;
            return DispatchPaste(target, text, files ?? Array.Empty<StorageFile>(), source: null);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    bool DispatchPaste(Element target) => DispatchPaste(target, text: null, files: null, source: Clipboard);

    bool DispatchPaste(Element target, string? text, IReadOnlyList<StorageFile>? files, Clipboard? source)
    {
        if (IsInsideDisabled(target) || !HasHandlerOnPath(target, EventKind.Paste)) return false;
        return !Dispatch(target, new ClipboardEvent(source, text, files), EventKind.Paste, null);
    }

    /// <summary>输入框上的按下默认动作；返回 true 表示已处理（不再执行通用默认动作）。</summary>
    bool EditingKeyAction(InputElement input, in RawKeyEvent raw, string logicalKey)
    {
        var mods = raw.Modifiers;
        bool mac = Shortcuts.UseMacConventions;
        bool shift = (mods & KeyModifiers.Shift) != 0;
        bool editable = !input.IsDisabled && !input.ReadOnly;
        // 组合中的按键属于输入法（平台通常不会转来，防御性地忽略编辑键）
        bool composing = input.IsComposing;

        if (Shortcuts.IsPrimaryShortcut(mods))
        {
            switch (Shortcuts.ShortcutKey(raw.Key, logicalKey))
            {
                case PhysicalKey.KeyA:
                    if (!composing) input.SetSelectionCore(0, input.Value.Length);
                    return true;
                case PhysicalKey.KeyC:
                    if (!composing && !(_textInput?.HandlesClipboardShortcuts ?? false))
                    {
                        var copyText = input.IsPassword ? null : input.SelectedText;
                        if (Dispatch(input, new ClipboardEvent("copy", copyText), EventKind.Copy, null))
                            Copy(input, cut: false);
                    }
                    return true;
                case PhysicalKey.KeyX:
                    if (!composing && editable && !(_textInput?.HandlesClipboardShortcuts ?? false))
                    {
                        var cutText = input.IsPassword ? null : input.SelectedText;
                        if (Dispatch(input, new ClipboardEvent("cut", cutText), EventKind.Cut, null))
                            Copy(input, cut: true);
                    }
                    return true;
                case PhysicalKey.KeyV:
                    if (!composing && editable && !(_textInput?.HandlesClipboardShortcuts ?? false))
                    {
                        if (!DispatchPaste(input))
                            Paste(input);
                    }
                    return true;
                case PhysicalKey.KeyZ:
                    // 主修饰键 + Z 撤销；加 Shift 重做（macOS 与 Windows 相同）
                    if (!composing && editable) UndoOrRedo(input, redo: shift);
                    return true;
                case PhysicalKey.KeyY:
                    // Windows / Linux 的 Ctrl+Y 重做；macOS 的 Cmd+Y 不是编辑命令
                    if (composing || !editable || mac) return true;
                    UndoOrRedo(input, redo: true);
                    return true;
            }
        }

        // 按词移动 / 删除：macOS 为 Option，其他平台为 Ctrl；macOS 上 Cmd 是到行首 / 行尾
        bool word = mac ? (mods & KeyModifiers.Alt) != 0 : (mods & KeyModifiers.Control) != 0;
        bool line = mac && (mods & KeyModifiers.Meta) != 0;
        string v = input.Value;
        int s = input.SelectionStart, e = input.SelectionEnd, focus = input.SelectionFocus, anchor = input.SelectionAnchor;
        switch (EditingKey(raw.Key, logicalKey))
        {
            case PhysicalKey.Enter:
            case PhysicalKey.NumpadEnter:
                if (composing) return true;
                if (input.IsMultiline && (mods & (KeyModifiers.Meta | KeyModifiers.Control)) == 0)
                {
                    if (editable) ReplaceValueRange(input, s, e, "\n", keepComposition: false);
                }
                else if (!input.IsDisabled) Dispatch(input, new SubmitEvent(input.Value), EventKind.Submit, null);
                return true;
            case PhysicalKey.Backspace:
            case PhysicalKey.Delete:
            {
                if (composing || !editable) return true;
                bool back = EditingKey(raw.Key, logicalKey) == PhysicalKey.Backspace;
                if (s == e)
                {
                    if (back)
                        s = line ? 0 : word ? (input.IsPassword ? 0 : TextEditing.PreviousWordStart(v, s)) : TextEditing.PreviousGrapheme(v, s);
                    else
                        e = line ? v.Length : word ? (input.IsPassword ? v.Length : TextEditing.NextWordEnd(v, e)) : TextEditing.NextGrapheme(v, e);
                }
                if (s != e) ReplaceValueRange(input, s, e, "", keepComposition: false);
                return true;
            }
            case PhysicalKey.ArrowLeft:
            case PhysicalKey.ArrowRight:
            case PhysicalKey.Home:
            case PhysicalKey.End:
            case PhysicalKey.ArrowUp:
            case PhysicalKey.ArrowDown:
            {
                if (composing) return true;
                if ((mods & KeyModifiers.Control) != 0 && mac) return false; // macOS 的 Ctrl+方向键属于系统（调度中心）
                var nav = EditingKey(raw.Key, logicalKey);
                bool directionalNav = _root.FocusManager.IsDirectionalNavigationEnabled
                    && !shift && !word && !line
                    && (mods & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
                // 方向焦点导航模式下（如 Android TV），单行输入框不吞掉上下方向键，允许遥控器上下切换表单项。
                if (directionalNav && !input.IsMultiline && nav is PhysicalKey.ArrowUp or PhysicalKey.ArrowDown)
                    return false;
                bool forward = nav is PhysicalKey.ArrowRight or PhysicalKey.End or PhysicalKey.ArrowDown;
                bool horizontal = nav is PhysicalKey.ArrowLeft or PhysicalKey.ArrowRight;
                var affinity = TextAffinity.Upstream;
                int target;
                bool fresh = TryGetFreshLayout(input, out var paragraph, out _, out _);
                // 左右键是屏幕上的方向：从右到左的段落中，按词移动与折叠选区的「向左」是向后
                if (horizontal && !line && fresh && paragraph.IsRightToLeft) forward = !forward;
                if (fresh && !line && (!horizontal || !word && (shift || s == e)))
                {
                    var from = new TextPosition(TextEditing.ToDisplay(v, focus, input.IsPassword), input.FocusAffinity);
                    var to = nav switch
                    {
                        PhysicalKey.Home => paragraph.Move(from, CaretMove.LineStart),
                        PhysicalKey.End => paragraph.Move(from, CaretMove.LineEnd),
                        PhysicalKey.ArrowUp => paragraph.Move(from, CaretMove.Up),
                        PhysicalKey.ArrowDown => paragraph.Move(from, CaretMove.Down),
                        _ => MoveHorizontally(paragraph, from, nav == PhysicalKey.ArrowRight ? CaretMove.Right : CaretMove.Left),
                    };
                    target = TextEditing.FromDisplay(v, to.Offset, input.IsPassword);
                    affinity = to.Affinity;
                }
                else if (nav is PhysicalKey.Home or PhysicalKey.End or PhysicalKey.ArrowUp or PhysicalKey.ArrowDown || line)
                    target = forward ? v.Length : 0;
                else if (!shift && s != e)
                    target = forward ? e : s; // 有选区时不带 Shift 的左右键折叠到选区一端
                else if (word)
                    target = input.IsPassword ? (forward ? v.Length : 0) : forward ? TextEditing.NextWordEnd(v, focus) : TextEditing.PreviousWordStart(v, focus);
                else
                    target = forward ? TextEditing.NextGrapheme(v, focus) : TextEditing.PreviousGrapheme(v, focus);
                // 方向焦点导航模式下，无选区且光标已抵文本边界（无法继续移动）时放行方向键，交给空间导航切换到相邻控件。
                if (directionalNav && s == e && nav is PhysicalKey.ArrowLeft or PhysicalKey.ArrowRight or PhysicalKey.ArrowUp or PhysicalKey.ArrowDown
                    && target == focus && (!fresh || affinity == input.FocusAffinity))
                {
                    return false;
                }
                input.History.BreakCoalescing(); // 光标移动后新的编辑单独成组
                input.SetSelectionCore(shift ? anchor : target, target, affinity);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 左右键按屏幕方向移动一个字素簇。软换行处同一下标有行尾、行首两个位置：移动不在两者之间多停一次，经过时停在下一行行首。
    /// </summary>
    static TextPosition MoveHorizontally(TextLayout layout, TextPosition from, CaretMove move)
    {
        var to = layout.Move(from, move);
        if (to.Offset == from.Offset && layout.GetCaretRect(to).Y != layout.GetCaretRect(from).Y) to = layout.Move(to, move);
        if (to.Affinity != TextAffinity.Upstream) return to;
        var down = new TextPosition(to.Offset);
        return layout.GetCaretRect(down).Y != layout.GetCaretRect(to).Y && layout.Move(to, move).Equals(down) ? down : to;
    }

    /// <summary>
    /// 编辑键按哪个键处理：一般是物理键；小键盘在 NumLock 关闭时产生导航与删除键（物理键仍是 Numpad7 等，逻辑键是 Home 等，
    /// 与 W3C 的 code / key 一致），这时按逻辑键处理。NumLock 打开时逻辑键是数字，不是编辑键。
    /// </summary>
    static PhysicalKey EditingKey(PhysicalKey physical, string logicalKey)
    {
        if (!PhysicalKeys.IsNumpad(physical) || physical == PhysicalKey.NumpadEnter) return physical;
        return logicalKey switch
        {
            "ArrowLeft" => PhysicalKey.ArrowLeft,
            "ArrowRight" => PhysicalKey.ArrowRight,
            "ArrowUp" => PhysicalKey.ArrowUp,
            "ArrowDown" => PhysicalKey.ArrowDown,
            "Home" => PhysicalKey.Home,
            "End" => PhysicalKey.End,
            "PageUp" => PhysicalKey.PageUp,
            "PageDown" => PhysicalKey.PageDown,
            "Delete" => PhysicalKey.Delete,
            "Insert" => PhysicalKey.Insert,
            _ => physical,
        };
    }

    // ------------------------------------------------------------ 撤销 / 重做

    void UndoOrRedo(InputElement input, bool redo)
    {
        if (input.IsComposing) FinishComposition(input, commit: true, notifyPlatform: true);
        bool found = redo
            ? input.History.TryRedo(out string text, out int anchor, out int focus)
            : input.History.TryUndo(out text, out anchor, out focus);
        if (!found || !input.IsAttached) return;
        bool changed = input.SetEditState(text, anchor, focus);
        if (changed) Dispatch(input, new InputEvent("input", input.Value), EventKind.Input, null);
    }

    // ------------------------------------------------------------ 剪贴板

    void Copy(InputElement input, bool cut)
    {
        if (input.IsPassword || input.SelectionStart == input.SelectionEnd) return;
        var clipboard = Clipboard;
        if (clipboard is null) return; // 没有剪贴板时剪切也不删除内容（避免丢失）
        string text = input.SelectedText;
        Task<bool> write;
        try
        {
            write = clipboard.SetTextAsync(text);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return; // 剪贴板不可用：剪切也不删除内容
        }
        Observe(write);
        // 已经知道写入失败（同步完成且为 false / 出错）时剪切不删除，否则选中的文本会丢失；
        // 还没完成的写入无法等待（与浏览器的剪切一致，照常删除）
        if (write.IsCompleted && (write.Status != TaskStatus.RanToCompletion || !write.Result)) return;
        if (cut) ReplaceValueRange(input, input.SelectionStart, input.SelectionEnd, "", keepComposition: false);
    }

    void Paste(InputElement input)
    {
        var clipboard = Clipboard;
        if (clipboard is null) return;
        Task<string?> task;
        try
        {
            task = clipboard.GetTextAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return;
        }
        if (task.IsCompleted)
        {
            if (task.Status == TaskStatus.RanToCompletion && task.Result is { Length: > 0 } now) PasteInto(input, now);
            return;
        }
        var dispatcher = _root.Dispatcher;
        task.ContinueWith(t =>
        {
            if (t.Status != TaskStatus.RanToCompletion || t.Result is not { Length: > 0 } text) return;
            if (dispatcher is null) return;
            dispatcher.Post(() =>
            {
                // 读取期间焦点或元素可能已经变了：只粘贴到仍然获得焦点的同一个输入框
                if (!input.IsAttached || !ReferenceEquals(_root.FocusManager.FocusedElement, input)) return;
                _root.BeginDispatch();
                try
                {
                    PasteInto(input, text);
                }
                finally
                {
                    _root.EndDispatch();
                }
            });
        }, TaskScheduler.Default);
    }

    void PasteInto(InputElement input, string text)
    {
        if (input.IsDisabled || input.ReadOnly) return;
        if (input.IsComposing) FinishComposition(input, commit: true, notifyPlatform: true);
        ReplaceValueRange(input, input.SelectionStart, input.SelectionEnd, Platform.Clipboard.LimitLength(text), keepComposition: false);
    }

    static void Observe(Task task)
    {
        if (task.IsCompleted) { _ = task.Exception; return; }
        task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    // ------------------------------------------------------------ 指针

    void TextPointerDown(InputElement input, in RawPointerEvent raw, bool alreadyFocused)
    {
        if (raw.Device == PointerType.Mouse && raw.ChangedButton == PointerButtons.Right)
        {
            // 未被自定义 ContextMenu 或用户处理器 PreventDefault() 拦截的右键按下：
            // 保留当前选区与插入点，请求平台原生文本编辑菜单（支持该能力的后端如 HarmonyOS 会弹出编辑栏）。
            if (ReferenceEquals(_activeClient?.Element, input))
            {
                var anchor = UIHost.ScaleRect(new Rect(raw.Position.X, raw.Position.Y, 1, 1), _contentScale);
                _textInput?.ShowContextMenu(anchor);
            }
            return;
        }
        if (raw.Device == PointerType.Mouse && raw.ChangedButton != PointerButtons.Left) return;
        _textInput?.HideContextMenu();
        // 再次点击已持焦的可编辑输入框（例如软键盘被收起或跨原生控件切回同一输入框）：
        // FocusManager.Focus 对同一元素会提前返回，这里通知输入法桥重新确保会话已附着/显示。
        if (alreadyFocused && !input.ReadOnly && !input.IsDisabled && ReferenceEquals(_activeClient?.Element, input))
            _textInput?.Show();
        if (input.IsComposing) FinishComposition(input, commit: true, notifyPlatform: true);
        if (!input.IsAttached) return;
        input.History.BreakCoalescing(); // 点击定位后新的编辑单独成组
        // 多击：只按平台给出的真实时间戳判断（合成事件的时间戳为 0，不会被当成双击）。
        // 间隔与位移来自 PlatformSettings；没有平台服务时用默认值（500 ms / 4 px）。
        var settings = _root.PlatformSettings;
        var interval = settings?.DoubleClickTime ?? MultiClickInterval;
        double distance = settings is null
            ? MultiClickDistance
            : (raw.Device == PointerType.Touch ? settings.TouchDoubleClickDistance : settings.DoubleClickDistance);
        var dt = raw.Timestamp - _lastClickTime;
        bool repeat = ReferenceEquals(_lastClickInput, input) && raw.Timestamp > TimeSpan.Zero && _lastClickTime > TimeSpan.Zero
            && dt >= TimeSpan.Zero && dt <= interval
            && Math.Abs(raw.Position.X - _lastClickPosition.X) <= distance && Math.Abs(raw.Position.Y - _lastClickPosition.Y) <= distance;
        _clickCount = repeat ? Math.Min(_clickCount + 1, 3) : 1;
        _lastClickInput = input;
        _lastClickTime = raw.Timestamp;
        _lastClickPosition = raw.Position;

        int offset = HitTestInput(input, raw.Position, out var affinity);
        if (offset < 0) offset = input.Value.Length;
        string v = input.Value;
        switch (_clickCount)
        {
            case 1:
                input.SetSelectionCore((raw.Modifiers & KeyModifiers.Shift) != 0 ? input.SelectionAnchor : offset, offset, affinity);
                _dragAnchorStart = _dragAnchorEnd = input.SelectionAnchor;
                break;
            case 2:
            {
                var (ws, we) = input.IsPassword ? (0, v.Length) : TextEditing.WordAt(v, offset);
                input.SetSelectionCore(ws, we);
                _dragAnchorStart = ws;
                _dragAnchorEnd = we;
                break;
            }
            default:
                input.SetSelectionCore(0, v.Length);
                break;
        }
        // 触摸单击仅定位插入点，不捕获指针拖拽选区，避免在可滚动表单里手指上下滑动误选文本、阻断页面滚动；
        // 触摸双击选词/三击全选，以及鼠标/触控笔单击，保持拖拽选区与指针捕获。
        StopInputAutoScroll();
        if (raw.Device == PointerType.Touch && _clickCount == 1)
        {
            _dragInput = null;
            return;
        }
        _dragInput = input;
        _dragPointer = raw.PointerId;
        _dragMode = _clickCount;
        SetCapture(raw.PointerId, input);
    }

    void TextPointerMove(in RawPointerEvent raw)
    {
        var input = _dragInput;
        if (input is null || raw.PointerId != _dragPointer) return;
        if (!input.IsAttached || !ReferenceEquals(_root.FocusManager.FocusedElement, input) || raw.Buttons == PointerButtons.None && raw.Device == PointerType.Mouse)
        {
            StopInputAutoScroll();
            _dragInput = null;
            return;
        }
        ExtendInputDrag(input, raw.Position);
        InputAutoScroll.Update(input, raw.Position, input);
    }

    void ExtendInputDrag(InputElement input, Point position)
    {
        int offset = HitTestInput(input, position, out var affinity);
        if (offset < 0) return;
        string v = input.Value;
        switch (_dragMode)
        {
            case 1:
                input.SetSelectionCore(_dragAnchorStart, offset, affinity);
                break;
            case 2:
                if (input.IsPassword) break;
                if (offset < _dragAnchorStart) input.SetSelectionCore(_dragAnchorEnd, TextEditing.WordAt(v, offset).Start);
                else input.SetSelectionCore(_dragAnchorStart, Math.Max(_dragAnchorEnd, TextEditing.WordAt(v, Math.Max(0, offset - 1)).End));
                break;
        }
    }

    SelectionDragAutoScroll InputAutoScroll => _inputAutoScroll ??= new SelectionDragAutoScroll(_root, position =>
    {
        if (_dragInput is { IsAttached: true } input) ExtendInputDrag(input, position);
    });

    internal void StopInputAutoScroll() => _inputAutoScroll?.Stop();

    internal void StopSelectionAutoScroll()
    {
        StopInputAutoScroll();
        _dragInput = null;
        _root.Selection.StopAutoScroll();
    }

    void TextPointerUp(long pointerId)
    {
        if (pointerId != _dragPointer) return;
        StopInputAutoScroll();
        _dragInput = null;
    }

    /// <summary>窗口坐标 → 输入框值中的下标；段落还没有按当前内容绘制过时返回 -1。</summary>
    internal int HitTestInput(InputElement input, Point position, out TextAffinity affinity)
    {
        affinity = TextAffinity.Upstream;
        if (input.Value.Length == 0 && !input.IsComposing) return 0;
        if (!TryGetFreshLayout(input, out var tl, out var box, out var doc)) return -1;
        Point mapped = position;
        if (_root.Pipeline is RenderPipeline pipeline && !pipeline.TryMapToElement(input, position, out mapped))
            return -1;
        var local = new Point(mapped.X - box.Border.X - input.TextOriginLocal.X, mapped.Y - box.Border.Y - input.TextOriginLocal.Y);
        var tp = tl.HitTest(local);
        affinity = tp.Affinity;
        int docOffset = TextEditing.FromDisplay(doc, tp.Offset, input.IsPassword);
        return input.DocumentToValue(docOffset);
    }

    /// <summary>输入框段落的布局仍然对应当前内容（绘制时记录的显示文本与当前一致）。</summary>
    static bool TryGetFreshLayout(InputElement input, out TextLayout layout, out RenderBox box, out string document)
    {
        layout = null!;
        box = null!;
        document = input.DisplayText;
        if (!input.HasPaintedGeometry || input.Render is not { HasBox: true } b || b.Paragraph is not { } para) return false;
        string expected = input.IsPassword ? TextEditing.Mask(document) : document;
        if (expected.Length == 0 || !string.Equals(input.PaintedText, expected, StringComparison.Ordinal)
            || !string.Equals(para.Layout.Text, expected, StringComparison.Ordinal)) return false;
        layout = para.Layout;
        box = b;
        return true;
    }

    /// <summary>文档范围（含预编辑文本）第一行部分的窗口坐标矩形；布局过期时退回最近一次绘制的插入点或内容盒左缘。</summary>
    internal Rect GetTextBounds(InputElement input, TextInputRange range)
    {
        if (input.Render is not { HasBox: true } box) return default;
        Rect rect;
        if (TryGetFreshLayout(input, out var tl, out _, out var doc))
        {
            bool pw = input.IsPassword;
            int ds = TextEditing.ToDisplay(doc, range.Start, pw), de = TextEditing.ToDisplay(doc, range.End, pw);
            float ox = box.Border.X + input.TextOriginLocal.X, oy = box.Border.Y + input.TextOriginLocal.Y;
            Rect r;
            if (ds >= de)
            {
                bool atCaret = !input.IsComposing && range.Start == input.SelectionFocus;
                r = tl.GetCaretRect(new TextPosition(ds, atCaret ? input.FocusAffinity : TextAffinity.Upstream));
                r = new Rect(r.X, r.Y, Math.Max(1, r.Width), r.Height);
            }
            else
            {
                var rects = new List<Rect>();
                tl.GetSelectionRects(new TextRange(ds, de), rects);
                r = rects.Count > 0 ? rects[0] : tl.GetCaretRect(new TextPosition(ds));
            }
            rect = new Rect(ox + r.X, oy + r.Y, r.Width, r.Height);
        }
        else if (input.HasPaintedGeometry)
            rect = new Rect(box.Border.X + input.CaretLocal.X, box.Border.Y + input.CaretLocal.Y, Math.Max(1, input.CaretLocal.Width), input.CaretLocal.Height);
        else
            rect = new Rect(box.ContentX, box.ContentY, 1, Math.Max(1, box.ContentHeight));
        return _root.Pipeline is RenderPipeline pipeline ? pipeline.MapRectToWindow(input, rect) : rect;
    }
}
