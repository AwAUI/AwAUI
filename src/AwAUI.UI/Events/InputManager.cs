using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>命中测试的接入点：布局集成后由它把客户区坐标映射到最内层元素。</summary>
public abstract class HitTester
{
    public abstract Element? HitTest(Point position);
}

/// <summary>
/// 输入派发（design/05「事件」）：DOM 式的捕获 → 目标 → 冒泡；指针捕获；悬停跟踪（沿祖先链维护 <c>:hover</c>，
/// 派发不冒泡的 <c>pointerenter</c> / <c>pointerleave</c>）；按下态（<c>:active</c>）；点击合成；键盘派发与默认动作
/// （Tab 移动焦点、按钮的回车/空格激活、输入框的提交与删除）。
/// <para>
/// 命中测试尚未接入：派发方法接受调用方给出的命中结果；也可设置 <see cref="HitTester"/> 后调用不带命中结果的重载。
/// </para>
/// </summary>
public sealed partial class InputManager
{
    readonly UIRoot _root;
    readonly Dictionary<long, Element> _captures = new();
    readonly Dictionary<long, Element> _pressTargets = new();
    readonly Dictionary<long, ActivePointerInfo> _activePointers = new();
    readonly List<Element> _path = new();
    readonly List<Element> _entering = new();
    readonly GestureArenaManager _gestures;
    Element? _hover;
    Element? _active;
    long _activePointer = long.MinValue;
    int _cancelSequence;
    long _lastCancelledPointerId = long.MinValue;
    ButtonElement? _spacePressed;

    // 最近一次指针事件（应用内拖动在起点与 dragleave 时使用）
    long _lastPointerId = long.MinValue;
    Point _lastPointerPosition;
    KeyModifiers _lastPointerModifiers;
    PointerType _lastPointerDevice = PointerType.Mouse;
    PointerButtons _lastPointerButtons;
    Element? _lastDblClickTarget;
    TimeSpan _lastDblClickTime;
    Point _lastDblClickPosition;
    int _pointerClickCount;

    // 没有平台 DragSource 时的应用内拖动会话（design/04「拖放」）
    InProcessDrag? _dragSession;
    PendingDrag? _pendingDrag;
    int _dragSequence;

    // 平台原生触控板手势锁定目标与连续轻扫累计状态（design/21、B9）
    Element? _pinchGestureTarget;
    Element? _rotateGestureTarget;
    Element? _swipeGestureTarget;
    float _swipeAccumX;
    float _swipeAccumY;
    TimeSpan _swipeStartTime;
    byte _swipeFingers;

    internal InputManager(UIRoot root)
    {
        _root = root;
        _gestures = new GestureArenaManager(this);
    }

    /// <summary>本输入管理器所属的根（手势识别器派发高层事件时使用）。</summary>
    internal UIRoot Root => _root;

    /// <summary>UI 线程的时间源（手势的 Hold 超时用）。</summary>
    internal UIClock? Clock => _root.Clock;

    /// <summary>命中测试（布局集成后设置）。</summary>
    public HitTester? HitTester { get; set; }

    /// <summary>滚动系统（帧管线挂接时设置）：滚轮、键盘滚动、触摸拖动滚动与滚动条操作（design/21）。</summary>
    internal ScrollManager? Scrolling { get; set; }

    bool _focusingFromPointer;

    /// <summary>聚焦时不滚动到可见（<see cref="FocusOptions.PreventScroll"/>）。</summary>
    internal bool PreventRevealOnFocus;

    // ------------------------------------------------------------ 根级预览（design/23 第 1 层：外部点击、Esc）

    /// <summary>
    /// 指针按下在派发给元素之前于根级报告（相当于 document 上的捕获监听器）：<see cref="Event.Target"/> 是命中的元素
    /// （被模态层屏蔽时是根元素；没有命中时为 null）。处理器调用 <see cref="Event.StopPropagation"/> 则不再派发给元素，
    /// 调用 <see cref="Event.PreventDefault"/> 则不执行默认动作（按下时聚焦）。DismissableLayer 用它判断外部点击。
    /// </summary>
    public event Action<PointerEvent>? PreviewPointerDown;

    /// <summary>指针抬起在派发之前于根级报告（语义同 <see cref="PreviewPointerDown"/>）。</summary>
    public event Action<PointerEvent>? PreviewPointerUp;

    /// <summary>
    /// 按键按下在派发给焦点元素之前于根级报告（document 上的捕获监听器）：<see cref="Event.Target"/> 是将要收到它的元素。
    /// 处理器调用 <see cref="Event.PreventDefault"/> 阻止默认动作（Tab 移动焦点、按钮激活 ...），调用 <see cref="Event.StopPropagation"/>
    /// 则不再派发给元素。DismissableLayer 用它处理 Escape，FocusScope 用它处理 Tab 回绕。
    /// </summary>
    public event Action<KeyEvent>? PreviewKeyDown;

    void RaisePreview<T>(Action<T>? handler, T e, Element? target) where T : Event
    {
        if (handler is null) return;
        e.Target = target;
        e.CurrentTarget = null;
        foreach (Action<T> h in handler.GetInvocationList())
        {
            try
            {
                h(e);
            }
            catch (Exception ex)
            {
                _root.ReportError(ex, null, ErrorPhase.EventHandler);
            }
            if (e.IsImmediatePropagationStopped) break;
        }
    }

    /// <summary>当前悬停的最内层元素。</summary>
    public Element? HoveredElement => _hover;

    /// <summary>当前按下（<c>:active</c>）的最内层元素。</summary>
    public Element? ActiveElement => _active;

    /// <summary>当前是否有按下的指针（拖动、长按、触摸中）。用于按交互节奏合并语义树等高成本更新。</summary>
    public bool HasActivePointers => _activePointers.Count > 0;

    /// <summary>
    /// 活动指针（已按下、尚未抬起 / 取消的触摸、笔或鼠标）的位置或集合发生变化。DevTools 叠加层据此重新合成触摸点；
    /// 只跟踪经 <see cref="DispatchPointer(in RawPointerEvent, Element?)"/> 派发的指针，不改变命中、捕获、悬停与滚动手势行为。
    /// </summary>
    internal event Action? ActivePointersChanged;

    /// <summary>把当前活动指针复制到 <paramref name="destination"/>（先清空）。顺序不保证。</summary>
    internal void GetActivePointers(List<ActivePointerInfo> destination)
    {
        destination.Clear();
        foreach (var kv in _activePointers) destination.Add(kv.Value);
    }

    /// <summary>
    /// 记录活动指针（按下时加入，移动时更新位置，抬起 / 取消时移除）。覆盖层只在触摸 / 笔上绘制；鼠标也记录，
    /// 以便状态一致，但不绘制。
    /// </summary>
    void TrackActivePointer(in RawPointerEvent raw)
    {
        switch (raw.Type)
        {
            case RawPointerEventType.Down:
                _activePointers[raw.PointerId] = new ActivePointerInfo(raw.PointerId, raw.Position, raw.Device);
                ActivePointersChanged?.Invoke();
                break;
            case RawPointerEventType.Move:
                if (_activePointers.TryGetValue(raw.PointerId, out var previous))
                {
                    _activePointers[raw.PointerId] = new ActivePointerInfo(raw.PointerId, raw.Position, raw.Device);
                    if (previous.Position != raw.Position || previous.Type != raw.Device) ActivePointersChanged?.Invoke();
                }
                break;
            case RawPointerEventType.Up:
            case RawPointerEventType.Cancel:
                if (_activePointers.Remove(raw.PointerId)) ActivePointersChanged?.Invoke();
                break;
        }
    }

    // ------------------------------------------------------------ 指针

    /// <summary>该指针是否有手势识别器已进入触发态（如长按/滑动/拖动），应阻止只读文本选择介入。</summary>
    internal bool IsGestureClaimingTextSelection(long pointerId) => _gestures.ClaimsTextSelection(pointerId);

    /// <summary>用 <see cref="HitTester"/> 命中后派发；指针已被元素捕获时跳过整树命中测试。</summary>
    public void DispatchPointer(in RawPointerEvent raw)
    {
        if (raw.Type is RawPointerEventType.Move or RawPointerEventType.Up or RawPointerEventType.Cancel
            && _dragSession is null)
        {
            // 滚动条拖动或已锁定的触摸滚动会由 PreviewPointer 直接消费且不读取 hit，跳过冗余的整树命中测试；
            // 仍传入捕获滚动的元素，使模态层按捕获者所属子树判断屏蔽范围，而非把 null 视为外部。
            if (Scrolling is not null && Scrolling.IsPointerCapturingScroll(raw.PointerId))
            {
                DispatchPointer(raw, Scrolling.GetPointerCapturingElement(raw.PointerId));
                return;
            }
            if (_captures.TryGetValue(raw.PointerId, out var captured)
                && captured.IsAttached && ReferenceEquals(captured.Root, _root)
                && (Scrolling is null || !Scrolling.IsPointerActive(raw.PointerId)))
            {
                DispatchPointer(raw, captured);
                return;
            }
        }
        DispatchPointer(raw, HitTester?.HitTest(raw.Position));
    }

    /// <summary>派发原始指针事件；<paramref name="hit"/> 为该位置命中的最内层元素（null 表示没有命中任何元素）。</summary>
    public void DispatchPointer(in RawPointerEvent raw, Element? hit)
    {
        _root.BeginDispatch();
        try
        {
            _lastPointerId = raw.PointerId;
            _lastPointerPosition = raw.Position;
            _lastPointerModifiers = raw.Modifiers;
            _lastPointerDevice = raw.Device;
            _lastPointerButtons = raw.Buttons;
            // Track releases even when a local drag consumes the normal pointer-up route.
            TrackActivePointer(raw);
            // 应用内拖动（没有平台 DragSource 时）：该指针的后续事件全部用于拖动，不再走常规派发与点击合成
            if (_dragSession is { } dragSession && dragSession.PointerId == raw.PointerId)
            {
                if (raw.Type != RawPointerEventType.Down)
                {
                    ContinueInProcessDrag(dragSession, raw);
                    return;
                }
                // A platform can lose the release outside the window.
                CancelInProcessDrag();
            }
            if (hit is not null && !ReferenceEquals(hit.Root, _root)) hit = null;
            if (hit is not null && hit.IsTextNode) hit = hit.Parent;
            // 模态层屏蔽其下的内容（Radix 的 disableOutsidePointerEvents）：命中改为根元素（相当于 body 设了 pointer-events: none）
            bool blocked = false;
            if (raw.Type != RawPointerEventType.Leave && _root.IsPointerBlocked(hit))
            {
                hit = _root.RootElement;
                blocked = true;
            }
            // 拖动或触摸跟踪中途弹出更高模态层时，屏蔽移动但仍需在松手/取消时结束跟踪，防止捕获残留锁死后续输入
            if (blocked && Scrolling is { } blockedScrolling
                && raw.Type is RawPointerEventType.Up or RawPointerEventType.Cancel
                && blockedScrolling.IsPointerActive(raw.PointerId))
            {
                if (blockedScrolling.CancelPointer(raw.PointerId))
                {
                    CancelPendingDrag(raw.PointerId);
                    _root.Selection.CancelDrag(raw.PointerId);
                    if (_gestures.IsTracking(raw.PointerId))
                        _gestures.PointerCancel(CreatePointerEvent("pointercancel", raw, bubbles: true));
                    return;
                }
            }
            // 触摸选择手柄优先于滚动系统与常规派发，防止拖动手柄被滚动容器劫持
            if (!blocked && _root.Selection.PreviewTouchHandlePointer(raw))
                return;
            // 滚动系统先看：滚动条上的按下与拖动、已经变成滚动的触摸拖动都不再派发给元素
            if (!blocked && Scrolling is { } scrolling && raw.Type != RawPointerEventType.Wheel && scrolling.PreviewPointer(raw, hit))
            {
                // 指针被滚动系统接管：取消该指针上的手势竞技场与文本拖选/长按等待
                CancelPendingDrag(raw.PointerId);
                _root.Selection.CancelDrag(raw.PointerId);
                if (_gestures.IsTracking(raw.PointerId))
                    _gestures.PointerCancel(CreatePointerEvent("pointercancel", raw, bubbles: true));
                return;
            }
            _captures.TryGetValue(raw.PointerId, out var captured);
            var target = captured ?? hit;
            switch (raw.Type)
            {
                case RawPointerEventType.Enter:
                    if (raw.Device != PointerType.Touch || raw.Buttons != PointerButtons.None) UpdateHover(target, raw);
                    break;

                case RawPointerEventType.Move:
                {
                    if (raw.Device != PointerType.Touch || raw.Buttons != PointerButtons.None) UpdateHover(target, raw);
                    int dragSeq = _dragSequence;
                    bool hadCapture = _captures.ContainsKey(raw.PointerId);
                    if (target is not null) DispatchPointerEvent(target, "pointermove", EventKind.PointerMove, EventKind.PointerMoveCapture, raw);
                    if (_dragSequence != dragSeq || _dragSession is not null || (!hadCapture && _captures.ContainsKey(raw.PointerId)))
                    {
                        CancelPendingDrag(raw.PointerId);
                        if (_dragSession is not null) break;
                    }
                    TextPointerMove(raw);
                    // 手势竞技场先于只读文本拖选观察移动：若 Swipe / Pan / LongPress 已触发，立即撤销未决拖选，避免同时触发
                    if (_gestures.IsTracking(raw.PointerId)) _gestures.PointerMove(CreatePointerEvent("pointermove", raw, bubbles: true));
                    if (_gestures.ClaimsTextSelection(raw.PointerId))
                    {
                        CancelPendingDrag(raw.PointerId);
                        _root.Selection.CancelDrag(raw.PointerId);
                    }
                    else
                    {
                        if (TryAdvancePendingDrag(raw)) break;
                        _root.Selection.PointerMove(raw);
                    }
                    break;
                }

                case RawPointerEventType.Down:
                {
                    _root.FocusManager.LastInteractionWasKeyboard = false;
                    if (raw.Device == PointerType.Touch) UpdateHover(target, raw);
                    if (raw.Device == PointerType.Touch && _activePointers.Count > 1) _pendingDrag = null;
                    if (target is null)
                    {
                        if (PreviewPointerDown is not null) RaisePreview(PreviewPointerDown, CreatePointerEvent("pointerdown", raw, bubbles: true), null);
                        _root.FocusManager.ClearFocus();
                        _root.Selection.Clear();
                        break;
                    }
                    int cancelSeq = _cancelSequence;
                    int dragSeq = _dragSequence;
                    var downEvent = CreatePointerEvent("pointerdown", raw, bubbles: true);
                    RaisePreview(PreviewPointerDown, downEvent, target);
                    bool proceed = downEvent.IsPropagationStopped
                        ? !downEvent.DefaultPrevented
                        : Dispatch(target, downEvent, EventKind.PointerDown, EventKind.PointerDownCapture);
                    // 平台在 pointerdown 处理器内同步取消了该指针（例如 Win32/macOS BeginDragMove -> ReleaseCapture -> Cancel），
                    // 不能再把已取消的指针写回 :active / _pressTargets 或启动手势。
                    if (_cancelSequence != cancelSeq && _lastCancelledPointerId == raw.PointerId) break;
                    // 被屏蔽的按下不改变焦点（模态层之下的内容不可交互）
                    if (blocked) proceed = false;
                    if (!target.IsAttached) break;
                    if (_active is null)
                    {
                        _activePointer = raw.PointerId;
                        SetActive(target);
                    }
                    _pressTargets[raw.PointerId] = target;
                    Element? draggableSource = null;
                    if (proceed && _dragSequence == dragSeq && _dragSession is null
                        && !_captures.ContainsKey(raw.PointerId)
                        && !(raw.Device == PointerType.Touch && _activePointers.Count > 1)
                        && IsPrimaryDragDown(raw))
                    {
                        draggableSource = FindDraggable(target);
                        if (draggableSource is not null)
                            _pendingDrag = new PendingDrag(raw.PointerId, draggableSource, raw.Position, raw.Device);
                    }
                    if (proceed)
                    {
                        var focusable = FindFocusable(target);
                        bool alreadyFocused = focusable is not null && ReferenceEquals(_root.FocusManager.FocusedElement, focusable);
                        if (focusable is not null)
                        {
                            _focusingFromPointer = true;
                            try
                            {
                                _root.FocusManager.Focus(focusable, FocusOrigin.Pointer);
                            }
                            finally
                            {
                                _focusingFromPointer = false;
                            }
                        }
                        else if (!IsInsideDisabled(target)) _root.FocusManager.ClearFocus();
                        if (focusable is InputElement input && ReferenceEquals(_root.FocusManager.FocusedElement, input))
                        {
                            _root.Selection.Clear();
                            TextPointerDown(input, raw, alreadyFocused);
                        }
                        else if (target.IsFocusable || draggableSource is not null)
                        {
                            // 控件本身（按钮、滑块等）或可拖动元素：不开始文本选择，也不保留旧选区
                            _root.Selection.Clear();
                        }
                        else _root.Selection.PointerDown(raw, target);
                    }
                    // 普通 pointerdown 派发之后（已有指针捕获被尊重），让沿途识别器入场
                    _gestures.PointerDown(raw.PointerId, target, downEvent);
                    break;
                }

                case RawPointerEventType.Up:
                {
                    CancelPendingDrag(raw.PointerId);
                    var upEvent = CreatePointerEvent("pointerup", raw, bubbles: true);
                    RaisePreview(PreviewPointerUp, upEvent, target);
                    if (target is not null && !upEvent.IsPropagationStopped) Dispatch(target, upEvent, EventKind.PointerUp, EventKind.PointerUpCapture);
                    if (raw.PointerId == _activePointer) ClearActive();
                    if (_pressTargets.TryGetValue(raw.PointerId, out var press))
                    {
                        _pressTargets.Remove(raw.PointerId);
                        if (raw.ChangedButton == PointerButtons.Left && target is not null && press.IsAttached && target.IsAttached)
                        {
                            var clickTarget = CommonAncestor(press, target);
                            if (clickTarget is not null && !IsInsideDisabled(clickTarget))
                            {
                                var settings = _root.PlatformSettings;
                                var interval = settings?.DoubleClickTime ?? TimeSpan.FromMilliseconds(500);
                                var distance = settings?.DoubleClickDistance ?? 4.0;
                                var isRepeat = ReferenceEquals(_lastDblClickTarget, clickTarget)
                                    && raw.Timestamp > TimeSpan.Zero
                                    && _lastDblClickTime > TimeSpan.Zero
                                    && raw.Timestamp >= _lastDblClickTime
                                    && (raw.Timestamp - _lastDblClickTime) <= interval
                                    && Math.Abs(raw.Position.X - _lastDblClickPosition.X) <= distance
                                    && Math.Abs(raw.Position.Y - _lastDblClickPosition.Y) <= distance;
                                _pointerClickCount = isRepeat ? _pointerClickCount + 1 : 1;
                                _lastDblClickTarget = clickTarget;
                                _lastDblClickTime = raw.Timestamp;
                                _lastDblClickPosition = raw.Position;
                                var clickEvent = CreatePointerEvent("click", raw, bubbles: true);
                                clickEvent.ClickCount = _pointerClickCount;
                                if (HasHandlerOnPath(clickTarget, EventKind.Click, EventKind.ClickCapture))
                                    Dispatch(clickTarget, clickEvent, EventKind.Click, EventKind.ClickCapture);
                                if (_pointerClickCount == 2 && clickTarget.IsAttached
                                    && HasHandlerOnPath(clickTarget, EventKind.DoubleClick, null))
                                {
                                    var dblEvent = CreatePointerEvent("dblclick", raw, bubbles: true);
                                    dblEvent.ClickCount = 2;
                                    Dispatch(clickTarget, dblEvent, EventKind.DoubleClick, null);
                                }
                            }
                        }
                    }
                    _captures.Remove(raw.PointerId);
                    TextPointerUp(raw.PointerId);
                    if (raw.Device == PointerType.Touch) UpdateHover(null, raw);
                    if (_gestures.PointerUp(upEvent)) _root.Selection.CancelDrag(raw.PointerId);
                    else _root.Selection.PointerUp(raw.PointerId);
                    if (_notifyPending && _lastPointerButtons == PointerButtons.None) AfterFrame();
                    break;
                }

                case RawPointerEventType.Cancel:
                    _cancelSequence++;
                    _lastCancelledPointerId = raw.PointerId;
                    CancelPendingDrag(raw.PointerId);
                    if (target is not null) DispatchPointerEvent(target, "pointercancel", EventKind.PointerCancel, null, raw);
                    if (raw.PointerId == _activePointer) ClearActive();
                    _pressTargets.Remove(raw.PointerId);
                    _captures.Remove(raw.PointerId);
                    TextPointerUp(raw.PointerId);
                    _root.Selection.CancelDrag(raw.PointerId);
                    if (raw.Device == PointerType.Touch) UpdateHover(null, raw);
                    _gestures.PointerCancel(CreatePointerEvent("pointercancel", raw, bubbles: true));
                    if (_notifyPending && _lastPointerButtons == PointerButtons.None) AfterFrame();
                    break;

                case RawPointerEventType.Leave:
                    if (raw.Buttons == PointerButtons.None) CancelPendingDrag(raw.PointerId);
                    if (captured is null) UpdateHover(null, raw);
                    break;

                case RawPointerEventType.Wheel:
                    // 滚动锁定（模态打开时，design/23 ScrollLock）：允许的子树之外的滚轮不派发、不滚动
                    if (_root.IsScrollLocked(target)) break;
                    // 先派发可取消的 wheel，再由滚动系统滚动（design/21）
                    Scrolling?.OnWheel(raw, target);
                    break;
            }
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    // ------------------------------------------------------------ 应用内拖动（design/04「拖放」）

    /// <summary>
    /// 从元素开始一次拖动：窗口有 <see cref="DragSource"/> 特性时交给平台（跨应用拖动），否则建立应用内会话，
    /// 由本管理器把该指针的后续移动 / 抬起翻译成拖放事件（design/04「拖放」）。只在指针按下 / 移动的处理器中调用。
    /// </summary>
    /// <remarks>
    /// 平台拖动优先，回退规则（只依据「任务是否以异常结束」判断，保证确定性）：
    /// <list type="bullet">
    /// <item><c>StartDragAsync</c> 同步抛出、返回 null 或返回的任务出错（<see cref="Task.IsFaulted"/>）：
    /// 平台没有完成这次拖动（例如原生调用失败），退回应用内会话。</item>
    /// <item>任务以取消结束：平台已经接管并主动中止了拖动（用户按 ESC 等），返回 None，不再启动应用内会话。</item>
    /// <item>任务正常完成，包括返回 <see cref="DragDropEffects.None"/>：平台确实执行过一次拖动
    /// （用户取消或目标拒绝），不能把它当成「平台不可用」，因此不建立应用内会话。</item>
    /// </list>
    /// </remarks>
    internal Task<DragDropEffects> StartDrag(Element source, DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual = null)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (source is null || !source.IsAttached || !ReferenceEquals(source.Root, _root))
            return Task.FromResult(DragDropEffects.None);
        _dragSequence++;
        // Native path-based drag sources cannot export a stream-backed file. Preserve the
        // complete batch for local targets instead of silently dropping the pathless items.
        foreach (var file in data.Files)
            if (file is VirtualStorageFile)
                return StartInProcessDrag(source, data, allowedEffects, visual);
        var dragSource = _root.Host?.Window.GetFeature<DragSource>();
        if (dragSource is not null)
        {
            Task<DragDropEffects>? platformTask;
            try
            {
                platformTask = visual is null
                    ? dragSource.StartDragAsync(data, allowedEffects)
                    : dragSource.StartDragAsync(data, allowedEffects, visual);
            }
            catch
            {
                // 平台在调用中同步失败：退回应用内拖动
                return StartInProcessDrag(source, data, allowedEffects, visual);
            }
            if (platformTask is not null)
                return AwaitPlatformDrag(platformTask, source, data, allowedEffects, visual);
            // 没有返回任务 = 平台没有开始拖动
        }
        return StartInProcessDrag(source, data, allowedEffects, visual);
    }

    /// <summary>等待平台拖动；任务出错时退回应用内会话，取消 / 正常完成由平台负责。</summary>
    async Task<DragDropEffects> AwaitPlatformDrag(Task<DragDropEffects> platformTask, Element source,
        DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
    {
        try
        {
            return await platformTask.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 平台已经接管并取消了这次拖动：这是一次真实拖动的取消，不是平台不可用
            return DragDropEffects.None;
        }
        catch
        {
            // 任务出错 = 平台未能开始 / 完成拖动：退回应用内会话（与同步抛出同一规则）；
            // 异步出错时续体可能在线程池上，应用内会话必须回到 UI 线程建立。
            return await StartInProcessOnUiThread(source, data, allowedEffects, visual).ConfigureAwait(true);
        }
    }

    /// <summary>在 UI 线程建立应用内拖动会话（没有调度器或已在该线程时直接执行）。</summary>
    Task<DragDropEffects> StartInProcessOnUiThread(Element source, DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
    {
        var dispatcher = _root.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            return StartInProcessDrag(source, data, allowedEffects, visual);
        var completion = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Post(async () =>
        {
            try { completion.TrySetResult(await StartInProcessDrag(source, data, allowedEffects, visual).ConfigureAwait(true)); }
            catch (Exception e) { completion.TrySetException(e); }
        });
        return completion.Task;
    }

    /// <summary>建立应用内拖动会话；指针已经抬起或没有活动指针时返回 None。</summary>
    internal Task<DragDropEffects> StartInProcessDrag(Element source, DataTransfer data, DragDropEffects allowedEffects,
        DragVisual? visual, Action<Point>? onUnhandledDrop = null)
    {
        CancelInProcessDrag();
        _dragSequence++;
        if (_lastPointerId == long.MinValue || _lastPointerButtons == PointerButtons.None)
            return Task.FromResult(DragDropEffects.None);
        Scrolling?.CancelPointer(_lastPointerId);
        _root.Selection.CancelDrag(_lastPointerId);
        var session = new InProcessDrag(_lastPointerId, _lastPointerDevice, source, data, allowedEffects, visual)
        {
            OnUnhandledDrop = onUnhandledDrop,
        };
        AttachDragVisualOverlay(session, _lastPointerPosition);
        _dragSession = session;
        _root.DragDrop.Enter(data, _lastPointerPosition, allowedEffects, _lastPointerModifiers);
        // 指针未移动就放下时也要有 dragover 的机会（与 DOM 的 dragenter → dragover 顺序一致）
        _root.DragDrop.Over(data, _lastPointerPosition, allowedEffects, _lastPointerModifiers);
        return session.Completion.Task;
    }

    void AttachDragVisualOverlay(InProcessDrag session, Point pointer)
    {
        if (session.Visual?.Image is not { Width: > 0, Height: > 0 } bmp) return;
        var layer = _root.Overlay.CreateLayer(int.MaxValue - 1, null);
        layer.SetInlineStyle("position:fixed;inset:0;pointer-events:none;overflow:visible;");
        var img = new ImageElement();
        img.SetSource(ImageSource.FromBitmap(bmp));
        img.SetAttributeOverride("data-drag-visual", "true");
        layer.InsertChildDirect(img);
        session.VisualLayer = layer;
        session.VisualImage = img;
        UpdateDragVisualPosition(session, pointer);
    }

    static void UpdateDragVisualPosition(InProcessDrag session, Point pointer)
    {
        if (session.VisualImage is not { } img || session.Visual is not { } visual) return;
        double left = pointer.X - visual.Anchor.X;
        double top = pointer.Y - visual.Anchor.Y;
        img.SetInlineStyle(string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            "position:fixed;left:{0:0.###}px;top:{1:0.###}px;width:{2}px;height:{3}px;pointer-events:none;",
            left, top, visual.Image.Width, visual.Image.Height));
    }

    void DetachDragVisualOverlay(InProcessDrag session)
    {
        if (session.VisualLayer is { } layer)
        {
            session.VisualLayer = null;
            session.VisualImage = null;
            _root.Overlay.RemoveLayer(layer);
        }
    }

    /// <summary>是否有进行中的应用内拖动会话。</summary>
    internal bool IsDragging => _dragSession is not null;

    /// <summary>取消进行中的应用内拖动（Escape、窗口失焦、指针取消）：结束并派发 <c>dragleave</c>。</summary>
    internal void CancelInProcessDrag()
    {
        _pendingDrag = null;
        var session = _dragSession;
        if (session is null) return;
        _dragSession = null;
        DetachDragVisualOverlay(session);
        _root.DragDrop.Cancel();
        _pressTargets.Remove(session.PointerId);
        _captures.Remove(session.PointerId);
        if (session.PointerId == _activePointer) ClearActive();
        _gestures.PointerCancel(CreatePointerEvent("pointercancel", CancelEvent(session), bubbles: true));
        session.Completion.TrySetResult(DragDropEffects.None);
    }

    RawPointerEvent CancelEvent(InProcessDrag session) =>
        new(RawPointerEventType.Cancel, session.Device, session.PointerId, _lastPointerPosition,
            PointerButtons.None, PointerButtons.None, _lastPointerModifiers, TimeSpan.Zero);

    void ContinueInProcessDrag(InProcessDrag session, in RawPointerEvent raw)
    {
        switch (raw.Type)
        {
            case RawPointerEventType.Enter:
            case RawPointerEventType.Move:
                UpdateDragVisualPosition(session, raw.Position);
                _root.DragDrop.Over(session.Data, raw.Position, session.Allowed, raw.Modifiers);
                break;
            case RawPointerEventType.Up:
                FinishInProcessDrag(session, raw);
                break;
            case RawPointerEventType.Leave when session.OnUnhandledDrop is not null:
                // Captured tab drags may still receive an up outside the client area. Leave
                // clears the marker, while Escape, cancellation and focus loss still abort.
                _root.DragDrop.Leave();
                break;
            case RawPointerEventType.Cancel:
            case RawPointerEventType.Leave:
                CancelInProcessDrag();
                break;
            // 滚轮等不属于拖动：吞掉，避免拖动中滚动内容
        }
    }

    void FinishInProcessDrag(InProcessDrag session, in RawPointerEvent raw)
    {
        if (!ReferenceEquals(_dragSession, session)) return;
        _dragSession = null;
        DetachDragVisualOverlay(session);
        var effect = _root.DragDrop.Drop(session.Data, raw.Position, session.Allowed, raw.Modifiers);
        if (raw.PointerId == _activePointer) ClearActive();
        _pressTargets.Remove(raw.PointerId);
        _captures.Remove(raw.PointerId);
        TextPointerUp(raw.PointerId);
        _root.Selection.PointerUp(raw.PointerId);
        // 按下时入场的手势不再有机会完成，显式取消（不合成 click）
        _gestures.PointerCancel(CreatePointerEvent("pointercancel", raw, bubbles: true));
        session.Completion.TrySetResult(effect);
        if (effect == DragDropEffects.None) session.OnUnhandledDrop?.Invoke(raw.Position);
    }

    const DragDropEffects DefaultDragAllowedEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;

    static bool IsPrimaryDragDown(in RawPointerEvent raw) => raw.Device switch
    {
        PointerType.Mouse => raw.ChangedButton == PointerButtons.Left,
        _ => raw.ChangedButton is PointerButtons.Left or PointerButtons.None,
    };

    static Element? FindDraggable(Element target)
    {
        for (var e = target; e is not null; e = e.Parent)
        {
            if (e.IsDisabled && e.CanBeDisabled) return null;
            var state = e.DraggableState;
            if (state.HasValue) return state.Value ? e : null;
            // 输入框默认由文本编辑处理拖动选择，不向上冒泡触发祖先的 draggable="true"
            if (e is InputElement) return null;
        }
        return null;
    }

    void CancelPendingDrag(long pointerId)
    {
        if (_pendingDrag is { } p && p.PointerId == pointerId) _pendingDrag = null;
    }

    bool TryAdvancePendingDrag(in RawPointerEvent raw)
    {
        if (_pendingDrag is not { } pending || pending.PointerId != raw.PointerId) return false;
        if (raw.Device == PointerType.Mouse && (raw.Buttons & PointerButtons.Left) == 0)
        {
            _pendingDrag = null;
            return false;
        }
        var source = pending.Source;
        if (!source.IsAttached || !ReferenceEquals(source.Root, _root) || !source.Draggable || IsInsideDisabled(source))
        {
            _pendingDrag = null;
            return false;
        }
        float threshold = pending.Device == PointerType.Mouse
            ? (float)(_root.PlatformSettings?.DoubleClickDistance ?? 4.0)
            : GestureSettings.Default.SlopFor(pending.Device);
        float dx = raw.Position.X - pending.StartPosition.X;
        float dy = raw.Position.Y - pending.StartPosition.Y;
        if (dx * dx + dy * dy <= threshold * threshold) return false;
        _pendingDrag = null;
        return TryStartDeclarativeDrag(source, raw);
    }

    bool TryStartDeclarativeDrag(Element source, in RawPointerEvent raw)
    {
        var data = new DataTransfer();
        var startEvent = new DragEvent("dragstart", data, raw.Position, DefaultDragAllowedEffects, raw.Modifiers);
        int dragSeq = _dragSequence;
        bool proceed = Dispatch(source, startEvent, EventKind.DragStart, null);
        if (_dragSequence != dragSeq || _dragSession is not null) return true;
        if (!proceed || !source.IsAttached || !ReferenceEquals(source.Root, _root)) return false;

        if (raw.PointerId == _activePointer) ClearActive();
        _pressTargets.Remove(raw.PointerId);
        _captures.Remove(raw.PointerId);
        TextPointerUp(raw.PointerId);
        _root.Selection.CancelDrag(raw.PointerId);
        if (_gestures.IsTracking(raw.PointerId))
            _gestures.PointerCancel(CreatePointerEvent("pointercancel", raw, bubbles: true));

        var allowed = startEvent.AllowedEffects;
        var task = source.StartDragAsync(data, allowed, startEvent.Visual);
        ObserveDragEnd(source, data, allowed, task);
        return true;
    }

    void ObserveDragEnd(Element source, DataTransfer data, DragDropEffects allowed, Task<DragDropEffects> task)
    {
        if (task.IsCompleted)
        {
            DispatchDragEnd(source, data, allowed, CompletedEffect(task));
            return;
        }
        task.ContinueWith(t =>
        {
            var effect = CompletedEffect(t);
            var dispatcher = _root.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
                dispatcher.Post(() => DispatchDragEnd(source, data, allowed, effect));
            else
                DispatchDragEnd(source, data, allowed, effect);
        }, TaskContinuationOptions.ExecuteSynchronously);
    }

    static DragDropEffects CompletedEffect(Task<DragDropEffects> task)
    {
        if (task.IsFaulted)
        {
            _ = task.Exception;
            return DragDropEffects.None;
        }
        return task.IsCanceled ? DragDropEffects.None : task.Result;
    }

    void DispatchDragEnd(Element source, DataTransfer data, DragDropEffects allowed, DragDropEffects effect)
    {
        if (!source.IsAttached || !ReferenceEquals(source.Root, _root)) return;
        if (!HasHandlerOnPath(source, EventKind.DragEnd)) return;
        _root.BeginDispatch();
        try
        {
            var e = new DragEvent("dragend", data, _lastPointerPosition, allowed, _lastPointerModifiers)
            {
                Effect = DragDropManager.Clamp(effect, allowed),
            };
            Dispatch(source, e, EventKind.DragEnd, null);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    sealed class PendingDrag
    {
        internal PendingDrag(long pointerId, Element source, Point startPosition, PointerType device)
        {
            PointerId = pointerId;
            Source = source;
            StartPosition = startPosition;
            Device = device;
        }

        internal long PointerId { get; }
        internal Element Source { get; }
        internal Point StartPosition { get; }
        internal PointerType Device { get; }
    }

    sealed class InProcessDrag
    {
        internal Action<Point>? OnUnhandledDrop { get; init; }
        internal InProcessDrag(long pointerId, PointerType device, Element source, DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
        {
            PointerId = pointerId;
            Device = device;
            Source = source;
            Data = data;
            Allowed = allowedEffects;
            Visual = visual;
        }

        internal long PointerId { get; }
        internal PointerType Device { get; }
        internal Element Source { get; }
        internal DataTransfer Data { get; }
        internal DragDropEffects Allowed { get; }
        internal DragVisual? Visual { get; }
        internal Element? VisualLayer { get; set; }
        internal ImageElement? VisualImage { get; set; }
        internal TaskCompletionSource<DragDropEffects> Completion { get; } = new();
    }

    /// <summary>
    /// 按下变成了滚动（触摸拖动越过容差）：向按下的目标派发 <c>pointercancel</c>，清除按下态与指针捕获，之后的抬起不再合成 click。
    /// </summary>
    internal void CancelPointerForScroll(in RawPointerEvent raw)
    {
        _captures.TryGetValue(raw.PointerId, out var captured);
        _pressTargets.TryGetValue(raw.PointerId, out var press);
        var target = captured ?? press;
        if (target is { IsAttached: true }) DispatchPointerEvent(target, "pointercancel", EventKind.PointerCancel, null, raw);
        if (raw.PointerId == _activePointer) ClearActive();
        _pressTargets.Remove(raw.PointerId);
        _captures.Remove(raw.PointerId);
        TextPointerUp(raw.PointerId);
        _root.Selection.PointerUp(raw.PointerId);
    }

    /// <summary>焦点进入元素（非指针聚焦）：下一帧布局之后把它滚动到可见。</summary>
    void RevealFocus(Element element)
    {
        if (!_focusingFromPointer && !PreventRevealOnFocus) Scrolling?.RevealFocused(element);
    }

    /// <summary>测试与无障碍用的便捷方法：在 <paramref name="target"/> 上模拟一次鼠标左键按下 + 抬起。</summary>
    public void Click(Element target, Point position = default)
    {
        var down = new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, position, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero);
        var up = new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, position, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero);
        DispatchPointer(down, target);
        DispatchPointer(up, target);
    }

    /// <summary>激活元素（与键盘回车/空格、无障碍「点按」动作相同）：派发合成的 <c>click</c>。禁用时不派发。</summary>
    public bool Activate(Element target)
    {
        _root.BeginDispatch();
        try
        {
            if (!ReferenceEquals(target.Root, _root) || IsInsideDisabled(target)) return false;
            var e = new PointerEvent("click") { PointerId = -1, IsSynthetic = true, Button = PointerButtons.Left };
            return Dispatch(target, e, EventKind.Click, EventKind.ClickCapture);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    bool DispatchPointerEvent(Element target, string type, EventKind kind, EventKind? capture, in RawPointerEvent raw)
    {
        // 传播路径上没有任何处理器时（例如大多数 pointermove）不创建事件：结果等同于「默认动作未被阻止」
        if (!HasHandlerOnPath(target, kind, capture)) return true;
        var e = CreatePointerEvent(type, raw, bubbles: true);
        return Dispatch(target, e, kind, capture);
    }

    internal static bool HasHandlerOnPath(Element target, EventKind kind) => HasHandlerOnPath(target, kind, null);

    static bool HasHandlerOnPath(Element target, EventKind kind, EventKind? capture)
    {
        for (var el = target; el is not null; el = el.Parent)
        {
            if (el.GetHandler(kind) is not null) return true;
            if (capture is { } ck && el.GetHandler(ck) is not null) return true;
        }
        return false;
    }

    static PointerEvent CreatePointerEvent(string type, in RawPointerEvent raw, bool bubbles) => new(type, bubbles)
    {
        Position = raw.Position,
        PointerId = raw.PointerId,
        PointerType = raw.Device,
        Button = raw.ChangedButton,
        Buttons = raw.Buttons,
        Modifiers = raw.Modifiers,
        Pressure = raw.Pressure,
        Timestamp = raw.Timestamp,
    };

    /// <summary>
    /// 更新悬停：离开的元素（由内向外）清除 <c>:hover</c> 并收到 <c>pointerleave</c>，进入的元素（由外向内）设置 <c>:hover</c> 并收到
    /// <c>pointerenter</c>。两条链的公共祖先不变。
    /// </summary>
    public void UpdateHover(Element? hit, in RawPointerEvent raw)
    {
        if (hit is not null && !ReferenceEquals(hit.Root, _root)) hit = null;
        // 模态层之下的内容不悬停（宿主在布局之后按指针位置重新命中时同样适用）
        if (hit is not null && _root.IsPointerBlocked(hit)) hit = _root.RootElement;
        var old = _hover;
        if (ReferenceEquals(old, hit)) return;
        var lca = CommonAncestor(old, hit);
        _hover = hit;
        // pointerleave / pointerenter 不冒泡、没有捕获阶段：只有元素自身的处理器会被调用，没有处理器就不必创建事件
        for (var e = old; e is not null && !ReferenceEquals(e, lca); e = e.Parent)
        {
            e.SetState(PseudoStates.Hover, false);
            if (e.GetHandler(EventKind.PointerLeave) is not null)
                Dispatch(e, CreatePointerEvent("pointerleave", raw, bubbles: false), EventKind.PointerLeave, null);
        }
        // 复用暂存列表；处理器里重入 UpdateHover 时列表非空，退回新建
        var entering = _entering.Count == 0 ? _entering : new List<Element>();
        try
        {
            for (var e = hit; e is not null && !ReferenceEquals(e, lca); e = e.Parent) entering.Add(e);
            for (int i = entering.Count - 1; i >= 0; i--)
            {
                var e = entering[i];
                e.SetState(PseudoStates.Hover, true);
                if (e.GetHandler(EventKind.PointerEnter) is not null)
                    Dispatch(e, CreatePointerEvent("pointerenter", raw, bubbles: false), EventKind.PointerEnter, null);
            }
        }
        finally
        {
            entering.Clear();
        }
    }

    void SetActive(Element target)
    {
        _active = target;
        for (var e = target; e is not null; e = e.Parent) e.SetState(PseudoStates.Active, true);
    }

    void ClearActive()
    {
        for (var e = _active; e is not null; e = e.Parent) e.SetState(PseudoStates.Active, false);
        _active = null;
        _activePointer = long.MinValue;
    }

    static Element? FindFocusable(Element target)
    {
        for (var e = target; e is not null; e = e.Parent)
        {
            if (e.IsFocusable) return e;
            if (e.IsDisabled) return null;
        }
        return null;
    }

    static bool IsInsideDisabled(Element target)
    {
        for (var e = target; e is not null; e = e.Parent)
            if (e.IsDisabled && e.CanBeDisabled) return true;
        return false;
    }

    // ------------------------------------------------------------ 指针捕获

    internal void SetCapture(long pointerId, Element element)
    {
        if (!ReferenceEquals(element.Root, _root)) return;
        _captures[pointerId] = element;
    }

    internal void ReleaseCapture(long pointerId, Element element)
    {
        if (_captures.TryGetValue(pointerId, out var e) && ReferenceEquals(e, element)) _captures.Remove(pointerId);
    }

    internal Element? GetCapture(long pointerId) => _captures.TryGetValue(pointerId, out var e) ? e : null;

    // ------------------------------------------------------------ 键盘与文本

    /// <summary>
    /// 派发按键到焦点元素（没有焦点时到根元素）。未被 <see cref="Event.PreventDefault"/> 时执行默认动作：
    /// Tab / Shift+Tab 移动焦点；按钮上回车（按下时）与空格（抬起时）激活；输入框上的编辑键、剪贴板快捷键与回车提交
    /// （见 <see cref="InputElement"/>）。<paramref name="text"/> 是旧式调用方给出的按键文本，只用于推断逻辑键。
    /// </summary>
    public void DispatchKey(in RawKeyEvent raw, string? text = null) => DispatchKeyCore(raw, text, nativeTarget: null);

    internal bool DispatchKeyHandled(in RawKeyEvent raw, string? text = null) => DispatchKeyCore(raw, text, nativeTarget: null);

    internal bool DispatchNativeKey(NativeViewHostElement target, in RawKeyEvent raw) =>
        DispatchKeyCore(raw, null, target);

    bool DispatchKeyCore(in RawKeyEvent raw, string? text, NativeViewHostElement? nativeTarget)
    {
        _root.BeginDispatch();
        try
        {
            bool down = raw.Type == RawKeyEventType.Down;
            // Escape 取消进行中的应用内拖动（平台拖动由平台自己处理）
            if (down && raw.Key == PhysicalKey.Escape && _dragSession is not null)
            {
                CancelInProcessDrag();
                return true;
            }
            if (!PhysicalKeys.IsModifier(raw.Key))
            {
                _root.FocusManager.LastInteractionWasKeyboard = true;
                if (down) _textInput?.HideContextMenu();
            }
            Element? focused = null;
            if (nativeTarget is null)
            {
                focused = _root.FocusManager.FocusedElement;
                if (focused is not null && !focused.IsFocusable)
                {
                    _root.FocusManager.ClearFocus();
                    focused = _root.FocusManager.FocusedElement;
                }
            }
            var target = nativeTarget ?? focused ?? _root.RootElement;
            var e = new KeyEvent(down ? "keydown" : "keyup")
            {
                Key = KeyNames.Get(raw, text),
                PhysicalKey = raw.Key,
                Modifiers = raw.Modifiers,
                Location = raw.Location,
                Text = text,
                IsRepeat = raw.IsRepeat,
                IsComposing = target is InputElement { IsComposing: true },
                Timestamp = raw.Timestamp,
            };
            if (down) RaisePreview(PreviewKeyDown, e, target);
            bool proceed = e.IsPropagationStopped
                ? !e.DefaultPrevented
                : down
                    ? Dispatch(target, e, EventKind.KeyDown, EventKind.KeyDownCapture)
                    : Dispatch(target, e, EventKind.KeyUp, EventKind.KeyUpCapture);
            // 原生子视图自行处理未消费的默认动作（编辑、滚动及 Tab 导航等）。
            if (proceed && nativeTarget is null) DefaultKeyAction(target, raw, e.Key, down);
            return !proceed;
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    void DefaultKeyAction(Element target, in RawKeyEvent raw, string logicalKey, bool down)
    {
        const KeyModifiers commandMods = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta;
        if (!target.IsAttached) return;
        if (down)
        {
            if (target is InputElement input && EditingKeyAction(input, raw, logicalKey)) return;
            if (target is not InputElement && _textInput?.HandlesClipboardShortcuts != true
                && target.CustomTextInputClient?.Composition is null
                && Shortcuts.IsPrimaryShortcut(raw.Modifiers) && Shortcuts.ShortcutKey(raw.Key, logicalKey) == PhysicalKey.KeyV
                && DispatchPaste(target)) return;
            if (target is not InputElement && _root.Selection.HandleKey(raw, logicalKey)) return;
            switch (raw.Key)
            {
                case PhysicalKey.Tab when (raw.Modifiers & commandMods) == 0:
                    _root.FocusManager.MoveFocus(forward: (raw.Modifiers & KeyModifiers.Shift) == 0);
                    break;
                case PhysicalKey.Enter or PhysicalKey.NumpadEnter when target is ButtonElement b:
                    if (!b.IsDisabled) Activate(b);
                    break;
                case PhysicalKey.Enter or PhysicalKey.NumpadEnter
                    when _root.FocusManager.IsDirectionalNavigationEnabled
                         && target is not InputElement
                         && target.IsFocusable
                         && !IsInsideDisabled(target)
                         && (target.GetHandler(EventKind.Click) is not null || target.Role is Role.Button or Role.Link):
                    Activate(target);
                    break;
                case PhysicalKey.ArrowUp when (raw.Modifiers & (commandMods | KeyModifiers.Shift)) == 0:
                case PhysicalKey.ArrowDown when (raw.Modifiers & (commandMods | KeyModifiers.Shift)) == 0:
                case PhysicalKey.ArrowLeft when (raw.Modifiers & (commandMods | KeyModifiers.Shift)) == 0:
                case PhysicalKey.ArrowRight when (raw.Modifiers & (commandMods | KeyModifiers.Shift)) == 0:
                    if (_root.FocusManager.IsDirectionalNavigationEnabled)
                    {
                        var dir = raw.Key switch
                        {
                            PhysicalKey.ArrowUp => FocusDirection.Up,
                            PhysicalKey.ArrowDown => FocusDirection.Down,
                            PhysicalKey.ArrowLeft => FocusDirection.Left,
                            _ => FocusDirection.Right,
                        };
                        if (_root.FocusManager.MoveFocus(dir))
                            break;
                    }
                    Scrolling?.OnKey(target, raw);
                    break;
                case PhysicalKey.Space when target is ButtonElement b && !raw.IsRepeat:
                    if (!b.IsDisabled)
                    {
                        _spacePressed = b;
                        b.SetState(PseudoStates.Active, true);
                    }
                    break;
                case PhysicalKey.Space when target is ButtonElement:
                    break;
                default:
                    // 没有被处理的导航键滚动焦点所在的滚动容器
                    Scrolling?.OnKey(target, raw);
                    break;
            }
        }
        else if (raw.Key == PhysicalKey.Space && target is ButtonElement sb && ReferenceEquals(_spacePressed, sb))
        {
            _spacePressed = null;
            if (_active is null || !sb.IsInclusiveAncestorOf(_active)) sb.SetState(PseudoStates.Active, false);
            if (!sb.IsDisabled) Activate(sb);
        }
    }

    /// <summary>
    /// 文本输入（平台的 <c>OnTextInput</c>，即没有输入法客户端时的提交文本）：替换焦点输入框的选区（组合中则替换预编辑文本）并派发 <c>input</c>。
    /// </summary>
    public void DispatchTextInput(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _root.BeginDispatch();
        try
        {
            if (_root.FocusManager.FocusedElement is InputElement input && !input.IsDisabled && !input.ReadOnly)
                CommitText(input, text);
            else if (_root.FocusManager.FocusedElement is { } focused && !focused.IsDisabled && focused.CustomTextInputClient is { } custom && !custom.Options.IsReadOnly)
                custom.Commit(text);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    /// <summary>焦点离开 <paramref name="element"/>：取消其上尚未抬起的空格激活（与浏览器一致，之后的抬起不再触发 click）；输入框提交进行中的组合并断开输入法客户端。</summary>
    internal void OnFocusLeaving(Element element)
    {
        if (element is InputElement input) OnInputFocusLeaving(input);
        else if (element is NativeViewHostElement nativeHost) nativeHost.OnElementBlurred();
        else OnCustomFocusLeaving(element);
        var pressed = _spacePressed;
        if (pressed is null || !ReferenceEquals(pressed, element)) return;
        _spacePressed = null;
        if (_active is null || !pressed.IsInclusiveAncestorOf(_active)) pressed.SetState(PseudoStates.Active, false);
    }

    // ------------------------------------------------------------ 通用派发

    /// <summary>
    /// 以 DOM 语义派发自定义事件：捕获阶段调用 <paramref name="captureKind"/> 处理器，目标与冒泡阶段调用 <paramref name="kind"/> 处理器。
    /// 返回 false 表示默认动作被阻止。
    /// </summary>
    internal bool Dispatch<T>(Element target, T e, EventKind kind, EventKind? captureKind) where T : Event
    {
        var path = _path.Count == 0 ? _path : new List<Element>();
        try
        {
            for (var el = target; el is not null; el = el.Parent) path.Add(el);
            e.Target = target;
            if (captureKind is { } ck)
            {
                e.Phase = EventPhase.Capturing;
                for (int i = path.Count - 1; i >= 1 && !e.IsPropagationStopped; i--) Invoke(path[i], ck, e);
            }
            if (!e.IsPropagationStopped)
            {
                e.Phase = EventPhase.AtTarget;
                // DOM：目标上的捕获监听器与非捕获监听器分两轮调用，每轮之前都检查 stop propagation 标志
                if (captureKind is { } ck2) Invoke(target, ck2, e);
                if (!e.IsPropagationStopped) Invoke(target, kind, e);
            }
            if (e.Bubbles)
            {
                e.Phase = EventPhase.Bubbling;
                for (int i = 1; i < path.Count && !e.IsPropagationStopped; i++) Invoke(path[i], kind, e);
            }
            e.Phase = EventPhase.None;
            e.CurrentTarget = null;
            return !e.DefaultPrevented;
        }
        finally
        {
            path.Clear();
        }
    }

    void Invoke<T>(Element el, EventKind kind, T e) where T : Event
    {
        if (el.GetHandler(kind) is not Action<T> handler) return;
        e.CurrentTarget = el;
        try
        {
            handler(e);
        }
        catch (Exception ex)
        {
            _root.ReportError(ex, el.Owner, ErrorPhase.EventHandler);
        }
    }

    /// <summary>
    /// 向 <paramref name="target"/> 派发 <c>click</c>（冒泡）并返回默认动作是否未被阻止。供测试与无障碍动作使用。
    /// </summary>
    public bool DispatchClick(Element target)
    {
        _root.BeginDispatch();
        try
        {
            return Dispatch(target, new PointerEvent("click"), EventKind.Click, EventKind.ClickCapture);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    /// <summary>
    /// 向 <paramref name="target"/> 派发高层手势事件（<see cref="TapEvent"/> / <see cref="PanEvent"/>，冒泡）。
    /// 目标已从本根摘除时什么都不做。
    /// </summary>
    internal bool DispatchGesture<T>(Element target, T e, EventKind kind) where T : Event
    {
        _root.BeginDispatch();
        try
        {
            if (!target.IsAttached || !ReferenceEquals(target.Root, _root)) return false;
            return Dispatch(target, e, kind, null);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    /// <summary>
    /// 派发平台原生识别的触控板高级手势（<see cref="RawGestureEvent"/>）：
    /// 按 <see cref="HitTester"/> 命中目标并锁定到本次手势结束，遵守 CSS <c>touch-action</c>，
    /// 直接冒泡派发到 <c>OnPinch</c> / <c>OnRotate</c> / <c>OnSwipe</c> / <c>OnSmartMagnify</c>（无需手动挂载识别器）。
    /// </summary>
    public void DispatchPlatformGesture(in RawGestureEvent raw) =>
        DispatchPlatformGesture(raw, hit: null, useHitTester: true);

    /// <summary>带显式命中目标的平台原生手势派发（供无命中测试器的单元测试使用）。</summary>
    public void DispatchPlatformGesture(in RawGestureEvent raw, Element? hit) =>
        DispatchPlatformGesture(raw, hit, useHitTester: false);

    void DispatchPlatformGesture(in RawGestureEvent raw, Element? hit, bool useHitTester)
    {
        _root.BeginDispatch();
        try
        {
            switch (raw.Kind)
            {
                case RawGestureKind.Pinch:
                    DispatchPlatformPinch(raw, hit, useHitTester);
                    break;
                case RawGestureKind.Rotate:
                    DispatchPlatformRotate(raw, hit, useHitTester);
                    break;
                case RawGestureKind.Swipe:
                    DispatchPlatformSwipe(raw, hit, useHitTester);
                    break;
                case RawGestureKind.SmartMagnify:
                    DispatchPlatformSmartMagnify(raw, hit, useHitTester);
                    break;
            }
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    Element? ResolveGestureTarget(ref Element? latched, RawGesturePhase phase, Point position, Element? hit, bool useHitTester)
    {
        if (phase == RawGesturePhase.Began || latched is null)
        {
            latched = ResolveHit(position, hit, useHitTester);
        }
        if (latched is not { IsAttached: true } target || !ReferenceEquals(target.Root, _root))
        {
            latched = null;
            return null;
        }
        return target;
    }

    Element? ResolveHit(Point position, Element? hit, bool useHitTester)
    {
        var target = useHitTester ? HitTester?.HitTest(position) : hit;
        if (target is null && _root.RootElement is { IsAttached: true } root) target = root;
        return target;
    }

    static bool AllowsPlatformGesture(Element target, RawGestureKind kind)
    {
        var action = target.ComputedStyle?.TouchAction ?? CssTouchAction.Auto;
        return kind switch
        {
            RawGestureKind.Swipe => (action & CssTouchAction.None) == 0,
            _ => GestureRecognizer.AllowsTwoPointerTouchAction(action),
        };
    }

    static GesturePhase MapGesturePhase(RawGesturePhase phase) => phase switch
    {
        RawGesturePhase.Began => GesturePhase.Started,
        RawGesturePhase.Ended => GesturePhase.Ended,
        RawGesturePhase.Cancelled => GesturePhase.Cancelled,
        _ => GesturePhase.Changed,
    };

    void DispatchPlatformPinch(in RawGestureEvent raw, Element? hit, bool useHitTester)
    {
        var target = ResolveGestureTarget(ref _pinchGestureTarget, raw.Phase, raw.Position, hit, useHitTester);
        bool terminal = raw.Phase is RawGesturePhase.Ended or RawGesturePhase.Cancelled;
        try
        {
            if (target is null || !AllowsPlatformGesture(target, RawGestureKind.Pinch)) return;
            var e = new PinchEvent
            {
                Scale = raw.Scale,
                DeltaScale = raw.DeltaScale,
                Focus = raw.Position,
                Phase = MapGesturePhase(raw.Phase),
                PointerType = PointerType.Touch,
                Source = GestureSource.Trackpad,
                Modifiers = raw.Modifiers,
                Timestamp = raw.Timestamp,
            };
            Dispatch(target, e, EventKind.Pinch, null);
        }
        finally
        {
            if (terminal) _pinchGestureTarget = null;
        }
    }

    void DispatchPlatformRotate(in RawGestureEvent raw, Element? hit, bool useHitTester)
    {
        var target = ResolveGestureTarget(ref _rotateGestureTarget, raw.Phase, raw.Position, hit, useHitTester);
        bool terminal = raw.Phase is RawGesturePhase.Ended or RawGesturePhase.Cancelled;
        try
        {
            if (target is null || !AllowsPlatformGesture(target, RawGestureKind.Rotate)) return;
            var e = new RotateEvent
            {
                AngleDegrees = raw.RotationDegrees,
                DeltaDegrees = raw.DeltaRotationDegrees,
                Focus = raw.Position,
                Phase = MapGesturePhase(raw.Phase),
                PointerType = PointerType.Touch,
                Source = GestureSource.Trackpad,
                Modifiers = raw.Modifiers,
                Timestamp = raw.Timestamp,
            };
            Dispatch(target, e, EventKind.Rotate, null);
        }
        finally
        {
            if (terminal) _rotateGestureTarget = null;
        }
    }

    void DispatchPlatformSwipe(in RawGestureEvent raw, Element? hit, bool useHitTester)
    {
        // 离散轻扫（如 macOS swipeWithEvent:）：直接按平台给的方向派发一次 SwipeEvent
        if (raw.Phase == RawGesturePhase.None)
        {
            var target = ResolveHit(raw.Position, hit, useHitTester);
            if (target is null || !AllowsPlatformGesture(target, RawGestureKind.Swipe)) return;
            if (raw.DeltaX == 0f && raw.DeltaY == 0f) return;
            var dist = new Point(raw.DeltaX, raw.DeltaY);
            var e = new SwipeEvent
            {
                Direction = DirectionOf(dist),
                Distance = dist,
                Velocity = default,
                Position = raw.Position,
                PointerType = PointerType.Touch,
                Source = GestureSource.Trackpad,
                FingerCount = raw.FingerCount,
                Timestamp = raw.Timestamp,
            };
            Dispatch(target, e, EventKind.Swipe, null);
            return;
        }

        // 连续轻扫（如 Wayland zwp_pointer_gesture_swipe_v1）：在 Began/Changed 阶段累积位移，Ended 时按主导轴派发
        if (raw.Phase == RawGesturePhase.Began)
        {
            _swipeGestureTarget = ResolveHit(raw.Position, hit, useHitTester);
            _swipeAccumX = raw.DeltaX;
            _swipeAccumY = raw.DeltaY;
            _swipeStartTime = raw.Timestamp;
            _swipeFingers = raw.FingerCount;
            return;
        }
        if (raw.Phase == RawGesturePhase.Changed)
        {
            if (_swipeGestureTarget is null) _swipeGestureTarget = ResolveHit(raw.Position, hit, useHitTester);
            _swipeAccumX += raw.DeltaX;
            _swipeAccumY += raw.DeltaY;
            if (raw.FingerCount != 0) _swipeFingers = raw.FingerCount;
            return;
        }
        if (raw.Phase == RawGesturePhase.Cancelled)
        {
            ResetPlatformSwipe();
            return;
        }
        // RawGesturePhase.Ended
        var endedTarget = _swipeGestureTarget;
        float totalX = _swipeAccumX + raw.DeltaX;
        float totalY = _swipeAccumY + raw.DeltaY;
        double seconds = Math.Max(0.001, (raw.Timestamp - _swipeStartTime).TotalSeconds);
        byte fingers = raw.FingerCount != 0 ? raw.FingerCount : _swipeFingers;
        ResetPlatformSwipe();
        if (endedTarget is not { IsAttached: true } || !ReferenceEquals(endedTarget.Root, _root)) return;
        if (!AllowsPlatformGesture(endedTarget, RawGestureKind.Swipe)) return;
        const float minTrackpadSwipeDistance = 24f;
        if (totalX * totalX + totalY * totalY < minTrackpadSwipeDistance * minTrackpadSwipeDistance) return;
        var total = new Point(totalX, totalY);
        var swipe = new SwipeEvent
        {
            Direction = DirectionOf(total),
            Distance = total,
            Velocity = new Point((float)(totalX / seconds), (float)(totalY / seconds)),
            Position = raw.Position,
            PointerType = PointerType.Touch,
            Source = GestureSource.Trackpad,
            FingerCount = fingers,
            Timestamp = raw.Timestamp,
        };
        Dispatch(endedTarget, swipe, EventKind.Swipe, null);
    }

    void ResetPlatformSwipe()
    {
        _swipeGestureTarget = null;
        _swipeAccumX = 0f;
        _swipeAccumY = 0f;
        _swipeStartTime = TimeSpan.Zero;
        _swipeFingers = 0;
    }

    void DispatchPlatformSmartMagnify(in RawGestureEvent raw, Element? hit, bool useHitTester)
    {
        var target = ResolveHit(raw.Position, hit, useHitTester);
        if (target is null || !AllowsPlatformGesture(target, RawGestureKind.SmartMagnify)) return;
        var e = new SmartMagnifyEvent
        {
            Focus = raw.Position,
            Source = GestureSource.Trackpad,
            Modifiers = raw.Modifiers,
            Timestamp = raw.Timestamp,
        };
        Dispatch(target, e, EventKind.SmartMagnify, null);
    }

    static SwipeDirection DirectionOf(Point distance)
    {
        if (Math.Abs(distance.X) >= Math.Abs(distance.Y))
            return distance.X >= 0 ? SwipeDirection.Right : SwipeDirection.Left;
        return distance.Y >= 0 ? SwipeDirection.Down : SwipeDirection.Up;
    }

    /// <summary>两个元素最近的公共祖先（含自身）；任一为 null 或不在同一棵树时为 null。</summary>
    public static Element? CommonAncestor(Element? a, Element? b)
    {
        if (a is null || b is null) return null;
        int da = Depth(a), db = Depth(b);
        while (da > db) { a = a!.Parent; da--; }
        while (db > da) { b = b!.Parent; db--; }
        while (!ReferenceEquals(a, b))
        {
            a = a!.Parent;
            b = b!.Parent;
        }
        return a;
    }

    static int Depth(Element e)
    {
        int d = 0;
        for (var p = e.Parent; p is not null; p = p.Parent) d++;
        return d;
    }

    // ------------------------------------------------------------ 树变更

    internal void OnSubtreeRemoved(Element parent, Element removed)
    {
        if (_hover is not null && removed.IsInclusiveAncestorOf(_hover))
        {
            for (var e = _hover; e is not null; e = e.Parent) e.SetState(PseudoStates.Hover, false);
            _hover = parent; // 指针仍在父元素之上
        }
        if (_active is not null && removed.IsInclusiveAncestorOf(_active))
        {
            for (var e = _active; e is not null; e = e.Parent) e.SetState(PseudoStates.Active, false);
            _active = parent;
        }
        if (_spacePressed is not null && removed.IsInclusiveAncestorOf(_spacePressed)) _spacePressed = null;
        if (_pinchGestureTarget is not null && removed.IsInclusiveAncestorOf(_pinchGestureTarget)) _pinchGestureTarget = null;
        if (_rotateGestureTarget is not null && removed.IsInclusiveAncestorOf(_rotateGestureTarget)) _rotateGestureTarget = null;
        if (_swipeGestureTarget is not null && removed.IsInclusiveAncestorOf(_swipeGestureTarget)) ResetPlatformSwipe();
        if (_dragSession is { } dragSession && removed.IsInclusiveAncestorOf(dragSession.Source)) CancelInProcessDrag();
        if (_pendingDrag is { } pendingDrag && removed.IsInclusiveAncestorOf(pendingDrag.Source)) _pendingDrag = null;
        _root.DragDrop.OnSubtreeRemoved(removed);
        RemoveWithin(_captures, removed);
        RemoveWithin(_pressTargets, removed);
        OnTextSubtreeRemoved(removed);
        _root.Selection.OnSubtreeRemoved(removed);
    }

    static void RemoveWithin(Dictionary<long, Element> map, Element removed)
    {
        if (map.Count == 0) return;
        List<long>? keys = null;
        foreach (var kv in map)
            if (removed.IsInclusiveAncestorOf(kv.Value)) (keys ??= new List<long>()).Add(kv.Key);
        if (keys is null) return;
        foreach (var k in keys) map.Remove(k);
    }
}

/// <summary>活动指针快照（DevTools 叠加层的触摸点叠加使用）：指针 id、客户区逻辑像素位置与设备类型。</summary>
internal readonly struct ActivePointerInfo
{
    public ActivePointerInfo(long pointerId, Point position, PointerType type)
    {
        PointerId = pointerId;
        Position = position;
        Type = type;
    }

    /// <summary>平台指针 id（同一指针的 down / move / up 相同）。</summary>
    public long PointerId { get; }

    /// <summary>客户区坐标（逻辑像素）。</summary>
    public Point Position { get; }

    /// <summary>设备类型；鼠标也记录，但覆盖层不绘制。</summary>
    public PointerType Type { get; }
}

/// <summary>按键事件的逻辑键（W3C <c>KeyboardEvent.key</c>）：优先取平台给出的逻辑键，否则按旧式按键文本或 US 布局推断。</summary>
internal static class KeyNames
{
    public static string Get(in RawKeyEvent raw, string? text)
    {
        if (raw.LogicalKey is { } logical) return logical;
        if (!string.IsNullOrEmpty(text) && text!.Length <= 2 && !char.IsControl(text[0])) return text;
        return KeyValues.FromPhysicalKey(raw.Key, raw.Modifiers);
    }
}
