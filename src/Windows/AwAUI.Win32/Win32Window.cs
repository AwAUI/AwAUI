using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// HWND 顶层窗口。M0 采用软件呈现：框架渲染到 DIB section（BGRA、自上而下），WM_PAINT 中 BitBlt 到窗口。
/// GPU 呈现（D3D11 交换链）在 M2 加入，届时 <see cref="Surface"/> 额外提供对应能力。
/// 坐标约定：<see cref="ClientSize"/> 与指针位置为逻辑像素 = 物理像素 / (DPI / 96)。
/// </summary>
public sealed unsafe class Win32Window : WindowImpl, IWindowChrome
{
    /// <summary>Windows 桌面使用常驻的经典滚动条。</summary>
    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Classic;

    /// <summary>DirectManipulation 的低频变换增量需要帧间插值；触屏和触控板共用边缘平移回弹。</summary>
    public override bool SupportsTrackpadBounce => true;
    public override bool InterpolatePreciseWheel => true;
    public override bool HasTrackpadScrollContact => _directManipulation?.HasScrollContact == true;

    readonly Win32Platform _platform;
    readonly Win32Surface _surface;
    readonly uint _style;
    readonly uint _exStyle;
    readonly WindowDecorations _decorations;
    readonly bool _borderless;
    readonly bool _extendedClientArea;
    readonly bool _transparentBackground;
    readonly Win32LcdText? _lcdText;
    LcdPixelGeometry _lcdPixelGeometry;
    WindowBackdrop _backdrop;
    WindowCornerPreference _cornerPreference;
    WindowTheme _theme;
    Color? _borderColor;
    Color? _titleBarColor;
    Color? _titleBarTextColor;
    bool _resizable;
    volatile bool _excludeFromCapture;
    bool _pendingDisplayAffinityGeometryNudge;
    bool _displayAffinityNudgePosted;
    bool _inDisplayAffinityNudge;
    int _nudgeTargetWidth;
    int _nudgeTargetHeight;
    bool _inBorderlessResize;
    int _lastCornerPreference = -1;
    int _lastDarkMode = -1;
    bool _dwmFrameExtended;
    bool _hasAppliedBackdrop;
    bool _hasAppliedCornerPreference;
    bool _hasAppliedBorderColor;
    bool _hasAppliedTitleBarColor;
    bool _hasAppliedTitleBarTextColor;
    bool _ncTracking;
    readonly WindowState _initialState;
    readonly bool _topmost;
    readonly bool _canActivate;
    readonly bool _showActivated;
    double? _minWidth;
    double? _minHeight;
    double? _maxWidth;
    double? _maxHeight;

    IntPtr _hwnd;
    uint _dpi = USER_DEFAULT_SCREEN_DPI;
    // SetInitialBounds 期间屏蔽 WM_DPICHANGED 对系统建议矩形的应用，避免已按目标显示器缩放的尺寸被二次缩放（#320）。
    bool _applyingInitialBounds;
    uint _initialBoundsDpiFromMessage;
    // 交互式缩放模态循环标记：只有用户在 WM_ENTERSIZEMOVE/EXITSIZEMOVE 之间拖动边框产生的 SIZE_RESTORED
    // 才视为「用户手动调整」（SizeToContent 解除跟随）；程序性 SetWindowPos 与最大化/还原不在此循环内。
    bool _inSizeMove;
    bool _userResizeReported;

    PixelSize _clientPx;
    Size _lastSize;
    double _lastScale;
    bool _inPaint;
    bool _inSizeMessage;
    bool _framePending;
    bool _frameScheduled;
    bool _frameTimerArmed;
    bool _selfFrameInvalidate;
    int _reentrantPaintLogCount;
    string? _pendingTitle;
    bool _titleUpdatePosted;
    long _lastPaintTimestamp;
    long _nextFrameDueTicks;
    long _lastFrameDueTicks;
    long _frameIntervalTicks;
    IntPtr _lastRefreshRateMonitor;
    static readonly UIntPtr FrameTimerId = new(0x4157);

    /// <summary>当前是否正在执行 WM_PAINT 帧回调（用于推迟可能触发 COM/TSF/UIA 重入的原生存取）。</summary>
    internal bool IsInPaint => _inPaint;
    internal bool IsClosed => _closed;
    internal long NextFrameDueTicks => _nextFrameDueTicks;
    internal bool CanPumpScheduledFrame =>
        _frameScheduled && !_closed && !_inPaint && _visible && _hwnd != IntPtr.Zero && User32.IsIconic(_hwnd) == 0;
    internal bool IsFrameDue(long nowTicks) =>
        _frameScheduled && _nextFrameDueTicks <= nowTicks && CanPumpScheduledFrame;
    bool _closed;
    bool _shown;
    bool _fullScreen;
    uint _savedStyle;
    RECT _savedRect;
    IntPtr _windowIconBig;
    IntPtr _windowIconSmall;
    WindowState _lastReportedState = WindowState.Normal;
    Point _lastWindowPosition;
    bool _hasWindowPosition;
    bool _hasReportedActivation;
    bool _lastActivation;
    bool _tracking;
    PointerButtons _buttons;
    Point _lastPosition;
    /// <summary>WM_POINTER 触点仍在接触的 pointerId（多点触摸 / 笔；隐式捕获由系统完成）。</summary>
    readonly HashSet<uint> _activePointerContacts = new();
    /// <summary>最近一次收到 WM_POINTER 触摸 / 笔消息的时间戳（Stopwatch ticks）；仅在短窗口内抑制系统合成鼠标消息，避免远程桌面/虚拟屏永久屏蔽鼠标。</summary>
    long _lastNonMousePointerTicks;
    static readonly long SyntheticMouseSuppressWindowTicks = System.Diagnostics.Stopwatch.Frequency / 2;
    Utf16Assembler _chars;
    /// <summary>刚由输入法提交结果串：仅抑制随后重复投递的同一结果串 WM_CHAR，不误伤触发提交的 ASCII 字符（#246）。</summary>
    ImeCharFilter _imeCharFilter;
    Win32TextInput? _textInput;
    IntPtr _cursor;
    Win32AccessibilityBridge? _accessibility;
    readonly IntPtr _ownerHandle;
    readonly Win32Window? _ownerWindow;
    readonly bool _isModal;
    bool _ownerDisabled;
    int _modalBlockCount;
    Win32DropTarget? _dropTarget;
    Win32DragSource? _dragSource;
    Win32NativeMenuBar? _menuBar;
    Win32NativeViewHostManager? _nativeViewHost;
    Win32CompositionHost? _compositionHost;
    bool _compositionHostAttempted;
    bool _compositionViewsEverAttached;
    bool _compositionBackgroundActive;

    internal Win32Window(Win32Platform platform, WindowOptions options)
    {
        _platform = platform;
        _surface = new Win32Surface(this);
        _initialState = options.State;
        _topmost = options.Topmost;
        _canActivate = options.CanActivate;
        _showActivated = options.ShowActivated && options.CanActivate;
        _minWidth = options.MinWidth;
        _minHeight = options.MinHeight;
        _maxWidth = options.MaxWidth;
        _maxHeight = options.MaxHeight;
        // 无边框（None）：WS_POPUP 没有非客户区，客户区铺满整个窗口；WS_EX_APPWINDOW 让它在任务栏出现。
        // 扩展客户区（ExtendClientArea）：保留 WS_OVERLAPPEDWINDOW 原生帧能力，配合 WM_NCCALCSIZE / WM_NCHITTEST 实现自绘标题栏与 Win11 Snap Layouts。
        // 开启 WS_CLIPCHILDREN 防止自绘 GDI / D3D11 刷新覆盖原生子窗口（design/31 §4.1）。
        _decorations = options.Decorations;
        bool borderless = options.Decorations == WindowDecorations.None;
        _borderless = borderless;
        _extendedClientArea = options.Decorations == WindowDecorations.ExtendClientArea;
        _transparentBackground = options.TransparentBackground;
        if (options.TextAntialiasing == TextAntialiasingMode.Auto) _lcdText = new Win32LcdText();
        _backdrop = WindowBackdrop.None;
        _cornerPreference = WindowCornerPreference.Default;
        _theme = WindowTheme.System;
        _resizable = options.Resizable;
        _style = Win32WindowChromeLogic.ComputeWindowStyle(options.Decorations, options.Resizable);
        uint exStyle = borderless ? WS_EX_APPWINDOW : 0;
        if (!options.ShowInTaskbar)
        {
            // 工具窗口不出现在任务栏；去掉 WS_EX_APPWINDOW 以免两者抵消。
            exStyle &= ~WS_EX_APPWINDOW;
            exStyle |= WS_EX_TOOLWINDOW;
        }
        if (options.Topmost) exStyle |= WS_EX_TOPMOST;
        if (!_canActivate) exStyle |= WS_EX_NOACTIVATE;
        _exStyle = exStyle;
        _cursor = LoadCursor(CursorShape.Arrow);

        // 所有者窗口（design/04「所有者与模态」）：hWndParent 让系统维持「总在所有者之上、随其最小化」。
        // 只接受同一后端创建的窗口；其他类型的 Owner 被忽略（窗口成为顶层窗口）。
        if (options.Owner is Win32Window owner && owner.Handle != IntPtr.Zero)
        {
            _ownerHandle = owner.Handle;
            _ownerWindow = owner;
        }
        _isModal = options.IsModal && _ownerHandle != IntPtr.Zero;
        // 透明背景与 Mica/Acrylic 材质经 DWM（DwmExtendFrameIntoClientArea + DWMWA_SYSTEMBACKDROP_TYPE）
        // 与 D3D11 DirectComposition 合成交换链（RequiresCompositionSwapChain）协同呈现；软件回退保持不透明。

        IntPtr hwnd;
        platform.BeginCreate(this);
        try
        {
            fixed (char* title = options.Title ?? "")
                hwnd = User32.CreateWindowExW(_exStyle, (char*)platform.WindowClass, title, _style,
                    CW_USEDEFAULT, CW_USEDEFAULT, CW_USEDEFAULT, CW_USEDEFAULT, _ownerHandle, IntPtr.Zero, platform.Instance, IntPtr.Zero);
        }
        finally
        {
            platform.EndCreate();
        }
        if (hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowExW failed, error {Marshal.GetLastWin32Error()}.");
        _hwnd = hwnd;
        // 尽早读取窗口所在显示器的 DPI，使后续 SWP_FRAMECHANGED 触发的 WM_NCCALCSIZE 不会读到默认 96 DPI（#229）
        _dpi = Win32Platform.GetWindowDpi(hwnd);
        if (options.CornerPreference != WindowCornerPreference.Default && IsWindows11)
        {
            _cornerPreference = options.CornerPreference;
            if (!ApplyCornerPreference(_initialState))
                _cornerPreference = WindowCornerPreference.Default;
        }
        else
        {
            _ = ApplyCornerPreference(_initialState);
        }
        if (options.Theme != WindowTheme.System && SupportsImmersiveDarkMode)
        {
            _theme = options.Theme;
            if (!ApplyDwmDarkMode())
                _theme = WindowTheme.System;
        }
        else
        {
            _ = ApplyDwmDarkMode();
        }
        if (options.BorderColor is { } borderColor)
            _ = ApplyBorderColorCore(borderColor);
        if (options.TitleBarColor is { } titleBarColor)
            _ = ApplyTitleBarColorCore(titleBarColor);
        if (options.TitleBarTextColor is { } titleBarTextColor)
            _ = ApplyTitleBarTextColorCore(titleBarTextColor);
        if (options.ExcludeFromCapture && SupportsExcludeFromCapture)
            _ = ApplyExcludeFromCaptureCore(true, notifyPresentationReset: false);
        if (options.Backdrop != WindowBackdrop.None)
            _ = ApplyBackdropCore(options.Backdrop);
        else
            ApplyDwmFrameMargins();
        if (_extendedClientArea)
        {
            User32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        // 拖放目标注册推迟到首帧绘制之后，避免启动路径加载 ole32/combase 与 RegisterDragDrop COM 初始化。

        // 窗口创建后按目标显示器的 DPI 把逻辑客户区尺寸换算为窗口尺寸，并按要求放置；放置后若跨屏则刷新 DPI（#229、#320）
        _dpi = Win32Platform.GetWindowDpi(hwnd);
        SetInitialBounds(options);
        UpdateClientSize();
        _lastSize = ClientSize;
        _lastScale = RenderScale;
        _lastWindowPosition = Position;
        _hasWindowPosition = true;

        if (_topmost) SetTopmost(true);
        if (options.Icon is { } icon) ApplyIcon(icon);
        RefreshLcdText();
    }

    public override NativeSurface Surface => _surface;

    public override Size ClientSize
    {
        get
        {
            double scale = RenderScale;
            return new Size((float)(_clientPx.Width / scale), (float)(_clientPx.Height / scale));
        }
    }

    /// <summary>
    /// 程序性设置客户区尺寸（SizeToContent 等）：把逻辑客户区换算为含边框的窗口矩形后调整。
    /// 结果尺寸经 WM_SIZE → OnResized 上报（DPI 取整后可能与请求略有差异）。
    /// </summary>
    public override void SetClientSize(Size size)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        double scale = RenderScale;
        var r = new RECT(0, 0, ToPhysical(size.Width, scale), ToPhysical(size.Height, scale));
        AdjustWindowRectForDecorations(&r, (uint)Math.Max(96, Math.Round(scale * USER_DEFAULT_SCREEN_DPI)));
        User32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, r.Width, r.Height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        UpdateClientSize();
        CheckResize();
    }

    void AdjustWindowRectForDecorations(RECT* rect, uint dpi)
    {
        if (_decorations == WindowDecorations.System)
        {
            Win32Platform.AdjustWindowRect(rect, _style, _exStyle, dpi);
            return;
        }
        if (_extendedClientArea && !_fullScreen)
        {
            int originalTop = rect->Top;
            Win32Platform.AdjustWindowRect(rect, _style, _exStyle, dpi);
            int topInset = Win32WindowChromeLogic.ComputeNormalTopBorderInset(IsWindows11);
            var (l, t, r, b) = Win32WindowChromeLogic.AdjustExtendedWindowRect(
                originalTop, rect->Left, rect->Right, rect->Bottom, topInset);
            *rect = new RECT(l, t, r, b);
        }
    }

    public override double RenderScale => _dpi / (double)USER_DEFAULT_SCREEN_DPI;

    // ---------------------------------------------------------------- 几何、状态与激活（design/04）

    /// <summary>窗口左上角的屏幕逻辑坐标（含边框）。</summary>
    public override Point Position
    {
        get
        {
            if (_closed || _hwnd == IntPtr.Zero) return default;
            // 最小化时 GetWindowRect 返回 (-32000, -32000)：改为报告进入最小化前的最后一个位置。
            if (_hasWindowPosition && User32.IsIconic(_hwnd) != 0) return _lastWindowPosition;
            RECT r;
            if (User32.GetWindowRect(_hwnd, &r) == 0) return default;
            double scale = RenderScale;
            return new Point((float)(r.Left / scale), (float)(r.Top / scale));
        }
    }

    public override void SetPosition(Point position)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => SetPosition(position)); return; }
        double scale = RenderScale;
        User32.SetWindowPos(_hwnd, IntPtr.Zero, ToPhysical(position.X, scale), ToPhysical(position.Y, scale), 0, 0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public override AwAUI.Platform.WindowState WindowState
    {
        get
        {
            if (_closed || _hwnd == IntPtr.Zero) return AwAUI.Platform.WindowState.Normal;
            if (_fullScreen) return AwAUI.Platform.WindowState.FullScreen;
            if (User32.IsIconic(_hwnd) != 0) return AwAUI.Platform.WindowState.Minimized;
            if (User32.IsZoomed(_hwnd) != 0) return AwAUI.Platform.WindowState.Maximized;
            return AwAUI.Platform.WindowState.Normal;
        }
    }

    public override void SetWindowState(AwAUI.Platform.WindowState state)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => SetWindowState(state)); return; }
        if (state != AwAUI.Platform.WindowState.FullScreen && _fullScreen) ExitFullScreen();
        switch (state)
        {
            case AwAUI.Platform.WindowState.FullScreen:
                EnterFullScreen();
                break;
            case AwAUI.Platform.WindowState.Minimized:
                User32.ShowWindow(_hwnd, SW_MINIMIZE);
                break;
            case AwAUI.Platform.WindowState.Maximized:
                User32.ShowWindow(_hwnd, SW_MAXIMIZE);
                break;
            default:
                User32.ShowWindow(_hwnd, SW_RESTORE);
                break;
        }
        RaiseStateChangedIfNeeded();
        if (WindowState != AwAUI.Platform.WindowState.Minimized) RaisePositionChangedIfNeeded();
    }

    public override bool Topmost
    {
        get
        {
            if (_closed || _hwnd == IntPtr.Zero) return false;
            uint ex = (uint)(ulong)GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
            return (ex & WS_EX_TOPMOST) != 0;
        }
        set
        {
            if (_closed || _hwnd == IntPtr.Zero) return;
            if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => Topmost = value); return; }
            SetTopmost(value);
        }
    }

    public override bool ExcludeFromCapture => _excludeFromCapture;

    public override bool SetExcludeFromCapture(bool exclude)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!SupportsExcludeFromCapture)
            return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetExcludeFromCapture(exclude));
            return true;
        }
        if (_excludeFromCapture == exclude) return true;
        return ApplyExcludeFromCaptureCore(exclude, notifyPresentationReset: true);
    }

    bool ApplyExcludeFromCaptureCore(bool exclude, bool notifyPresentationReset)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        uint affinity = Win32WindowChromeLogic.ResolveDisplayAffinity(exclude);
        if (User32.SetWindowDisplayAffinity(_hwnd, affinity) == 0)
            return false;
        _excludeFromCapture = exclude;
        if (notifyPresentationReset)
        {
            // #296 / #315：Windows 10 上窗口已有 HWND Flip-Model 交换链时，SetWindowDisplayAffinity 会使 DWM
            // 将内容原点错位到窗口外框原点（偏移标题栏与边框厚度），仅重建交换链不足以恢复，必须使客户区尺寸
            // 实际变化一次并还原以促使 DWM 重算客户区原点；隐藏/最小化/重入/拖拽期间推迟到恢复可见后执行。
            switch (ResolveCurrentDisplayAffinityNudgeAction())
            {
                case Win32DisplayAffinityNudgeAction.NudgeNow:
                    _pendingDisplayAffinityGeometryNudge = false;
                    if (!NudgeClientGeometryForDisplayAffinity())
                        _pendingDisplayAffinityGeometryNudge = true;
                    break;
                case Win32DisplayAffinityNudgeAction.PostNow:
                    _pendingDisplayAffinityGeometryNudge = true;
                    SchedulePendingDisplayAffinityNudge();
                    break;
                case Win32DisplayAffinityNudgeAction.DeferUntilVisible:
                    _pendingDisplayAffinityGeometryNudge = true;
                    break;
            }
            TriggerPresentationReset();
        }
        return true;
    }

    void TriggerPresentationReset()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        _surface.RequestPresentationReset();
        (Events as IWindowLifecycleEvents)?.OnPresentationInvalidated();
        InvalidateForFrame();
    }

    Win32DisplayAffinityNudgeAction ResolveCurrentDisplayAffinityNudgeAction() =>
        Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
            isClosed: _closed,
            hasHandle: _hwnd != IntPtr.Zero,
            isVisible: _visible,
            isWindowVisible: _hwnd != IntPtr.Zero && User32.IsWindowVisible(_hwnd) != 0,
            isMinimized: _hwnd != IntPtr.Zero && User32.IsIconic(_hwnd) != 0,
            hasNonEmptyClientArea: !_clientPx.IsEmpty,
            isInPaint: _inPaint,
            isInSizeMessage: _inSizeMessage,
            isInInteractiveResize: _inSizeMove || _inBorderlessResize);

    void SchedulePendingDisplayAffinityNudge()
    {
        if (!_pendingDisplayAffinityGeometryNudge || _displayAffinityNudgePosted || _closed || _hwnd == IntPtr.Zero)
            return;
        _displayAffinityNudgePosted = true;
        _platform.Dispatcher.Post(FlushPendingDisplayAffinityNudge);
    }

    void FlushPendingDisplayAffinityNudge()
    {
        _displayAffinityNudgePosted = false;
        if (!_pendingDisplayAffinityGeometryNudge) return;
        switch (ResolveCurrentDisplayAffinityNudgeAction())
        {
            case Win32DisplayAffinityNudgeAction.None:
                _pendingDisplayAffinityGeometryNudge = false;
                break;
            case Win32DisplayAffinityNudgeAction.NudgeNow:
                _pendingDisplayAffinityGeometryNudge = false;
                if (NudgeClientGeometryForDisplayAffinity())
                    TriggerPresentationReset();
                else
                    _pendingDisplayAffinityGeometryNudge = true;
                break;
            case Win32DisplayAffinityNudgeAction.PostNow:
                SchedulePendingDisplayAffinityNudge();
                break;
            case Win32DisplayAffinityNudgeAction.DeferUntilVisible:
                break;
        }
    }

    /// <summary>
    /// 已成功引起客户区物理尺寸短暂变化的显示亲和性轻推次数（供 Win32 冒烟测试校验最大化窗口轻推未被系统忽略，#346）。
    /// </summary>
    internal long DisplayAffinityGeometryNudgeCount { get; private set; }

    /// <summary>
    /// 同步微调一次客户区尺寸并立即还原，使 Windows DWM 重新同步窗口客户区原点（#315 / #346）。
    /// 期间屏蔽中间态的 <c>WM_SIZE</c> / <c>WM_MOVE</c> / <c>WM_DPICHANGED</c> 并在 <c>WM_GETMINMAXINFO</c> 放行目标尺寸，
    /// 避免向应用层派发伪造尺寸事件或被固定尺寸/最小尺寸约束挡住。
    /// 返回 <c>true</c> 表示客户区尺寸确实在轻推期间发生了变化；返回 <c>false</c> 表示窗口尚未就绪或系统忽略了本次尺寸调整，需延后重试。
    /// </summary>
    bool NudgeClientGeometryForDisplayAffinity()
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!_visible || User32.IsWindowVisible(_hwnd) == 0 || User32.IsIconic(_hwnd) != 0) return false;

        RECT winRect, clientRect;
        if (User32.GetWindowRect(_hwnd, &winRect) == 0 || User32.GetClientRect(_hwnd, &clientRect) == 0)
            return false;

        int origW = winRect.Width, origH = winRect.Height;
        int origClientW = clientRect.Width, origClientH = clientRect.Height;
        if (origW <= 0 || origH <= 0 || origClientW <= 0 || origClientH <= 0)
            return false;

        var clientBottomRight = new POINT { X = clientRect.Right, Y = clientRect.Bottom };
        int rightInset, bottomInset;
        if (User32.ClientToScreen(_hwnd, &clientBottomRight) != 0)
        {
            rightInset = Math.Max(0, winRect.Right - clientBottomRight.X);
            bottomInset = Math.Max(0, winRect.Bottom - clientBottomRight.Y);
        }
        else
        {
            rightInset = GetResizeFrameX();
            bottomInset = GetResizeFrameY();
        }

        bool isMaximized = User32.IsZoomed(_hwnd) != 0;
        int workW = 0, workH = 0;
        if (isMaximized)
        {
            var monitor = User32.MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
            if (monitor != IntPtr.Zero && User32.GetMonitorInfoW(monitor, &mi) != 0)
            {
                workW = mi.rcWork.Width;
                workH = mi.rcWork.Height;
            }
        }

        var (hasPrimary, primaryW, primaryH, hasFallback, fallbackW, fallbackH) =
            Win32WindowChromeLogic.ComputeDisplayAffinityNudgeCandidates(
                origW, origH, origClientW, origClientH, rightInset, bottomInset, isMaximized, workW, workH);
        if (!hasPrimary) return false;

        const uint flags = SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        bool changed = false;
        _inDisplayAffinityNudge = true;
        try
        {
            changed = TryApplyDisplayAffinityNudgeSize(primaryW, primaryH, origClientW, origClientH, flags);
            if (!changed && hasFallback)
                changed = TryApplyDisplayAffinityNudgeSize(fallbackW, fallbackH, origClientW, origClientH, flags);
        }
        finally
        {
            if (!_closed && _hwnd != IntPtr.Zero)
            {
                _nudgeTargetWidth = origW;
                _nudgeTargetHeight = origH;
                User32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, origW, origH, flags);
            }
            _nudgeTargetWidth = 0;
            _nudgeTargetHeight = 0;
            _inDisplayAffinityNudge = false;
        }

        if (!_closed && _hwnd != IntPtr.Zero)
        {
            UpdateClientSize();
            CheckResize();
        }
        if (changed) DisplayAffinityGeometryNudgeCount++;
        return changed;
    }

    bool TryApplyDisplayAffinityNudgeSize(int width, int height, int origClientW, int origClientH, uint flags)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        _nudgeTargetWidth = width;
        _nudgeTargetHeight = height;
        if (User32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, width, height, flags) == 0)
            return false;
        if (_closed || _hwnd == IntPtr.Zero) return false;
        RECT afterClient;
        return User32.GetClientRect(_hwnd, &afterClient) != 0
            && (afterClient.Width != origClientW || afterClient.Height != origClientH);
    }

    public override bool IsActive => !_closed && _hwnd != IntPtr.Zero && User32.GetForegroundWindow() == _hwnd;

    public override void Activate()
    {
        if (_closed || _hwnd == IntPtr.Zero || !_canActivate) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(Activate); return; }
        if (User32.IsIconic(_hwnd) != 0) User32.ShowWindow(_hwnd, SW_RESTORE);
        User32.SetForegroundWindow(_hwnd);
    }

    public override Thickness SafeAreaInsets => Thickness.Zero;

    public override bool UsesClientSideDecorations => _decorations != WindowDecorations.System;

    public override WindowBackdrop Backdrop => _backdrop;

    public override bool SetBackdrop(WindowBackdrop backdrop)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            if (backdrop != WindowBackdrop.None
                && Win32WindowChromeLogic.ResolveBackdropMechanism(backdrop, SupportsSystemBackdropType, SupportsLegacyMica) == Win32BackdropMechanism.Unsupported)
                return false;
            _platform.Dispatcher.Post(() => SetBackdrop(backdrop));
            return true;
        }
        if (_backdrop == backdrop) return true;
        if (!ApplyBackdropCore(backdrop)) return false;
        RefreshLcdText(refreshSettings: true);
        RequestFrame();
        return true;
    }

    public override WindowCornerPreference CornerPreference => _cornerPreference;

    public override bool SetCornerPreference(WindowCornerPreference preference)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!IsWindows11 && preference != WindowCornerPreference.Default) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetCornerPreference(preference));
            return true;
        }
        if (_cornerPreference == preference) return true;
        var previous = _cornerPreference;
        _cornerPreference = preference;
        if (!ApplyCornerPreference(WindowState))
        {
            _cornerPreference = previous;
            return false;
        }
        return true;
    }

    public override WindowTheme Theme => _theme;

    public override bool SetTheme(WindowTheme theme)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!SupportsImmersiveDarkMode && theme != WindowTheme.System) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetTheme(theme));
            return true;
        }
        if (_theme == theme) return true;
        var previous = _theme;
        _theme = theme;
        if (!ApplyDwmDarkMode(refreshFrame: true) && theme != WindowTheme.System)
        {
            _theme = previous;
            return false;
        }
        RequestFrame();
        return true;
    }

    public override Color? BorderColor => _borderColor;

    public override bool SetBorderColor(Color? color)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!IsWindows11 && color is not null) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetBorderColor(color));
            return true;
        }
        if (_borderColor == color) return true;
        return ApplyBorderColorCore(color);
    }

    public override Color? TitleBarColor => _titleBarColor;

    public override bool SetTitleBarColor(Color? color)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!IsWindows11 && color is not null) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetTitleBarColor(color));
            return true;
        }
        if (_titleBarColor == color) return true;
        return ApplyTitleBarColorCore(color);
    }

    public override Color? TitleBarTextColor => _titleBarTextColor;

    public override bool SetTitleBarTextColor(Color? color)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!IsWindows11 && color is not null) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetTitleBarTextColor(color));
            return true;
        }
        if (_titleBarTextColor == color) return true;
        return ApplyTitleBarTextColorCore(color);
    }

    void RefreshLcdText(bool refreshSettings = false)
    {
        if (_lcdText is null) return;
        var geometry = _transparentBackground || _backdrop != WindowBackdrop.None || _compositionBackgroundActive
            ? LcdPixelGeometry.Unknown : _lcdText.Query(_hwnd, refreshSettings);
        if (_lcdPixelGeometry == geometry) return;
        _lcdPixelGeometry = geometry;
        if (Events is not null) RequestFrame();
    }

    static bool IsWindows11 => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    static bool SupportsSystemBackdropType => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);
    static bool SupportsLegacyMica => IsWindows11 && !SupportsSystemBackdropType;
    static bool SupportsSystemBackdrop => IsWindows11;
    static bool SupportsImmersiveDarkMode => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362);
    static bool SupportsExcludeFromCapture => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
    static bool SupportsDirectComposition => OperatingSystem.IsWindowsVersionAtLeast(10, 0);

    public override bool ShowSystemMenu(Point? clientPosition = null)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => ShowSystemMenu(clientPosition));
            return true;
        }
        POINT pt;
        if (clientPosition is { } logical)
        {
            double scale = RenderScale;
            pt = new POINT { X = ToPhysical(logical.X, scale), Y = ToPhysical(logical.Y, scale) };
            User32.ClientToScreen(_hwnd, &pt);
        }
        else if (User32.GetCursorPos(&pt) == 0)
        {
            RECT wr;
            if (User32.GetWindowRect(_hwnd, &wr) == 0) return false;
            pt = new POINT { X = wr.Left, Y = wr.Top };
        }
        return ShowSystemMenuAtScreenPoint(pt.X, pt.Y);
    }

    void UpdateSystemMenuItems(IntPtr menu)
    {
        if (menu == IntPtr.Zero || _closed || _hwnd == IntPtr.Zero) return;
        var items = Win32WindowChromeLogic.ResolveSystemMenuItems(
            minimized: User32.IsIconic(_hwnd) != 0, maximized: User32.IsZoomed(_hwnd) != 0, _resizable);
        _ = User32.EnableMenuItem(menu, SC_RESTORE, MF_BYCOMMAND | (items.Restore ? MF_ENABLED : MF_GRAYED));
        _ = User32.EnableMenuItem(menu, SC_MOVE, MF_BYCOMMAND | (items.Move ? MF_ENABLED : MF_GRAYED));
        _ = User32.EnableMenuItem(menu, SC_SIZE, MF_BYCOMMAND | (items.Size ? MF_ENABLED : MF_GRAYED));
        _ = User32.EnableMenuItem(menu, SC_MINIMIZE, MF_BYCOMMAND | (items.Minimize ? MF_ENABLED : MF_GRAYED));
        _ = User32.EnableMenuItem(menu, SC_MAXIMIZE, MF_BYCOMMAND | (items.Maximize ? MF_ENABLED : MF_GRAYED));
        _ = User32.EnableMenuItem(menu, SC_CLOSE, MF_BYCOMMAND | MF_ENABLED);
    }

    bool ShowSystemMenuAtScreenPoint(int screenX, int screenY)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        IntPtr menu = GetWindowSystemMenu();
        if (menu == IntPtr.Zero) return false;

        UpdateSystemMenuItems(menu);
        _ = User32.SetForegroundWindow(_hwnd);
        int cmd = User32.TrackPopupMenu(menu, TPM_LEFTALIGN | TPM_RETURNCMD | TPM_RIGHTBUTTON, screenX, screenY, 0, _hwnd, null);
        _ = User32.PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        if (cmd != 0 && !_closed && _hwnd != IntPtr.Zero)
            _ = User32.PostMessageW(_hwnd, WM_SYSCOMMAND, new IntPtr(cmd), IntPtr.Zero);
        return true;
    }

    public override Screens Screens => _platform.Screens;
    public override StorageProvider StorageProvider => _platform.StorageProvider;
    public override Launcher Launcher => _platform.Launcher;
    public override NotificationService Notifications => _platform.Notifications;

    public override void Invalidate(in Rect rect)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        var copy = rect; // in 参数不能被 lambda 捕获
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => Invalidate(copy)); return; }
        if (_inPaint) { _framePending = true; return; }
        if (copy.IsEmpty || !copy.IsFinite)
        {
            _selfFrameInvalidate = false;
            User32.InvalidateRect(_hwnd, null, 0);
            return;
        }
        double scale = RenderScale;
        var rc = new RECT(
            ToPhysical(copy.Left, scale), ToPhysical(copy.Top, scale),
            ToPhysical(copy.Right, scale), ToPhysical(copy.Bottom, scale));
        _selfFrameInvalidate = false;
        User32.InvalidateRect(_hwnd, &rc, 0);
    }

    static int ToPhysical(double logical, double scale)
    {
        double value = Math.Round(logical * scale);
        if (double.IsNaN(value)) return 0;
        if (value > int.MaxValue / 2.0) return int.MaxValue / 2;
        if (value < int.MinValue / 2.0) return int.MinValue / 2;
        return (int)value;
    }

    void SetTopmost(bool topmost)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        User32.SetWindowPos(_hwnd, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    static IntPtr GetWindowLongPtr(IntPtr hwnd, int index) =>
        IntPtr.Size == 8 ? User32.GetWindowLongPtrW(hwnd, index) : new IntPtr(User32.GetWindowLongW(hwnd, index));

    static IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value) =>
        IntPtr.Size == 8 ? User32.SetWindowLongPtrW(hwnd, index, value) : new IntPtr(User32.SetWindowLongW(hwnd, index, value.ToInt32()));

    void EnterFullScreen()
    {
        if (_fullScreen || _closed) return;
        // 先还原：保存的是普通状态的矩形，退出全屏时回到这里，再由调用方的目标状态决定是否最大化。
        if (User32.IsIconic(_hwnd) != 0 || User32.IsZoomed(_hwnd) != 0) User32.ShowWindow(_hwnd, SW_RESTORE);
        RECT saved;
        if (User32.GetWindowRect(_hwnd, &saved) != 0) _savedRect = saved;
        _savedStyle = (uint)(ulong)GetWindowLongPtr(_hwnd, GWL_STYLE);
        uint style = (_savedStyle & ~(WS_OVERLAPPEDWINDOW)) | WS_POPUP;
        SetWindowLongPtr(_hwnd, GWL_STYLE, new IntPtr(style));

        var monitor = User32.MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        RECT bounds = _savedRect;
        if (monitor != IntPtr.Zero && User32.GetMonitorInfoW(monitor, &info) != 0) bounds = info.rcMonitor;

        _fullScreen = true;
        ApplyCornerPreference(AwAUI.Platform.WindowState.FullScreen);
        User32.SetWindowPos(_hwnd, HWND_TOP, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            SWP_FRAMECHANGED | SWP_NOACTIVATE);
        UpdateClientSize();
        CheckResize();
        RaiseStateChangedIfNeeded();
    }

    void ExitFullScreen()
    {
        if (!_fullScreen || _closed) return;
        _fullScreen = false;
        SetWindowLongPtr(_hwnd, GWL_STYLE, new IntPtr(_savedStyle));
        SyncCaptionButtonStyle(); // 全屏期间可能切换过背景材质
        ApplyCornerPreference(WindowState);
        User32.SetWindowPos(_hwnd, IntPtr.Zero, _savedRect.Left, _savedRect.Top, _savedRect.Width, _savedRect.Height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        UpdateClientSize();
        CheckResize();
        RaiseStateChangedIfNeeded();
    }

    // ---------------------------------------------------------------- 窗口图标

    /// <summary>把窗口图标位图按系统 DPI 指标分别转成大/小 HICON 并经 WM_SETICON 应用到窗口（窗口类已注册默认图标）。</summary>
    void ApplyIcon(Bitmap bitmap)
    {
        int bigW = Win32Platform.GetSystemMetricsForDpi(SM_CXICON, _dpi);
        int bigH = Win32Platform.GetSystemMetricsForDpi(SM_CYICON, _dpi);
        int smallW = Win32Platform.GetSystemMetricsForDpi(SM_CXSMICON, _dpi);
        int smallH = Win32Platform.GetSystemMetricsForDpi(SM_CYSMICON, _dpi);

        var bigIcon = CreateIcon(bitmap, bigW, bigH);
        var smallIcon = (smallW == bigW && smallH == bigH)
            ? bigIcon
            : CreateIcon(bitmap, smallW, smallH);

        if (bigIcon == IntPtr.Zero) bigIcon = smallIcon;
        if (smallIcon == IntPtr.Zero) smallIcon = bigIcon;
        if (bigIcon == IntPtr.Zero) return;

        var oldBig = _windowIconBig;
        var oldSmall = _windowIconSmall;
        _windowIconBig = bigIcon;
        _windowIconSmall = smallIcon;

        User32.SendMessageW(_hwnd, WM_SETICON, new IntPtr(ICON_BIG), bigIcon);
        User32.SendMessageW(_hwnd, WM_SETICON, new IntPtr(ICON_SMALL), smallIcon);

        DestroyIcons(oldBig, oldSmall);
    }

    static void DestroyIcons(IntPtr bigIcon, IntPtr smallIcon)
    {
        if (bigIcon != IntPtr.Zero) User32.DestroyIcon(bigIcon);
        if (smallIcon != IntPtr.Zero && smallIcon != bigIcon) User32.DestroyIcon(smallIcon);
    }

    /// <summary>
    /// Bitmap（预乘 RGBA）→ HICON：32 位自下而上的颜色 DIB（直通 BGRA）+ 1 位 AND 掩码（alpha == 0 处置位）。
    /// 失败时返回 <see cref="IntPtr.Zero"/>，由窗口保留默认图标。
    /// </summary>
    internal static IntPtr CreateIcon(Bitmap bitmap) => CreateIcon(bitmap, bitmap.Width, bitmap.Height);

    /// <summary>
    /// 把 Bitmap 缩放到指定图标像素尺寸后转为 HICON（<paramref name="targetWidth"/> / <paramref name="targetHeight"/> 非正数时保持原尺寸）。
    /// </summary>
    internal static unsafe IntPtr CreateIcon(Bitmap bitmap, int targetWidth, int targetHeight)
    {
        int srcWidth = bitmap.Width, srcHeight = bitmap.Height;
        long srcPixels = (long)srcWidth * srcHeight;
        if (srcWidth <= 0 || srcHeight <= 0 || srcPixels > Win32Dib.MaxPixels) return IntPtr.Zero;

        int width = targetWidth > 0 ? Math.Min(targetWidth, 256) : srcWidth;
        int height = targetHeight > 0 ? Math.Min(targetHeight, 256) : srcHeight;
        if ((long)width * height > Win32Dib.MaxPixels) return IntPtr.Zero;

        byte[] rgba;
        try { rgba = bitmap.ToRgbaUnpremultiplied(); }
        catch (Exception e) when (e is not OutOfMemoryException) { return IntPtr.Zero; }

        if (width != srcWidth || height != srcHeight)
            rgba = ResampleRgba(rgba, srcWidth, srcHeight, width, height);

        var info = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = width,
                biHeight = height, // 正数：自下而上，CreateDIBSection 的内存首行是最底行
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB,
                biSizeImage = (uint)(width * height * 4),
            },
        };
        void* colorBits;
        var color = Gdi32.CreateDIBSection(IntPtr.Zero, &info, DIB_RGB_COLORS, &colorBits, IntPtr.Zero, 0);
        if (color == IntPtr.Zero || colorBits == null) return IntPtr.Zero;

        int maskStride = ((width + 15) / 16) * 2;
        var maskBits = new byte[maskStride * height];
        byte* dst = (byte*)colorBits;
        for (int row = 0; row < height; row++)
        {
            int srcRow = (height - 1 - row) * width * 4;
            int maskRow = row * maskStride;
            for (int x = 0; x < width; x++)
            {
                int s = srcRow + x * 4;
                *dst++ = rgba[s + 2]; // B
                *dst++ = rgba[s + 1]; // G
                *dst++ = rgba[s];     // R
                *dst++ = rgba[s + 3]; // A
                if (rgba[s + 3] == 0) maskBits[maskRow + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            }
        }

        // 单色位图：1 位 = 透明（AND 掩码）。初值为 0（不透明），再写入透明位。
        var mask = Gdi32.CreateBitmap(width, height, 1, 1, null);
        if (mask == IntPtr.Zero)
        {
            Gdi32.DeleteObject(color);
            return IntPtr.Zero;
        }
        fixed (byte* mb = maskBits)
            Gdi32.SetBitmapBits(mask, (uint)maskBits.Length, mb);

        var iconInfo = new ICONINFO { fIcon = 1, hbmMask = mask, hbmColor = color };
        var icon = User32.CreateIconIndirect(&iconInfo);
        Gdi32.DeleteObject(mask);
        Gdi32.DeleteObject(color);
        return icon;
    }

    /// <summary>
    /// 把直通 RGBA 像素缩放到目标图标尺寸（缩小用面积平均、放大用双线性插值，并在预乘空间加权避免透明边缘黑边）。
    /// </summary>
    internal static byte[] ResampleRgba(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new byte[dstW * dstH * 4];
        bool downscale = srcW >= dstW && srcH >= dstH;
        for (int dy = 0; dy < dstH; dy++)
        {
            for (int dx = 0; dx < dstW; dx++)
            {
                float r, g, b, a;
                if (downscale)
                {
                    float x0 = dx * (float)srcW / dstW;
                    float x1 = (dx + 1) * (float)srcW / dstW;
                    float y0 = dy * (float)srcH / dstH;
                    float y1 = (dy + 1) * (float)srcH / dstH;
                    int ix0 = Math.Max(0, (int)MathF.Floor(x0));
                    int ix1 = Math.Min(srcW - 1, (int)MathF.Ceiling(x1) - 1);
                    int iy0 = Math.Max(0, (int)MathF.Floor(y0));
                    int iy1 = Math.Min(srcH - 1, (int)MathF.Ceiling(y1) - 1);
                    if (ix1 < ix0) ix1 = ix0;
                    if (iy1 < iy0) iy1 = iy0;

                    float sumR = 0, sumG = 0, sumB = 0, sumA = 0, sumW = 0;
                    for (int sy = iy0; sy <= iy1; sy++)
                    {
                        float wy = MathF.Min(sy + 1f, y1) - MathF.Max(sy, y0);
                        if (wy <= 0f) continue;
                        int row = sy * srcW * 4;
                        for (int sx = ix0; sx <= ix1; sx++)
                        {
                            float wx = MathF.Min(sx + 1f, x1) - MathF.Max(sx, x0);
                            if (wx <= 0f) continue;
                            float w = wx * wy;
                            int idx = row + sx * 4;
                            float pa = src[idx + 3] / 255f;
                            sumR += src[idx] * pa * w;
                            sumG += src[idx + 1] * pa * w;
                            sumB += src[idx + 2] * pa * w;
                            sumA += pa * w;
                            sumW += w;
                        }
                    }
                    if (sumW > 0f)
                    {
                        a = sumA / sumW;
                        if (a > 1e-5f)
                        {
                            r = sumR / sumA;
                            g = sumG / sumA;
                            b = sumB / sumA;
                        }
                        else r = g = b = 0f;
                    }
                    else r = g = b = a = 0f;
                }
                else
                {
                    float sx = (dx + 0.5f) * srcW / dstW - 0.5f;
                    float sy = (dy + 0.5f) * srcH / dstH - 0.5f;
                    int x0 = Math.Clamp((int)MathF.Floor(sx), 0, srcW - 1);
                    int y0 = Math.Clamp((int)MathF.Floor(sy), 0, srcH - 1);
                    int x1 = Math.Clamp(x0 + 1, 0, srcW - 1);
                    int y1 = Math.Clamp(y0 + 1, 0, srcH - 1);
                    float fx = Math.Clamp(sx - x0, 0f, 1f);
                    float fy = Math.Clamp(sy - y0, 0f, 1f);

                    float w00 = (1f - fx) * (1f - fy);
                    float w10 = fx * (1f - fy);
                    float w01 = (1f - fx) * fy;
                    float w11 = fx * fy;

                    int i00 = (y0 * srcW + x0) * 4;
                    int i10 = (y0 * srcW + x1) * 4;
                    int i01 = (y1 * srcW + x0) * 4;
                    int i11 = (y1 * srcW + x1) * 4;

                    float a00 = src[i00 + 3] / 255f, a10 = src[i10 + 3] / 255f;
                    float a01 = src[i01 + 3] / 255f, a11 = src[i11 + 3] / 255f;
                    a = a00 * w00 + a10 * w10 + a01 * w01 + a11 * w11;
                    if (a > 1e-5f)
                    {
                        r = (src[i00] * a00 * w00 + src[i10] * a10 * w10 + src[i01] * a01 * w01 + src[i11] * a11 * w11) / a;
                        g = (src[i00 + 1] * a00 * w00 + src[i10 + 1] * a10 * w10 + src[i01 + 1] * a01 * w01 + src[i11 + 1] * a11 * w11) / a;
                        b = (src[i00 + 2] * a00 * w00 + src[i10 + 2] * a10 * w10 + src[i01 + 2] * a01 * w01 + src[i11 + 2] * a11 * w11) / a;
                    }
                    else r = g = b = 0f;
                }

                int o = (dy * dstW + dx) * 4;
                dst[o] = (byte)Math.Clamp((int)MathF.Round(r), 0, 255);
                dst[o + 1] = (byte)Math.Clamp((int)MathF.Round(g), 0, 255);
                dst[o + 2] = (byte)Math.Clamp((int)MathF.Round(b), 0, 255);
                dst[o + 3] = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
            }
        }
        return dst;
    }

    public override T? GetFeature<T>() where T : class
    {
        var feature = base.GetFeature<T>();
        if (feature is not null) return feature;
        if (typeof(T) == typeof(NativeMenuBar))
        {
            var menuBar = MenuBar;
            if (menuBar is T menuFeature) return menuFeature;
        }
        if (typeof(T) == typeof(DragSource) && _platform.OleAvailable)
        {
            var dragSource = _dragSource ??= new Win32DragSource(this);
            if (dragSource is T dragFeature) return dragFeature;
        }
        if (typeof(T) == typeof(NativeViewHostManager))
        {
            var host = _nativeViewHost ??= new Win32NativeViewHostManager(this);
            if (host is T hostFeature) return hostFeature;
        }
        return _platform.AppearancePreference as T ?? _platform.ReducedMotionPreference as T;
    }

    /// <summary>窗口级 DirectComposition 视觉树宿主（design/60 D101）；尚未初始化或系统不支持时为 null。</summary>
    internal Win32CompositionHost? CompositionHost => _compositionHost;

    /// <summary>当前窗口是否已初始化窗口级 DirectComposition 合成宿主。</summary>
    public bool HasCompositionHost => _compositionHost is { IsDisposed: false };

    /// <summary>
    /// 确保并获取窗口级 DirectComposition 合成宿主句柄（#351）：
    /// 返回借用的 <c>IDCompositionDesktopDevice*</c> 与位于 AwAUI 交换链下方的 <c>BackgroundContainerVisual*</c>
    /// （视觉树顺序：<c>BackgroundContainerVisual &lt; SwapChainVisual &lt; OverlayContainerVisual</c>）。
    /// 当 <paramref name="enableBackgroundComposition"/> 为 <c>true</c>（默认）时，同时启用预乘 Alpha 合成交换链模式，
    /// 使自定义背景视觉内容可透过 AwAUI 透明区域呈现。须在 UI 线程调用。
    /// </summary>
    public bool TryGetCompositionHost(out Win32CompositionHostHandles handles, bool enableBackgroundComposition = true)
    {
        handles = default;
        var host = TryEnsureCompositionHost();
        if (host is null) return false;
        if (enableBackgroundComposition)
            SetCompositionBackgroundEnabled(true);
        handles = new Win32CompositionHostHandles(host.DesktopDevice, host.BackgroundContainerVisual, host.IsTopmostTarget);
        return handles.IsValid;
    }

    /// <summary>
    /// 将自定义 <c>IDCompositionVisual*</c> 挂载到 AwAUI 交换链下方的背景容器视觉节点并提交（#351）。
    /// 调用后自动初始化统一合成宿主并切换到预乘 Alpha 合成交换链模式。须在 UI 线程调用。
    /// </summary>
    public bool TryAttachBackgroundVisual(IntPtr visual, IntPtr referenceVisual = default, bool insertAbove = true)
    {
        if (visual == IntPtr.Zero) return false;
        var host = TryEnsureCompositionHost();
        if (host is null || !host.TryAttachBackgroundVisual(visual, insertAbove, referenceVisual))
            return false;
        SetCompositionBackgroundEnabled(true);
        return true;
    }

    /// <summary>从 AwAUI 交换链下方的背景容器视觉节点摘除指定 <c>IDCompositionVisual*</c> 并提交。须在 UI 线程调用。</summary>
    public bool TryDetachBackgroundVisual(IntPtr visual)
    {
        if (visual == IntPtr.Zero || _compositionHost is not { IsDisposed: false } host)
            return false;
        return host.TryDetachBackgroundVisual(visual);
    }

    /// <summary>提交窗口级 DirectComposition 宿主设备上的待处理视觉树变更。须在 UI 线程调用。</summary>
    public bool CommitComposition() =>
        _compositionHost is { IsDisposed: false } host && host.TryCommit();

    /// <summary>
    /// 显式切换是否因交换链下方存在自定义合成背景而启用预乘 Alpha 合成交换链（#351）。
    /// 当从背景容器移除全部自定义视觉节点后可传 <c>false</c> 恢复默认不透明呈现。
    /// </summary>
    public void SetCompositionBackgroundEnabled(bool enabled)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetCompositionBackgroundEnabled(enabled));
            return;
        }
        if (_compositionBackgroundActive == enabled) return;
        _compositionBackgroundActive = enabled;
        RefreshLcdText(refreshSettings: true);
        (Events as IWindowLifecycleEvents)?.OnPresentationInvalidated();
        InvalidateForFrame();
        RequestFrame();
    }

    internal Win32NativeViewHostManager? NativeViewHostOrNull => _nativeViewHost;

    internal bool CanHostCompositionViews
    {
        get
        {
            if (_closed || _hwnd == IntPtr.Zero || !SupportsDirectComposition)
                return false;
            // 若外部非 DComp GPU 后端（如手工启用的 Vulkan/GLES）在明确需要合成交换链时仍未接入宿主视觉树，则回退窗口化路径。
            if (_surface.IsGpuPresented && !_surface.IsUsingHostCompositionSwapChain && _surface.RequiresCompositionSwapChain)
                return false;
            return TryEnsureCompositionHost() is not null;
        }
    }

    internal Win32CompositionHost? TryEnsureCompositionHost()
    {
        if (_compositionHost is { IsDisposed: false }) return _compositionHost;
        if (_compositionHostAttempted || _closed || _hwnd == IntPtr.Zero || !SupportsDirectComposition)
            return null;
        _compositionHostAttempted = true;
        _compositionHost = Win32CompositionHost.TryCreate(_hwnd);
        return _compositionHost;
    }

    internal void OnCompositionSlotCountChanged(int count)
    {
        if (count > 0 && !_compositionViewsEverAttached)
        {
            _compositionViewsEverAttached = true;
            // 不透明窗口此前若在跑 CreateSwapChainForHwnd，通知 UIHost 呈现表面已切换并触发重绘，
            // 使静止窗口也在下一帧立即将 D3D11Swapchain 升级为 CreateSwapChainForComposition 并挂入宿主树。
            if (!_closed && _hwnd != IntPtr.Zero)
            {
                (Events as IWindowLifecycleEvents)?.OnPresentationInvalidated();
                InvalidateForFrame();
                RequestFrame();
            }
        }
    }

    /// <summary>所属平台（拖放 / 菜单等特性需要消息队列与调度器）。</summary>
    internal Win32Platform Platform => _platform;

    /// <summary>窗口的拖放回调（框架实现 <see cref="IWindowDragDropEvents"/> 时才有）。</summary>
    internal IWindowDragDropEvents? DragDropEvents => Events as IWindowDragDropEvents;

    /// <summary>窗口级原生菜单栏（惰性创建；Windows 没有应用级菜单栏）。</summary>
    internal NativeMenuBar MenuBar => _menuBar ??= new Win32NativeMenuBar(this);

    /// <summary>屏幕物理像素 → 客户区逻辑像素（拖放回调使用）。</summary>
    internal Point ClientDipsFromScreen(int screenX, int screenY)
    {
        if (_closed || _hwnd == IntPtr.Zero) return default;
        var point = new POINT { X = screenX, Y = screenY };
        User32.ScreenToClient(_hwnd, &point);
        return ClientPoint(point.X, point.Y);
    }

    bool _dropTargetAttempted;
    Win32DirectManipulation? _directManipulation;
    bool _directManipulationAttempted;

    internal PointerButtons CurrentButtons => _buttons;
    internal TimeSpan ElapsedTime => _platform.Clock.Elapsed;

    internal Point CurrentCursorPositionOrFallback(Point fallback)
    {
        if (_closed || _hwnd == IntPtr.Zero) return fallback;
        POINT pt;
        if (User32.GetCursorPos(&pt) == 0) return fallback;
        User32.ScreenToClient(_hwnd, &pt);
        return ClientPoint(pt.X, pt.Y);
    }

    internal void DispatchDirectManipulationWheel(in RawPointerEvent e) => Events?.OnPointer(e);

    internal void DispatchDirectManipulationGesture(in RawGestureEvent e) =>
        (Events as IWindowGestureEvents)?.OnGesture(e);

    /// <summary>初始化 DirectManipulation（精密触控板相位与捏合缩放）；不可用时静默退回 WM_POINTERWHEEL。</summary>
    void TryInitDirectManipulation()
    {
        if (_directManipulationAttempted || _closed || _hwnd == IntPtr.Zero) return;
        _directManipulationAttempted = true;
        try
        {
            var flag = Environment.GetEnvironmentVariable("AWAUI_WIN32_DIRECTMANIPULATION");
            if (flag is not null && (flag.Trim() == "0" || string.Equals(flag.Trim(), "false", StringComparison.OrdinalIgnoreCase)))
                return;
        }
        catch (System.Security.SecurityException) { }
        // 必须先保证线程已初始化 COM：DM_POINTERHITTEST 可能先于异步的 TryRegisterDropTarget 触发；
        // 忽略返回值（线程已处于 MTA 时 OleInitialize 返回 RPC_E_CHANGED_MODE，但不妨碍 DirectManipulation，
        // 可用性交给 TryCreate 自己判断并安静回退）。
        _ = _platform.EnsureOleInitialized();
        _directManipulation = Win32DirectManipulation.TryCreate(this, _hwnd, _clientPx.Width, _clientPx.Height);
    }

    /// <summary>注册 OLE 拖放目标；OLE 不可用或注册失败时窗口只是不接受拖放。首帧绘制后自动调用，冒烟测试也会直接调用。</summary>
    internal void TryRegisterDropTarget()
    {
        if (_dropTargetAttempted || _closed || _hwnd == IntPtr.Zero) return;
        _dropTargetAttempted = true;
        if (!_platform.OleAvailable) return;
        try
        {
            var target = new Win32DropTarget(this);
            int hr = Ole32.RegisterDragDrop(_hwnd, target.InterfacePointer);
            if (hr < 0)
            {
                target.Dispose();
                return;
            }
            _dropTarget = target;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    /// <summary>HWND 句柄（窗口销毁后为 <see cref="IntPtr.Zero"/>）。</summary>
    public IntPtr Handle => _hwnd;

    /// <inheritdoc />
    public override PlatformHandle? TryGetPlatformHandle() =>
        !_closed && _hwnd != IntPtr.Zero ? new PlatformHandle(_hwnd, "HWND") : null;

    /// <summary>输入法桥（IMM32）。</summary>
    public override TextInputMethod TextInput => _textInput ??= new Win32TextInput(this);

    /// <summary>
    /// UI Automation bridge（design/10）。惰性创建；环境变量 <c>AWAUI_WIN32_UIA=0</c> 或 UIA 不可用时返回 null。
    /// </summary>
    public override AccessibilityBridge? Accessibility
    {
        get
        {
            if (_accessibility is not null) return _accessibility;
            if (_closed || _hwnd == IntPtr.Zero) return null;
            _accessibility = _platform.CreateAccessibilityBridge(this);
            if (_accessibility is not null) _accessibility.RefreshGeometry(_hwnd, RenderScale);
            return _accessibility;
        }
    }

    /// <summary>平台剪贴板（CF_UNICODETEXT）。</summary>
    public override Clipboard Clipboard => _platform.Clipboard;

    Win32TextInput Ime => (Win32TextInput)TextInput;

    /// <summary>客户区的设备像素尺寸（帧缓冲尺寸以此为准，避免逻辑尺寸往返换算的舍入误差）。</summary>
    internal PixelSize ClientPixelSize => _clientPx;

    bool _visible;
    bool _syncedFirstVisiblePaint;

    public override bool IsVisible => _visible && !_closed;

    public override void Show()
    {
        if (_closed) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(Show); return; }
        if (_shown)
        {
            // 再次 Show：若先前通过 Hide() 隐藏则重新显示；若已最小化则还原。
            if (!_visible)
            {
                _visible = true;
                User32.ShowWindow(_hwnd, _showActivated ? SW_SHOWNORMAL : SW_SHOWNOACTIVATE);
            }
            else if (User32.IsIconic(_hwnd) != 0)
            {
                User32.ShowWindow(_hwnd, _showActivated ? SW_RESTORE : SW_SHOWNOACTIVATE);
            }
            if (_pendingDisplayAffinityGeometryNudge)
                SchedulePendingDisplayAffinityNudge();
            return;
        }
        _shown = true;
        _visible = true;

        if (_initialState == AwAUI.Platform.WindowState.FullScreen)
        {
            User32.ShowWindow(_hwnd, _showActivated ? SW_SHOWNORMAL : SW_SHOWNOACTIVATE);
            EnterFullScreen();
        }
        else
        {
            int command = _initialState switch
            {
                AwAUI.Platform.WindowState.Minimized => _showActivated ? SW_SHOWMINIMIZED : SW_SHOWMINNOACTIVE,
                AwAUI.Platform.WindowState.Maximized => SW_SHOWMAXIMIZED,
                _ => _showActivated ? SW_SHOWNORMAL : SW_SHOWNOACTIVATE,
            };
            User32.ShowWindow(_hwnd, command);
        }

        // 模态：显示期间所有者不接受输入（design/04、design/35）。
        // 高层 Window.ShowDialogAsync 已由 ModalStackCoordinator 调用过 SetModalBlocked(true)，此处避免重复计数；
        // 直接使用 PlatformBackend.CreateWindow 的低层调用方仍由这里兜底禁用。
        if (_isModal && !_ownerDisabled && _ownerHandle != IntPtr.Zero && (_ownerWindow is null || _ownerWindow._modalBlockCount == 0))
        {
            _ownerDisabled = true;
            if (_ownerWindow is not null) _ownerWindow.SetModalBlocked(true);
            else User32.EnableWindow(_ownerHandle, 0);
            User32.SetForegroundWindow(_hwnd);
        }

        // 桌面没有安全区（刘海、软键盘占位）；向框架报告一次零内边距。
        (Events as IWindowLifecycleEvents)?.OnSafeAreaChanged(Thickness.Zero);
        RaiseStateChangedIfNeeded();
        if (WindowState != AwAUI.Platform.WindowState.Minimized)
        {
            RaisePositionChangedIfNeeded();
            // 在窗口属性与安全区事件全部完成后立即同步触发首帧 WM_PAINT，缩短冷启动上屏延迟且不触发多余空重绘。
            User32.UpdateWindow(_hwnd);
            if (_pendingDisplayAffinityGeometryNudge)
                SchedulePendingDisplayAffinityNudge();
        }
    }

    public override void Hide()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(Hide); return; }
        _visible = false;
        User32.ShowWindow(_hwnd, SW_HIDE);
    }

    public override void Close()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        // DestroyWindow 只能在所属线程调用；绘制回调中关闭会销毁正在绘制的窗口，推迟到当前消息之后
        if (_inPaint || !_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(Close);
            return;
        }
        _visible = false;
        _nativeViewHost?.DisposeAll();
        // 在 DestroyWindow 之前恢复所有者，避免销毁前台模态窗时焦点落到其他应用
        ReleaseLowLevelModalBlock();
        User32.DestroyWindow(_hwnd); // 同步触发 WM_DESTROY / WM_NCDESTROY
    }

    void ReleaseLowLevelModalBlock()
    {
        if (!_ownerDisabled || _ownerHandle == IntPtr.Zero) return;
        _ownerDisabled = false;
        if (_ownerWindow is not null) _ownerWindow.SetModalBlocked(false);
        else User32.EnableWindow(_ownerHandle, 1);
        User32.SetForegroundWindow(_ownerHandle);
    }

    public override WindowCapabilities Capabilities =>
        WindowCapabilities.StandardDesktop
        | WindowCapabilities.NoActivate
        | WindowCapabilities.NativeCaptionHitTest
        | WindowCapabilities.ExtendedClientArea
        | (SupportsDirectComposition ? WindowCapabilities.TransparentBackground : WindowCapabilities.None)
        | (SupportsSystemBackdrop ? WindowCapabilities.SystemBackdrop : WindowCapabilities.None)
        | (IsWindows11 ? WindowCapabilities.WindowCornerPreference | WindowCapabilities.WindowFrameCustomization : WindowCapabilities.None)
        | (SupportsImmersiveDarkMode ? WindowCapabilities.WindowThemeOverride : WindowCapabilities.None)
        | (SupportsExcludeFromCapture ? WindowCapabilities.ExcludeFromCapture : WindowCapabilities.None);

    public override void SetModalBlocked(bool blocked)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => SetModalBlocked(blocked)); return; }
        if (blocked)
        {
            _modalBlockCount++;
            if (_modalBlockCount == 1)
                User32.EnableWindow(_hwnd, 0);
        }
        else if (_modalBlockCount > 0)
        {
            _modalBlockCount--;
            if (_modalBlockCount == 0)
                User32.EnableWindow(_hwnd, 1);
        }
    }

    public override void SetSizeConstraints(double? minWidth, double? minHeight, double? maxWidth, double? maxHeight)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetSizeConstraints(minWidth, minHeight, maxWidth, maxHeight));
            return;
        }
        _minWidth = minWidth;
        _minHeight = minHeight;
        _maxWidth = maxWidth;
        _maxHeight = maxHeight;
        var current = ClientSize;
        var clamped = SizeToContentResolver.Resolve(SizeToContent.Manual, current, current, minWidth, minHeight, maxWidth, maxHeight);
        if (clamped != current) SetClientSize(clamped);
    }

    public override void SetResizable(bool resizable)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => SetResizable(resizable)); return; }
        _resizable = resizable;
        if (_borderless || _fullScreen) return;
        uint style = (uint)(ulong)GetWindowLongPtr(_hwnd, GWL_STYLE);
        uint updated = resizable
            ? style | WS_THICKFRAME | WS_MAXIMIZEBOX
            : style & ~(WS_THICKFRAME | WS_MAXIMIZEBOX);
        if (updated == style) return;
        SetWindowLongPtr(_hwnd, GWL_STYLE, new IntPtr(updated));
        User32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public override bool BeginDragResize(WindowResizeEdge edge)
    {
        if (_closed || _hwnd == IntPtr.Zero || !_resizable || _fullScreen || User32.IsZoomed(_hwnd) != 0) return false;
        int ht = edge switch
        {
            WindowResizeEdge.West => HTLEFT,
            WindowResizeEdge.East => HTRIGHT,
            WindowResizeEdge.North => HTTOP,
            WindowResizeEdge.NorthWest => HTTOPLEFT,
            WindowResizeEdge.NorthEast => HTTOPRIGHT,
            WindowResizeEdge.South => HTBOTTOM,
            WindowResizeEdge.SouthWest => HTBOTTOMLEFT,
            WindowResizeEdge.SouthEast => HTBOTTOMRIGHT,
            _ => 0,
        };
        if (ht == 0) return false;
        IntPtr lParam = GetCurrentCursorScreenLParam();
        User32.ReleaseCapture();
        if (_borderless)
        {
            if (_inBorderlessResize) return false;
            _ = ExecuteBorderlessResizeMessage(_hwnd, WM_NCLBUTTONDOWN, new IntPtr(ht), lParam);
            return true;
        }
        User32.SendMessageW(_hwnd, WM_NCLBUTTONDOWN, new IntPtr(ht), lParam);
        return true;
    }

    IntPtr ExecuteBorderlessResizeMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // WS_POPUP 默认没有 WS_THICKFRAME，DefWindowProc 不会启动原生缩放循环；
        // 临时置位 WS_THICKFRAME 并配合 WM_NCCALCSIZE 返回 0，可在无非客户区闪烁的前提下获得系统原生缩放体验（#341）。
        uint prevStyle = (uint)(ulong)GetWindowLongPtr(hwnd, GWL_STYLE);
        bool addedThickFrame = (prevStyle & WS_THICKFRAME) == 0;
        _inBorderlessResize = true;
        if (addedThickFrame)
            SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(prevStyle | WS_THICKFRAME));
        try
        {
            return User32.DefWindowProcW(hwnd, msg, wParam, lParam);
        }
        finally
        {
            if (addedThickFrame && !_closed && _hwnd != IntPtr.Zero)
            {
                uint curStyle = (uint)(ulong)GetWindowLongPtr(_hwnd, GWL_STYLE);
                SetWindowLongPtr(_hwnd, GWL_STYLE,
                    new IntPtr(Win32WindowChromeLogic.RestoreStyleAfterBorderlessResize(curStyle, prevStyle)));
            }
            _inBorderlessResize = false;
            if (_pendingDisplayAffinityGeometryNudge && !_clientPx.IsEmpty)
                SchedulePendingDisplayAffinityNudge();
        }
    }

    public override void RequestAttention(WindowAttentionKind kind)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => RequestAttention(kind)); return; }
        var info = new FLASHWINFO
        {
            cbSize = (uint)sizeof(FLASHWINFO),
            hwnd = _hwnd,
            dwFlags = kind == WindowAttentionKind.None ? FLASHW_STOP : (FLASHW_ALL | FLASHW_TIMERNOFG),
            uCount = kind == WindowAttentionKind.Informational ? 3u : 0u,
            dwTimeout = 0,
        };
        User32.FlashWindowEx(&info);
    }

    public override void SetIcon(Bitmap? icon)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => SetIcon(icon)); return; }
        if (icon is null)
        {
            var oldBig = _windowIconBig;
            var oldSmall = _windowIconSmall;
            _windowIconBig = IntPtr.Zero;
            _windowIconSmall = IntPtr.Zero;
            User32.SendMessageW(_hwnd, WM_SETICON, new IntPtr(ICON_BIG), IntPtr.Zero);
            User32.SendMessageW(_hwnd, WM_SETICON, new IntPtr(ICON_SMALL), IntPtr.Zero);
            DestroyIcons(oldBig, oldSmall);
            return;
        }
        ApplyIcon(icon);
    }

    public override void SetTitle(string title)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        string value = title ?? "";
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => SetTitle(value)); return; }
        // 绘制期间同步调用 SetWindowTextW 会发送 WM_SETTEXT，并可能唤醒 UIA/外壳钩子导致重入；推迟到本帧之后合并应用。
        if (_inPaint)
        {
            _pendingTitle = value;
            if (!_titleUpdatePosted)
            {
                _titleUpdatePosted = true;
                _platform.Dispatcher.Post(FlushPendingTitle);
            }
            return;
        }
        _pendingTitle = null;
        ApplyWindowTitle(value);
    }

    void FlushPendingTitle()
    {
        _titleUpdatePosted = false;
        if (_closed || _hwnd == IntPtr.Zero)
        {
            _pendingTitle = null;
            return;
        }
        if (_inPaint)
        {
            if (_pendingTitle is not null)
            {
                _titleUpdatePosted = true;
                _platform.Dispatcher.Post(FlushPendingTitle);
            }
            return;
        }
        var pending = _pendingTitle;
        _pendingTitle = null;
        if (pending is not null) ApplyWindowTitle(pending);
    }

    void ApplyWindowTitle(string title)
    {
        fixed (char* p = title)
            User32.SetWindowTextW(_hwnd, p);
    }

    // ------------------------------------------------------------ 自绘标题栏（design/04）

    static IntPtr GetCurrentCursorScreenLParam()
    {
        POINT pt;
        return User32.GetCursorPos(&pt) != 0
            ? Win32WindowChromeLogic.PackScreenPointLParam(pt.X, pt.Y)
            : IntPtr.Zero;
    }

    public void BeginDragMove()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        // 交还给 DefWindowProc 的移动循环；传入真实屏幕光标坐标以符合 WM_NCLBUTTONDOWN 契约
        // （最大化下拉还原与多屏负坐标依赖 lParam 中的按下点）；拖动结束后 WM_CAPTURECHANGED 会让框架清除按下状态
        IntPtr lParam = GetCurrentCursorScreenLParam();
        User32.ReleaseCapture();
        User32.SendMessageW(_hwnd, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), lParam);
    }

    public void Minimize()
    {
        if (_closed) return;
        if (_fullScreen) ExitFullScreen();
        User32.ShowWindow(_hwnd, SW_MINIMIZE);
    }

    public void ToggleMaximize()
    {
        if (_closed) return;
        if (_fullScreen) ExitFullScreen();
        User32.ShowWindow(_hwnd, User32.IsZoomed(_hwnd) != 0 ? SW_RESTORE : SW_MAXIMIZE);
    }

    public bool IsMaximized => !_closed && User32.IsZoomed(_hwnd) != 0;

    long FrameIntervalTicks
    {
        get
        {
            if (_frameIntervalTicks <= 0)
                RefreshMonitorRefreshRate(force: true);
            return _frameIntervalTicks;
        }
    }

    void RefreshMonitorRefreshRate(bool force = false)
    {
        int hz = 0;
        if (_hwnd != IntPtr.Zero)
        {
            var monitor = User32.MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
            if (!force && _frameIntervalTicks > 0 && monitor == _lastRefreshRateMonitor)
                return;
            _lastRefreshRateMonitor = monitor;
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
                if (User32.GetMonitorInfoExW(monitor, &info) != 0)
                {
                    var dm = new DEVMODEW { dmSize = (ushort)sizeof(DEVMODEW) };
                    if (User32.EnumDisplaySettingsW(info.szDevice, ENUM_CURRENT_SETTINGS, &dm) != 0
                        && (dm.dmFields & DM_DISPLAYFREQUENCY) != 0)
                    {
                        hz = (int)dm.dmDisplayFrequency;
                    }
                }
            }
        }
        _frameIntervalTicks = Win32FramePacingLogic.ComputeFrameIntervalTicks(hz, System.Diagnostics.Stopwatch.Frequency);
    }

    void ArmScheduledFrame(long dueTicks, long nowTicks)
    {
        _frameScheduled = true;
        _nextFrameDueTicks = dueTicks;
        _lastFrameDueTicks = dueTicks;
        // 模态循环（菜单、系统缩放、COM/UIA 嵌套循环）期间 Win32Platform.Run() 不在栈上，保留 WM_TIMER 兜底；
        // 正常主循环由高精度 WaitableTimer + 反饥饿调度率先到点并在 FlushDueFrame / Paint 中取消该定时器。
        if (_visible && _hwnd != IntPtr.Zero && User32.IsIconic(_hwnd) == 0)
        {
            uint delayMs = Win32FramePacingLogic.ComputeFallbackTimerDelayMs(
                nowTicks, dueTicks, System.Diagnostics.Stopwatch.Frequency);
            if (User32.SetTimer(_hwnd, FrameTimerId, delayMs, IntPtr.Zero) != UIntPtr.Zero)
                _frameTimerArmed = true;
        }
    }

    /// <summary>仅用于唤醒帧循环的 WM_PAINT：已有有效 DIB 时只标脏 1×1 像素，若系统已存在更新区则不扩大其包围盒。</summary>
    void InvalidateForFrame()
    {
        if (_surface.HasRenderedBitmap && !_clientPx.IsEmpty)
        {
            if (User32.GetUpdateRect(_hwnd, null, 0) != 0) return;
            var tiny = new RECT(0, 0, 1, 1);
            _selfFrameInvalidate = true;
            User32.InvalidateRect(_hwnd, &tiny, 0);
        }
        else
        {
            _selfFrameInvalidate = false;
            User32.InvalidateRect(_hwnd, null, 0);
        }
    }

    /// <summary>由 <see cref="Win32Platform.Run"/> 在帧到期时直接驱动，绕开低优先级 WM_TIMER/WM_PAINT 被高频鼠标移动饿死。</summary>
    internal void FlushDueFrame()
    {
        if (!CanPumpScheduledFrame) return;
        _frameScheduled = false;
        DisarmFrameTimer();
        InvalidateForFrame();
        User32.UpdateWindow(_hwnd);
    }

    public override void RequestFrame()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(RequestFrame); return; }
        // 绘制中直接 InvalidateRect 会触发重入或在 EndPaint 时被验证掉，推迟到本次绘制结束后
        if (_inPaint) { _framePending = true; return; }
        if (_frameScheduled) return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        long dueTicks = Win32FramePacingLogic.ComputeRequestedFrameDueTicks(
            now, _lastPaintTimestamp, _lastFrameDueTicks, FrameIntervalTicks);
        if (dueTicks <= now)
        {
            _frameScheduled = true;
            _nextFrameDueTicks = now;
            _lastFrameDueTicks = now;
            InvalidateForFrame();
            return;
        }
        ArmScheduledFrame(dueTicks, now);
    }

    public override void SetCursor(CursorShape cursor)
    {
        if (_closed) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => SetCursor(cursor)); return; }
        _cursor = LoadCursor(cursor);
        // 指针在客户区内且未位于非客户区标题栏按钮上时立即生效；否则等下一次 WM_SETCURSOR
        if (_tracking && !_ncTracking) User32.SetCursor(_cursor);
    }

    static IntPtr LoadCursor(CursorShape shape)
    {
        int id = shape switch
        {
            CursorShape.IBeam => IDC_IBEAM,
            CursorShape.Hand => IDC_HAND,
            CursorShape.Crosshair => IDC_CROSS,
            CursorShape.ResizeHorizontal => IDC_SIZEWE,
            CursorShape.ResizeVertical => IDC_SIZENS,
            CursorShape.ResizeNwse => IDC_SIZENWSE,
            CursorShape.ResizeNesw => IDC_SIZENESW,
            CursorShape.Wait => IDC_WAIT,
            CursorShape.NotAllowed => IDC_NO,
            CursorShape.Move => IDC_SIZEALL,
            CursorShape.None => 0,
            _ => IDC_ARROW,
        };
        // 系统共享光标无需销毁；None 用空光标（隐藏）
        return id == 0 ? IntPtr.Zero : User32.LoadCursorW(IntPtr.Zero, new IntPtr(id));
    }

    // ---------------------------------------------------------------- 尺寸与 DPI

    void SetInitialBounds(WindowOptions options)
    {
        // 目标显示器决定缩放：显式位置按其所在显示器，CenterOwner 用所有者所在显示器，居中用主显示器。
        double scale = RenderScale;
        Point? requested = options.Position;
        Screen? targetScreen = null;
        if (requested is Point position)
        {
            try { targetScreen = _platform.Screens.FromPoint(position); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
            if (targetScreen is not null) scale = targetScreen.Scaling;
        }
        else if (options.StartupLocation == WindowStartupLocation.CenterOwner && _ownerHandle != IntPtr.Zero)
        {
            try { scale = Win32Platform.GetWindowDpi(_ownerHandle) / (double)USER_DEFAULT_SCREEN_DPI; }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }
        else if (options.StartupLocation is WindowStartupLocation.CenterScreen or WindowStartupLocation.CenterOwner)
        {
            try { targetScreen = _platform.Screens.Primary; scale = targetScreen.Scaling; }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }

        uint initialWindowDpi = _dpi;
        uint targetDpi = Win32DpiBoundsLogic.ScaleToDpi(scale);
        var r = new RECT(0, 0, ToPhysical(options.Size.Width, scale), ToPhysical(options.Size.Height, scale));
        AdjustWindowRectForDecorations(&r, targetDpi);
        int width = r.Width, height = r.Height;

        uint flags = SWP_NOZORDER | SWP_NOACTIVATE;
        int x = 0, y = 0;
        RECT ownerRect = default;
        bool hasOwnerRect = false;
        if (requested is Point p)
        {
            x = ToPhysical(p.X, scale);
            y = ToPhysical(p.Y, scale);
        }
        else if (options.StartupLocation == WindowStartupLocation.CenterOwner && _ownerHandle != IntPtr.Zero
                 && User32.GetWindowRect(_ownerHandle, &ownerRect) != 0)
        {
            hasOwnerRect = true;
            // 在所有者窗口的客户区/边框矩形上居中（屏幕物理像素）
            x = ownerRect.Left + Math.Max(0, (ownerRect.Width - width) / 2);
            y = ownerRect.Top + Math.Max(0, (ownerRect.Height - height) / 2);
        }
        else if (targetScreen is not null)
        {
            // CenterScreen / CenterOwner（没有所有者窗口时等同 CenterScreen）：主显示器工作区居中。
            var work = targetScreen.WorkingArea;
            x = ToPhysical(work.X, scale) + Math.Max(0, (ToPhysical(work.Width, scale) - width) / 2);
            y = ToPhysical(work.Y, scale) + Math.Max(0, (ToPhysical(work.Height, scale) - height) / 2);
        }
        else
        {
            var monitor = User32.MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
            if (monitor != IntPtr.Zero && User32.GetMonitorInfoW(monitor, &info) != 0)
            {
                var work = info.rcWork;
                x = work.Left + Math.Max(0, (work.Width - width) / 2);
                y = work.Top + Math.Max(0, (work.Height - height) / 2);
            }
            else
            {
                flags |= SWP_NOMOVE;
            }
        }

        // 首次 SetWindowPos 把窗口从主屏移到不同 DPI 的目标屏时会同步触发 WM_DPICHANGED；
        // 此时 width/height 已按 targetDpi 换算，必须忽略建议矩形以免二次缩放（#320），
        // 同时提前把 _dpi 切到 targetDpi 让本次 WM_GETMINMAXINFO 按目标 DPI 换算最小/最大尺寸。
        _initialBoundsDpiFromMessage = 0;
        _applyingInitialBounds = true;
        try
        {
            _dpi = targetDpi;
            User32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, width, height, flags);

            uint actualDpi = Win32DpiBoundsLogic.ResolveActualDpi(
                _initialBoundsDpiFromMessage,
                Win32Platform.GetWindowDpi(_hwnd));
            _dpi = actualDpi;

            bool dpiChanged = _initialBoundsDpiFromMessage != 0 || actualDpi != initialWindowDpi;
            var postAction = Win32DpiBoundsLogic.DeterminePostInitialBoundsAction(
                targetDpi,
                actualDpi,
                dpiChanged,
                _decorations);

            if (postAction == Win32PostInitialBoundsAction.RecomputeSizeForActualDpi)
            {
                double actualScale = actualDpi / (double)USER_DEFAULT_SCREEN_DPI;
                var adjusted = new RECT(0, 0, ToPhysical(options.Size.Width, actualScale), ToPhysical(options.Size.Height, actualScale));
                AdjustWindowRectForDecorations(&adjusted, actualDpi);

                uint adjustFlags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED;
                int adjustX = 0, adjustY = 0;
                if (hasOwnerRect)
                {
                    adjustX = ownerRect.Left + Math.Max(0, (ownerRect.Width - adjusted.Width) / 2);
                    adjustY = ownerRect.Top + Math.Max(0, (ownerRect.Height - adjusted.Height) / 2);
                }
                else
                {
                    adjustFlags |= SWP_NOMOVE;
                }

                _initialBoundsDpiFromMessage = 0;
                User32.SetWindowPos(_hwnd, IntPtr.Zero, adjustX, adjustY, adjusted.Width, adjusted.Height, adjustFlags);
                _dpi = Win32DpiBoundsLogic.ResolveActualDpi(
                    _initialBoundsDpiFromMessage,
                    Win32Platform.GetWindowDpi(_hwnd));
            }
            else if (postAction == Win32PostInitialBoundsAction.RefreshNonClientFrame)
            {
                User32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }
        }
        finally
        {
            _applyingInitialBounds = false;
            _initialBoundsDpiFromMessage = 0;
        }
    }

    /// <summary>窗口移动/缩放/DPI 变化后刷新无障碍边界换算的客户区原点。</summary>
    void RefreshAccessibilityGeometry()
    {
        if (_accessibility is null || _closed || _hwnd == IntPtr.Zero) return;
        _accessibility.RefreshGeometry(_hwnd, RenderScale);
    }

    void UpdateClientSize()
    {
        RECT rc;
        if (User32.GetClientRect(_hwnd, &rc) != 0)
        {
            _clientPx = new PixelSize(rc.Width, rc.Height);
            _directManipulation?.Resize(_clientPx.Width, _clientPx.Height);
        }
    }

    bool CheckResize()
    {
        var size = ClientSize;
        double scale = RenderScale;
        if (size == _lastSize && scale == _lastScale) return false;
        _lastSize = size;
        _lastScale = scale;
        Events?.OnResized(size, scale);
        return true;
    }

    /// <summary>WM_GETMINMAXINFO：把逻辑像素的最小/最大尺寸换算为窗口的物理轨迹尺寸，无边框窗口最大化限制在工作区内（不盖住任务栏）。</summary>
    void ApplyMinMaxInfo(MINMAXINFO* info)
    {
        if (info == null) return;
        if (_borderless && !_fullScreen && _hwnd != IntPtr.Zero)
        {
            var monitor = User32.MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
            if (monitor != IntPtr.Zero && User32.GetMonitorInfoW(monitor, &mi) != 0)
            {
                info->ptMaxPosition.X = mi.rcWork.Left - mi.rcMonitor.Left;
                info->ptMaxPosition.Y = mi.rcWork.Top - mi.rcMonitor.Top;
                info->ptMaxSize.X = mi.rcWork.Width;
                info->ptMaxSize.Y = mi.rcWork.Height;
            }
        }
        if (_inDisplayAffinityNudge)
        {
            if (_nudgeTargetWidth > 0)
            {
                if (info->ptMinTrackSize.X > _nudgeTargetWidth) info->ptMinTrackSize.X = _nudgeTargetWidth;
                if (info->ptMaxTrackSize.X > 0 && info->ptMaxTrackSize.X < _nudgeTargetWidth) info->ptMaxTrackSize.X = _nudgeTargetWidth;
            }
            if (_nudgeTargetHeight > 0)
            {
                if (info->ptMinTrackSize.Y > _nudgeTargetHeight) info->ptMinTrackSize.Y = _nudgeTargetHeight;
                if (info->ptMaxTrackSize.Y > 0 && info->ptMaxTrackSize.Y < _nudgeTargetHeight) info->ptMaxTrackSize.Y = _nudgeTargetHeight;
            }
            return;
        }
        double scale = RenderScale;
        if (_minWidth.HasValue) info->ptMinTrackSize.X = Math.Max(0, ToPhysical(_minWidth.Value, scale));
        if (_minHeight.HasValue) info->ptMinTrackSize.Y = Math.Max(0, ToPhysical(_minHeight.Value, scale));
        if (_maxWidth.HasValue) info->ptMaxTrackSize.X = Math.Max(0, ToPhysical(_maxWidth.Value, scale));
        if (_maxHeight.HasValue) info->ptMaxTrackSize.Y = Math.Max(0, ToPhysical(_maxHeight.Value, scale));
        if (info->ptMaxTrackSize.X < info->ptMinTrackSize.X) info->ptMaxTrackSize.X = info->ptMinTrackSize.X;
        if (info->ptMaxTrackSize.Y < info->ptMinTrackSize.Y) info->ptMaxTrackSize.Y = info->ptMinTrackSize.Y;
    }

    /// <summary>无边框顶层窗口在 Windows 11 下的 DWM 圆角偏好：正常态圆角，最大化/全屏还原直角。</summary>
    internal static int ResolveBorderlessCornerPreference(AwAUI.Platform.WindowState state) =>
        Win32WindowChromeLogic.ResolveCornerPreference(WindowCornerPreference.Default, borderless: true, state);

    /// <summary>
    /// Windows 11 下应用 <c>DWMWA_WINDOW_CORNER_PREFERENCE</c>：
    /// 无边框（WS_POPUP）默认自动在正常态启用圆角、最大化/全屏切回直角；
    /// 任意窗口均可通过 <see cref="CornerPreference"/> 显式指定直角 / 标准圆角 / 小圆角。Windows 10 不支持时静默忽略。
    /// </summary>
    bool ApplyCornerPreference(AwAUI.Platform.WindowState state)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        int preference = Win32WindowChromeLogic.ResolveCornerPreference(_cornerPreference, _borderless, state);
        if (!Win32WindowChromeLogic.ShouldApplyCornerPreference(
                preference, _lastCornerPreference, _hasAppliedCornerPreference, IsWindows11))
        {
            return _cornerPreference == WindowCornerPreference.Default || IsWindows11;
        }
        try
        {
            int hr = Dwmapi.DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, &preference, (uint)sizeof(int));
            if (hr < 0 && _cornerPreference != WindowCornerPreference.Default)
                return false;
            _lastCornerPreference = preference;
            _hasAppliedCornerPreference = true;
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    /// <summary>同步沉浸式暗色模式属性（DWMWA_USE_IMMERSIVE_DARK_MODE），使系统标题栏与 Mica/Acrylic 材质跟随窗口主题或系统深浅色。</summary>
    bool ApplyDwmDarkMode(bool refreshFrame = false)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        int dark = Win32WindowChromeLogic.ResolveEffectiveDarkMode(_theme, _platform.AppearancePreference.PrefersDark) ? 1 : 0;
        if (dark == _lastDarkMode) return true;
        try
        {
            int hr = Dwmapi.DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, (uint)sizeof(int));
            if (hr < 0)
                hr = Dwmapi.DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, &dark, (uint)sizeof(int));
            if (hr < 0)
                return false;
            _lastDarkMode = dark;
            if (refreshFrame && _decorations == WindowDecorations.System)
            {
                User32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    bool ApplyBorderColorCore(Color? color)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!IsWindows11 && color is not null) return false;
        if (color is null && !_hasAppliedBorderColor)
        {
            _borderColor = null;
            return true;
        }
        uint colorRef = Win32WindowChromeLogic.ToDwmColorRef(color, allowNone: true);
        try
        {
            int hr = Dwmapi.DwmSetWindowAttribute(_hwnd, DWMWA_BORDER_COLOR, &colorRef, (uint)sizeof(uint));
            if (hr < 0 && color is not null) return false;
            _hasAppliedBorderColor = true;
            _borderColor = color;
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    bool ApplyTitleBarColorCore(Color? color)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!IsWindows11 && color is not null) return false;
        if (color is null && !_hasAppliedTitleBarColor)
        {
            _titleBarColor = null;
            return true;
        }
        uint colorRef = Win32WindowChromeLogic.ToDwmColorRef(color, allowNone: false);
        try
        {
            int hr = Dwmapi.DwmSetWindowAttribute(_hwnd, DWMWA_CAPTION_COLOR, &colorRef, (uint)sizeof(uint));
            if (hr < 0 && color is not null) return false;
            _hasAppliedTitleBarColor = true;
            _titleBarColor = color;
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    bool ApplyTitleBarTextColorCore(Color? color)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        if (!IsWindows11 && color is not null) return false;
        if (color is null && !_hasAppliedTitleBarTextColor)
        {
            _titleBarTextColor = null;
            return true;
        }
        uint colorRef = Win32WindowChromeLogic.ToDwmColorRef(color, allowNone: false);
        try
        {
            int hr = Dwmapi.DwmSetWindowAttribute(_hwnd, DWMWA_TEXT_COLOR, &colorRef, (uint)sizeof(uint));
            if (hr < 0 && color is not null) return false;
            _hasAppliedTitleBarTextColor = true;
            _titleBarTextColor = color;
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    /// <summary>同步 DWM 扩展框架边距；从玻璃/材质切回普通不透明窗口时恢复零边距。</summary>
    void ApplyDwmFrameMargins()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        SyncCaptionButtonStyle();
        var (left, right, top, bottom) = Win32WindowChromeLogic.ResolveFrameMargins(_extendedClientArea, _transparentBackground, _backdrop);
        bool wantsExtension = left != 0 || right != 0 || top != 0 || bottom != 0;
        if (!wantsExtension && !_dwmFrameExtended) return;
        var margins = new MARGINS(left, right, top, bottom);
        try
        {
            _ = Dwmapi.DwmExtendFrameIntoClientArea(_hwnd, &margins);
            _dwmFrameExtended = wantsExtension;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    /// <summary>按当前玻璃帧状态增删 <c>WS_SYSMENU</c>，避免 DWM 原生标题栏按钮与自绘按钮重影。</summary>
    void SyncCaptionButtonStyle()
    {
        // 全屏期间样式由 EnterFullScreen 接管，退出全屏时再同步。
        if (_closed || _hwnd == IntPtr.Zero || _fullScreen) return;
        uint style = (uint)(ulong)GetWindowLongPtr(_hwnd, GWL_STYLE);
        uint updated = Win32WindowChromeLogic.ResolveCaptionButtonStyle(style, _extendedClientArea, _transparentBackground, _backdrop);
        if (updated == style) return;
        SetWindowLongPtr(_hwnd, GWL_STYLE, new IntPtr(updated));
        User32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>扩展客户区当前是否为隐藏原生按钮而去掉了 <c>WS_SYSMENU</c>。</summary>
    bool IsSystemMenuStyleRemoved =>
        _extendedClientArea && !_fullScreen
        && ((uint)(ulong)GetWindowLongPtr(_hwnd, GWL_STYLE) & WS_SYSMENU) == 0;

    /// <summary>取系统菜单句柄；样式中没有 <c>WS_SYSMENU</c> 时临时补回再取。</summary>
    IntPtr GetWindowSystemMenu()
    {
        if (!IsSystemMenuStyleRemoved) return User32.GetSystemMenu(_hwnd, 0);
        uint style = (uint)(ulong)GetWindowLongPtr(_hwnd, GWL_STYLE);
        SetWindowLongPtr(_hwnd, GWL_STYLE, new IntPtr(style | WS_SYSMENU));
        IntPtr menu = User32.GetSystemMenu(_hwnd, 0);
        SetWindowLongPtr(_hwnd, GWL_STYLE, new IntPtr(style));
        return menu;
    }

    /// <summary>配置 Windows 11 系统背景材质（22H2+ <c>DWMWA_SYSTEMBACKDROP_TYPE</c> / 21H2 <c>DWMWA_MICA_EFFECT</c>）并同步 DWM 扩展框架边距与暗色模式。</summary>
    bool ApplyBackdropCore(WindowBackdrop backdrop)
    {
        if (_closed || _hwnd == IntPtr.Zero) return false;
        var mechanism = Win32WindowChromeLogic.ResolveBackdropMechanism(backdrop, SupportsSystemBackdropType, SupportsLegacyMica);
        if (backdrop != WindowBackdrop.None && mechanism == Win32BackdropMechanism.Unsupported) return false;
        if (backdrop == WindowBackdrop.None && !_hasAppliedBackdrop)
        {
            _backdrop = WindowBackdrop.None;
            ApplyDwmFrameMargins();
            return true;
        }

        ApplyDwmDarkMode();
        try
        {
            int hr;
            if (mechanism == Win32BackdropMechanism.SystemBackdropType)
            {
                int backdropType = Win32WindowChromeLogic.ResolveSystemBackdropType(backdrop);
                hr = Dwmapi.DwmSetWindowAttribute(_hwnd, DWMWA_SYSTEMBACKDROP_TYPE, &backdropType, (uint)sizeof(int));
            }
            else if (mechanism == Win32BackdropMechanism.LegacyMicaEffect)
            {
                int enable = backdrop != WindowBackdrop.None ? 1 : 0;
                hr = Dwmapi.DwmSetWindowAttribute(_hwnd, DWMWA_MICA_EFFECT, &enable, (uint)sizeof(int));
            }
            else
            {
                return false;
            }
            if (hr < 0 && backdrop != WindowBackdrop.None) return false;
            _hasAppliedBackdrop = true;
            _backdrop = backdrop;
            ApplyDwmFrameMargins();
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    int GetResizeFrameX()
    {
        int raw = Win32Platform.GetSystemMetricsForDpi(SM_CXSIZEFRAME, _dpi)
                + Win32Platform.GetSystemMetricsForDpi(SM_CXPADDEDBORDER, _dpi);
        return Math.Max(raw, ToPhysical(6, RenderScale));
    }

    int GetResizeFrameY()
    {
        int raw = Win32Platform.GetSystemMetricsForDpi(SM_CYSIZEFRAME, _dpi)
                + Win32Platform.GetSystemMetricsForDpi(SM_CXPADDEDBORDER, _dpi);
        return Math.Max(raw, ToPhysical(6, RenderScale));
    }

    static bool s_noDwmDefWindowProc;

    static bool TryDwmDefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (s_noDwmDefWindowProc) return false;
        try
        {
            IntPtr dwmResult = IntPtr.Zero;
            if (Dwmapi.DwmDefWindowProc(hwnd, msg, wParam, lParam, &dwmResult) != 0)
            {
                result = dwmResult;
                return true;
            }
            return false;
        }
        catch (DllNotFoundException)
        {
            s_noDwmDefWindowProc = true;
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            s_noDwmDefWindowProc = true;
            return false;
        }
    }

    static bool s_noEnableNonClientDpiScaling;

    static void TryEnableNonClientDpiScaling(IntPtr hwnd)
    {
        if (s_noEnableNonClientDpiScaling || hwnd == IntPtr.Zero) return;
        try { _ = User32.EnableNonClientDpiScaling(hwnd); }
        catch (EntryPointNotFoundException) { s_noEnableNonClientDpiScaling = true; }
        catch (DllNotFoundException) { s_noEnableNonClientDpiScaling = true; }
    }

    static bool TryGetMaximizedWorkArea(in RECT proposedRect, out RECT workArea, out int autoHideEdge)
    {
        workArea = default;
        autoHideEdge = 0;
        RECT queryRect = proposedRect;
        IntPtr monitor = User32.MonitorFromRect(&queryRect, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return false;
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (User32.GetMonitorInfoW(monitor, &mi) == 0) return false;
        workArea = mi.rcWork;
        if (mi.rcWork.Left == mi.rcMonitor.Left && mi.rcWork.Top == mi.rcMonitor.Top
            && mi.rcWork.Right == mi.rcMonitor.Right && mi.rcWork.Bottom == mi.rcMonitor.Bottom)
        {
            // 工作区与显示器完全重合时检测该显示器上的自动隐藏任务栏，避免最大化窗口完全盖住触发带
            autoHideEdge = DetectAutoHideTaskbarEdge(mi.rcMonitor);
        }
        return true;
    }

    static int DetectAutoHideTaskbarEdge(in RECT monitorRect)
    {
        // 按常见顺序检测：下(4) → 上(2) → 左(1) → 右(3)
        ReadOnlySpan<(uint Abe, int Code)> edges = stackalloc (uint, int)[]
        {
            (ABE_BOTTOM, 4),
            (ABE_TOP, 2),
            (ABE_LEFT, 1),
            (ABE_RIGHT, 3),
        };
        for (int i = 0; i < edges.Length; i++)
        {
            var abd = new APPBARDATA
            {
                cbSize = (uint)sizeof(APPBARDATA),
                uEdge = edges[i].Abe,
                rc = monitorRect,
            };
            if (Shell32.SHAppBarMessage(ABM_GETAUTOHIDEBAREX, &abd) != UIntPtr.Zero)
                return edges[i].Code;
        }
        return 0;
    }

    int GetMaximizedFrameInsetY()
    {
        uint dpi = _hwnd != IntPtr.Zero ? Win32Platform.GetWindowDpi(_hwnd) : _dpi;
        return Math.Max(0, Win32Platform.GetSystemMetricsForDpi(SM_CYSIZEFRAME, dpi) + Win32Platform.GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi));
    }

    IntPtr HandleNcHitTest(IntPtr hwnd, IntPtr lParam)
    {
        int screenX = (short)LoWord(lParam);
        int screenY = (short)HiWord(lParam);
        RECT windowRect;
        if (User32.GetWindowRect(hwnd, &windowRect) == 0) return IntPtr.Zero;

        var clientPt = new POINT { X = screenX, Y = screenY };
        User32.ScreenToClient(hwnd, &clientPt);
        var logical = ClientPoint(clientPt.X, clientPt.Y);

        int borderX = GetResizeFrameX();
        int borderY = GetResizeFrameY();
        int topBorderY = Math.Min(borderY, ToPhysical(5, RenderScale));
        bool maximized = User32.IsZoomed(hwnd) != 0;

        int ht = Win32WindowChromeLogic.ResolveNonClientHitTest(
            screenX,
            screenY,
            windowRect.Left,
            windowRect.Top,
            windowRect.Right,
            windowRect.Bottom,
            logical,
            _decorations,
            _resizable,
            maximized,
            borderX,
            borderY,
            topBorderY,
            NonClientHitTest);

        return ht != HTNOWHERE ? new IntPtr(ht) : IntPtr.Zero;
    }

    void OnNonClientCaptionMouseMove(IntPtr lParam)
    {
        var pt = new POINT { X = (short)LoWord(lParam), Y = (short)HiWord(lParam) };
        User32.ScreenToClient(_hwnd, &pt);
        var pos = ClientPoint(pt.X, pt.Y);
        if (!_ncTracking)
        {
            var query = new TRACKMOUSEEVENT
            {
                cbSize = (uint)sizeof(TRACKMOUSEEVENT),
                dwFlags = TME_QUERY,
                hwndTrack = _hwnd,
            };
            bool queried = User32.TrackMouseEvent(&query) != 0;
            bool sameWindow = queried && query.hwndTrack == _hwnd;
            var (shouldTrack, flags) = Win32WindowChromeLogic.ResolveNonClientLeaveTrackFlags(
                queried ? query.dwFlags : 0u,
                sameWindow);
            if (!shouldTrack)
            {
                _ncTracking = true;
            }
            else
            {
                var tme = new TRACKMOUSEEVENT
                {
                    cbSize = (uint)sizeof(TRACKMOUSEEVENT),
                    dwFlags = flags,
                    hwndTrack = _hwnd,
                    dwHoverTime = (flags & TME_HOVER) != 0 && sameWindow && query.dwHoverTime != 0
                        ? query.dwHoverTime
                        : HOVER_DEFAULT,
                };
                if (User32.TrackMouseEvent(&tme) != 0) _ncTracking = true;
            }
            if (!_tracking) RaisePointer(RawPointerEventType.Enter, PointerButtons.None, _buttons, pos);
        }
        _lastPosition = pos;
        RaisePointer(RawPointerEventType.Move, PointerButtons.None, _buttons, pos);
    }

    void EndNonClientCaptionHover()
    {
        if (!_ncTracking) return;
        _ncTracking = false;
        if (!_tracking)
            RaisePointer(RawPointerEventType.Leave, PointerButtons.None, _buttons, _lastPosition);
    }

    void OnNonClientCaptionButtonDown(IntPtr lParam)
    {
        var pt = new POINT { X = (short)LoWord(lParam), Y = (short)HiWord(lParam) };
        User32.ScreenToClient(_hwnd, &pt);
        var pos = ClientPoint(pt.X, pt.Y);
        _lastPosition = pos;
        _buttons |= PointerButtons.Left;
        if (User32.GetCapture() != _hwnd) User32.SetCapture(_hwnd);
        RaisePointer(RawPointerEventType.Down, PointerButtons.Left, _buttons, pos);
    }

    void OnNonClientCaptionButtonUp(IntPtr lParam)
    {
        var pt = new POINT { X = (short)LoWord(lParam), Y = (short)HiWord(lParam) };
        User32.ScreenToClient(_hwnd, &pt);
        var pos = ClientPoint(pt.X, pt.Y);
        _lastPosition = pos;
        _buttons &= ~PointerButtons.Left;
        try
        {
            RaisePointer(RawPointerEventType.Up, PointerButtons.Left, _buttons, pos);
        }
        finally
        {
            if (!_closed && _buttons == PointerButtons.None && User32.GetCapture() == _hwnd)
                User32.ReleaseCapture();
        }
    }

    /// <summary>用户经标题栏/系统菜单改变状态（WM_SIZE）、或平台进入/退出全屏时报告。</summary>
    void RaiseStateChangedIfNeeded()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        var state = WindowState;
        ApplyCornerPreference(state);
        if (state == _lastReportedState) return;
        _lastReportedState = state;
        (Events as IWindowStateEvents)?.OnWindowStateChanged(state);
    }

    /// <summary>用户拖动窗口或系统移动窗口时报告位置；只在逻辑坐标变化时触发。</summary>
    void RaisePositionChangedIfNeeded()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        var position = Position;
        if (_hasWindowPosition && position == _lastWindowPosition) return;
        _hasWindowPosition = true;
        _lastWindowPosition = position;
        (Events as IWindowStateEvents)?.OnPositionChanged(position);
    }

    /// <summary>WM_ACTIVATE / WM_ACTIVATEAPP 的去重激活回调。</summary>
    void RaiseActivated(bool active)
    {
        if (_hasReportedActivation && _lastActivation == active) return;
        _hasReportedActivation = true;
        _lastActivation = active;
        (Events as IWindowLifecycleEvents)?.OnActivated(active);
    }

    // ---------------------------------------------------------------- 窗口过程

    internal void Attach(IntPtr hwnd) => _hwnd = hwnd;

    internal IntPtr WndProc(uint msg, IntPtr wParam, IntPtr lParam)
    {
        // 回调里可能销毁窗口（_hwnd 随之清零），缺省处理仍使用本条消息的句柄
        var hwnd = _hwnd;
        if (msg >= WM_IME_STARTCOMPOSITION && msg <= WM_IME_COMPOSITION || msg == WM_IME_SETCONTEXT)
        {
            if (_textInput is { } ime && ime.HandleMessage(hwnd, msg, wParam, ref lParam, out var imeResult)) return imeResult;
            return User32.DefWindowProcW(hwnd, msg, wParam, lParam);
        }
        switch (msg)
        {
            case WM_NCCREATE:
                TryEnableNonClientDpiScaling(hwnd);
                break;

            case WM_PAINT:
                Paint();
                return IntPtr.Zero;

            case WM_TIMER:
                if (wParam == (IntPtr)FrameTimerId.ToUInt64())
                {
                    DisarmFrameTimer();
                    if (_inPaint) _framePending = true;
                    else if (!_closed && _hwnd != IntPtr.Zero)
                    {
                        _frameScheduled = false;
                        InvalidateForFrame();
                        if (_visible && User32.IsIconic(_hwnd) == 0)
                            User32.UpdateWindow(_hwnd);
                    }
                    return IntPtr.Zero;
                }
                break;

            case Win32Platform.WM_AWAUI_FRAME:
                // 连续动画兜底消息：不阻塞在 DwmFlush，直接安排重绘。
                if (_closed || _hwnd == IntPtr.Zero) return IntPtr.Zero;
                if (_inPaint) _framePending = true;
                else
                {
                    _frameScheduled = false;
                    InvalidateForFrame();
                    if (_visible && User32.IsIconic(_hwnd) == 0)
                        User32.UpdateWindow(_hwnd);
                }
                return IntPtr.Zero;

            case WM_NCCALCSIZE:
                if (_inBorderlessResize) return IntPtr.Zero;
                if (_extendedClientArea && !_fullScreen && lParam != IntPtr.Zero && User32.IsIconic(hwnd) == 0)
                {
                    RECT* targetRect = wParam != IntPtr.Zero
                        ? &((NCCALCSIZE_PARAMS*)lParam.ToPointer())->rgrc0
                        : (RECT*)lParam.ToPointer();
                    RECT originalRect = *targetRect;
                    IntPtr defResult = User32.DefWindowProcW(hwnd, msg, wParam, lParam);
                    if (wParam != IntPtr.Zero && defResult != IntPtr.Zero) return defResult;
                    bool maximized = User32.IsZoomed(hwnd) != 0;
                    if (maximized && TryGetMaximizedWorkArea(originalRect, out RECT workArea, out int autoHideEdge))
                    {
                        var (ml, mt, mr, mb) = Win32WindowChromeLogic.ComputeMaximizedExtendedClientRect(
                            originalRect.Left,
                            originalRect.Top,
                            originalRect.Right,
                            originalRect.Bottom,
                            workArea.Left,
                            workArea.Top,
                            workArea.Right,
                            workArea.Bottom,
                            autoHideEdge);
                        *targetRect = new RECT(ml, mt, mr, mb);
                        return IntPtr.Zero;
                    }
                    int normalTopInset = Win32WindowChromeLogic.ComputeNormalTopBorderInset(IsWindows11);
                    var (l, t, r, b) = Win32WindowChromeLogic.ComputeExtendedClientRect(
                        originalRect.Top,
                        targetRect->Left,
                        targetRect->Top,
                        targetRect->Right,
                        targetRect->Bottom,
                        maximized,
                        GetMaximizedFrameInsetY(),
                        normalTopInset);
                    *targetRect = new RECT(l, t, r, b);
                    return IntPtr.Zero;
                }
                break;

            case WM_NCHITTEST:
                if (!_fullScreen && (_extendedClientArea || NonClientHitTest is not null))
                {
                    var htResult = HandleNcHitTest(hwnd, lParam);
                    if (htResult != IntPtr.Zero) return htResult;
                }
                break;

            case WM_NCMOUSEMOVE:
            {
                IntPtr defResult;
                if (Win32WindowChromeLogic.ShouldForwardToDwmDefWindowProc(_extendedClientArea, msg)
                    && TryDwmDefWindowProc(hwnd, msg, wParam, lParam, out var dwmResult))
                {
                    defResult = dwmResult;
                }
                else
                {
                    defResult = User32.DefWindowProcW(hwnd, msg, wParam, lParam);
                }

                if (!_closed && _hwnd != IntPtr.Zero
                    && (_extendedClientArea || NonClientHitTest is not null)
                    && !ShouldIgnoreSyntheticMouseMessage())
                {
                    if (Win32WindowChromeLogic.IsCaptionButtonHit((int)(long)wParam))
                        OnNonClientCaptionMouseMove(lParam);
                    else if (_ncTracking)
                        EndNonClientCaptionHover();
                }
                return defResult;
            }

            case WM_NCMOUSEHOVER:
                if (Win32WindowChromeLogic.ShouldForwardToDwmDefWindowProc(_extendedClientArea, msg)
                    && TryDwmDefWindowProc(hwnd, msg, wParam, lParam, out var hoverDwmResult))
                {
                    return hoverDwmResult;
                }
                break;

            case WM_NCMOUSELEAVE:
            {
                IntPtr defResult;
                if (Win32WindowChromeLogic.ShouldForwardToDwmDefWindowProc(_extendedClientArea, msg)
                    && TryDwmDefWindowProc(hwnd, msg, wParam, lParam, out var dwmResult))
                {
                    defResult = dwmResult;
                }
                else
                {
                    defResult = User32.DefWindowProcW(hwnd, msg, wParam, lParam);
                }

                if (!_closed && _ncTracking)
                {
                    _ncTracking = false;
                    if (!_tracking && !ShouldIgnoreSyntheticMouseMessage())
                        RaisePointer(RawPointerEventType.Leave, PointerButtons.None, _buttons, _lastPosition);
                }
                return defResult;
            }

            case WM_NCLBUTTONDOWN:
            case WM_NCLBUTTONDBLCLK:
            {
                int ht = (int)(long)wParam;
                if ((_extendedClientArea || NonClientHitTest is not null)
                    && Win32WindowChromeLogic.IsCaptionButtonHit(ht))
                {
                    // 拦截 DefWindowProcW，防止系统在自绘标题栏上重绘旧版经典按钮或双击重复切换最大化，同时把点击转发给 UI 层。
                    if (!ShouldIgnoreSyntheticMouseMessage()) OnNonClientCaptionButtonDown(lParam);
                    return IntPtr.Zero;
                }
                if (_extendedClientArea && ht == HTSYSMENU)
                {
                    if (msg == WM_NCLBUTTONDBLCLK)
                        _ = User32.PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    else
                        _ = ShowSystemMenuAtScreenPoint((short)LoWord(lParam), (short)HiWord(lParam));
                    return IntPtr.Zero;
                }
                if (Win32WindowChromeLogic.ShouldUseBorderlessResizeWorkaround(
                        msg,
                        ht,
                        _borderless,
                        _resizable,
                        _fullScreen,
                        isMaximized: User32.IsZoomed(hwnd) != 0,
                        inBorderlessResize: _inBorderlessResize))
                {
                    return ExecuteBorderlessResizeMessage(hwnd, msg, wParam, lParam);
                }
                break;
            }

            case WM_NCRBUTTONUP:
                if (_extendedClientArea && (int)(long)wParam is HTCAPTION or HTSYSMENU)
                {
                    _ = ShowSystemMenuAtScreenPoint((short)LoWord(lParam), (short)HiWord(lParam));
                    return IntPtr.Zero;
                }
                break;

            case WM_NCLBUTTONUP:
                if ((_extendedClientArea || NonClientHitTest is not null)
                    && Win32WindowChromeLogic.IsCaptionButtonHit((int)(long)wParam))
                {
                    if (!ShouldIgnoreSyntheticMouseMessage() && (_buttons & PointerButtons.Left) != 0)
                        OnNonClientCaptionButtonUp(lParam);
                    return IntPtr.Zero;
                }
                break;

            case WM_INITMENU:
                if ((_extendedClientArea || _borderless) && wParam != IntPtr.Zero && wParam == User32.GetSystemMenu(hwnd, 0))
                    UpdateSystemMenuItems(wParam);
                break;

            case WM_DWMCOMPOSITIONCHANGED:
                _lastDarkMode = -1;
                _lastCornerPreference = -1;
                RefreshMonitorRefreshRate(force: true);
                ApplyCornerPreference(WindowState);
                ApplyDwmDarkMode();
                if (_hasAppliedBorderColor) _ = ApplyBorderColorCore(_borderColor);
                if (_hasAppliedTitleBarColor) _ = ApplyTitleBarColorCore(_titleBarColor);
                if (_hasAppliedTitleBarTextColor) _ = ApplyTitleBarTextColorCore(_titleBarTextColor);
                if (_backdrop != WindowBackdrop.None) _ = ApplyBackdropCore(_backdrop);
                else ApplyDwmFrameMargins();
                break;

            case WM_ERASEBKGND:
                // 不透明窗口的客户区都由帧覆盖，跳过擦除以免缩放时闪黑，也不污染 GPU 呈现窗口的重定向表面。
                // 玻璃帧（透明背景或 Mica / Acrylic）会透出未擦除的更新区（截图时为白色矩形），须擦成黑色：GDI 黑色的 alpha 为 0，即全透明。
                if (wParam != IntPtr.Zero && (_transparentBackground || _backdrop != WindowBackdrop.None))
                {
                    RECT rc;
                    if (User32.GetClientRect(_hwnd, &rc) != 0)
                        User32.FillRect(wParam, &rc, Gdi32.GetStockObject(BLACK_BRUSH));
                }
                return new IntPtr(1);

            case WM_MOVE:
                if (_inDisplayAffinityNudge) return IntPtr.Zero;
                RefreshMonitorRefreshRate();
                RefreshLcdText();
                RaisePositionChangedIfNeeded();
                RefreshAccessibilityGeometry();
                _nativeViewHost?.NotifyParentWindowPositionChanged();
                return IntPtr.Zero;

            case WM_SIZE:
                if (_inDisplayAffinityNudge) return IntPtr.Zero;
                // 最小化时客户区为 0×0：保留原尺寸，避免帧缓冲来回重建
                if ((int)(long)wParam != SIZE_MINIMIZED)
                {
                    bool isNestedSize = _inSizeMessage;
                    _inSizeMessage = true;
                    try
                    {
                        if (_inSizeMove && !_userResizeReported && (int)(long)wParam == SIZE_RESTORED)
                        {
                            _userResizeReported = true;
                            (Events as IWindowUserResizeEvents)?.OnUserResize();
                        }
                        _clientPx = new PixelSize(LoWord(lParam), HiWord(lParam));
                        RefreshLcdText();
                        bool resized = CheckResize();
                        RaisePositionChangedIfNeeded();
                        RefreshAccessibilityGeometry();
                        _nativeViewHost?.NotifyParentWindowPositionChanged();
                        RaiseStateChangedIfNeeded();
                        if (_pendingDisplayAffinityGeometryNudge && !_inSizeMove && !_inBorderlessResize && !_clientPx.IsEmpty)
                            SchedulePendingDisplayAffinityNudge();
                        if (Win32ResizePresentationLogic.ShouldPresentSynchronously(
                                sizeChanged: resized,
                                isInteractiveResize: _inSizeMove || _inBorderlessResize,
                                isNestedSizeMessage: isNestedSize,
                                isInPaint: _inPaint,
                                isClosed: _closed,
                                isVisible: _visible,
                                hasHandle: _hwnd != IntPtr.Zero,
                                hasNonEmptyClientArea: !_clientPx.IsEmpty,
                                hasEvents: Events is not null))
                        {
                            // 交互式拖拽缩放期间，高频率鼠标移动会占满模态消息循环导致低优先级 WM_PAINT/WM_TIMER 饥饿。
                            // 在确认非重入后先清除节流定时器并标脏客户区，再经 UpdateWindow 同步直达 WM_PAINT -> Paint()，
                            // 让新尺寸布局与后备缓冲在 WM_SIZE 返回前立即呈现，同时复用 Paint() 的重入保护与 BeginPaint/EndPaint 契约。
                            DisarmFrameTimer();
                            _selfFrameInvalidate = false;
                            User32.InvalidateRect(_hwnd, null, 0);
                            User32.UpdateWindow(_hwnd);
                        }
                    }
                    finally
                    {
                        if (!isNestedSize) _inSizeMessage = false;
                    }
                }
                else
                {
                    RaiseStateChangedIfNeeded();
                }
                return IntPtr.Zero;

            case WM_ENTERSIZEMOVE:
                _inSizeMove = true;
                _userResizeReported = false;
                return IntPtr.Zero;

            case WM_EXITSIZEMOVE:
                _inSizeMove = false;
                if (_pendingDisplayAffinityGeometryNudge && !_clientPx.IsEmpty)
                    SchedulePendingDisplayAffinityNudge();
                return IntPtr.Zero;

            case WM_SHOWWINDOW:
                if ((long)wParam != 0)
                {
                    RaisePositionChangedIfNeeded();
                    RefreshAccessibilityGeometry();
                    if (_pendingDisplayAffinityGeometryNudge)
                        SchedulePendingDisplayAffinityNudge();
                }
                break;

            case WM_ACTIVATE:
            {
                bool active = LoWord(wParam) != WA_INACTIVE;
                RaiseActivated(active);
                (Events as IWindowLifecycleEvents)?.OnLifecycle(active ? AppLifecycle.Active : AppLifecycle.Inactive);
                if (active) _textInput?.EnsureContextAssociated();
                RaisePositionChangedIfNeeded();
                break;
            }

            case WM_ACTIVATEAPP:
            {
                bool appActive = (long)wParam != 0;
                if (appActive) RefreshLcdText(refreshSettings: true);
                RaiseActivated(appActive);
                (Events as IWindowLifecycleEvents)?.OnLifecycle(appActive ? AppLifecycle.Foreground : AppLifecycle.Background);
                if (appActive) _textInput?.EnsureContextAssociated();
                break;
            }

            case WM_GETMINMAXINFO:
                ApplyMinMaxInfo((MINMAXINFO*)lParam.ToPointer());
                return IntPtr.Zero;

            case WM_DISPLAYCHANGE:
                _platform.RefreshScreens();
                RefreshMonitorRefreshRate(force: true);
                RefreshLcdText(refreshSettings: true);
                return IntPtr.Zero;

            case WM_DPICHANGED:
            {
                if (_inDisplayAffinityNudge) return IntPtr.Zero;
                uint newDpi = (uint)LoWord(wParam); // LOWORD = X 轴 DPI，HIWORD = Y 轴 DPI（二者相同）
                if (newDpi != 0) _dpi = newDpi;
                if (!Win32DpiBoundsLogic.ShouldApplySuggestedRectOnDpiChanged(_applyingInitialBounds))
                {
                    if (newDpi != 0) _initialBoundsDpiFromMessage = newDpi;
                    return IntPtr.Zero;
                }
                var suggested = (RECT*)lParam.ToPointer();
                if (suggested != null)
                {
                    User32.SetWindowPos(_hwnd, IntPtr.Zero, suggested->Left, suggested->Top, suggested->Width, suggested->Height,
                        SWP_NOZORDER | SWP_NOACTIVATE);
                }
                UpdateClientSize();
                RefreshMonitorRefreshRate(force: true);
                RefreshLcdText(refreshSettings: true);
                CheckResize();
                RaisePositionChangedIfNeeded();
                RefreshAccessibilityGeometry();
                _nativeViewHost?.NotifyParentWindowPositionChanged();
                RequestFrame();
                return IntPtr.Zero;
            }

            case WM_SETCURSOR:
            {
                int ht = (short)LoWord(lParam);
                if (ht == HTCLIENT)
                {
                    if (_nativeViewHost is { HasCompositionSlots: true } && _nativeViewHost.TryGetHoverCursor(out var embeddedCursor))
                    {
                        User32.SetCursor(embeddedCursor);
                        return new IntPtr(1);
                    }
                    User32.SetCursor(_cursor);
                    return new IntPtr(1);
                }
                if (Win32WindowChromeLogic.ShouldResolveBorderlessResizeCursor(
                        ht,
                        _borderless,
                        _resizable,
                        _fullScreen,
                        isMaximized: User32.IsZoomed(hwnd) != 0,
                        out var resizeCursor))
                {
                    User32.SetCursor(LoadCursor(resizeCursor));
                    return new IntPtr(1);
                }
                break;
            }

            case WM_MOUSEACTIVATE:
                if (!_canActivate) return new IntPtr(MA_NOACTIVATE);
                break;

            case WM_POINTERUPDATE:
            case WM_POINTERDOWN:
            case WM_POINTERUP:
            case WM_POINTERENTER:
            case WM_POINTERLEAVE:
            case WM_POINTERCAPTURECHANGED:
                // 处理触摸 / 笔时必须返回 0：DefWindowProc 会把未处理的 WM_POINTER 再转成鼠标消息（重复输入）
                if (OnPointerMessage(msg, wParam, lParam)) return IntPtr.Zero;
                break;

            case WM_POINTERWHEEL:
            case WM_POINTERHWHEEL:
                if (OnPointerWheel(msg == WM_POINTERHWHEEL, wParam, lParam)) return IntPtr.Zero;
                break;

            case DM_POINTERHITTEST:
                if (OnDirectManipulationHitTest(wParam)) return IntPtr.Zero;
                break;

            case WM_MOUSEMOVE:
                if (!ShouldIgnoreSyntheticMouseMessage())
                {
                    if (TryDispatchCompositionMouse(msg, wParam, lParam, out _)) return IntPtr.Zero;
                    OnMouseMove(wParam, lParam);
                }
                return IntPtr.Zero;

            case WM_MOUSELEAVE:
                _nativeViewHost?.HandleMouseLeave();
                if (!_tracking) return IntPtr.Zero; // 已在释放捕获时处理过
                _tracking = false;
                if (!_ncTracking && !ShouldIgnoreSyntheticMouseMessage()) RaisePointer(RawPointerEventType.Leave, PointerButtons.None, _buttons, _lastPosition);
                return IntPtr.Zero;

            case WM_LBUTTONDOWN:
                if (!ShouldIgnoreSyntheticMouseMessage() && !TryDispatchCompositionMouse(msg, wParam, lParam, out _))
                    OnButton(true, PointerButtons.Left, wParam, lParam);
                return IntPtr.Zero;
            case WM_LBUTTONUP:
                if (!ShouldIgnoreSyntheticMouseMessage() && !TryDispatchCompositionMouse(msg, wParam, lParam, out _))
                    OnButton(false, PointerButtons.Left, wParam, lParam);
                return IntPtr.Zero;
            case WM_RBUTTONDOWN:
                if (!ShouldIgnoreSyntheticMouseMessage() && !TryDispatchCompositionMouse(msg, wParam, lParam, out _))
                    OnButton(true, PointerButtons.Right, wParam, lParam);
                return IntPtr.Zero;
            case WM_RBUTTONUP:
                if (!ShouldIgnoreSyntheticMouseMessage() && !TryDispatchCompositionMouse(msg, wParam, lParam, out _))
                    OnButton(false, PointerButtons.Right, wParam, lParam);
                return IntPtr.Zero;
            case WM_MBUTTONDOWN:
                if (!ShouldIgnoreSyntheticMouseMessage() && !TryDispatchCompositionMouse(msg, wParam, lParam, out _))
                    OnButton(true, PointerButtons.Middle, wParam, lParam);
                return IntPtr.Zero;
            case WM_MBUTTONUP:
                if (!ShouldIgnoreSyntheticMouseMessage() && !TryDispatchCompositionMouse(msg, wParam, lParam, out _))
                    OnButton(false, PointerButtons.Middle, wParam, lParam);
                return IntPtr.Zero;
            case WM_XBUTTONDOWN:
            case WM_XBUTTONUP:
            {
                if (!ShouldIgnoreSyntheticMouseMessage())
                {
                    if (TryDispatchCompositionMouse(msg, wParam, lParam, out var compResult)) return compResult;
                    int which = HiWord(wParam); // GET_XBUTTON_WPARAM
                    var button = which == XBUTTON1 ? PointerButtons.X1 : which == XBUTTON2 ? PointerButtons.X2 : PointerButtons.None;
                    if (button != PointerButtons.None) OnButton(msg == WM_XBUTTONDOWN, button, wParam, lParam);
                }
                return new IntPtr(1); // 文档要求 X 按钮消息返回 TRUE
            }

            case WM_MOUSEWHEEL:
            case WM_MOUSEHWHEEL:
                if (!ShouldIgnoreSyntheticMouseMessage() && !TryDispatchCompositionMouse(msg, wParam, lParam, out _))
                    OnWheel(msg == WM_MOUSEHWHEEL, wParam, lParam);
                return IntPtr.Zero;

            case WM_SETTINGCHANGE:
                // 外观（ImmersiveColorSet）、辅助功能与滚轮行数等系统设置变化
                _platform.RefreshPreferences();
                ApplyDwmDarkMode(refreshFrame: _theme == WindowTheme.System);
                _platform.SettingsOrNull?.Refresh();
                if ((uint)(long)wParam is SPI_SETWHEELSCROLLLINES or SPI_SETWHEELSCROLLCHARS) _wheelSettingsRead = false;
                if ((uint)(long)wParam == SPI_SETWORKAREA) _platform.RefreshScreens();
                RefreshLcdText(refreshSettings: true);
                return User32.DefWindowProcW(hwnd, msg, wParam, lParam);

            case WM_SYSCOLORCHANGE:
                _platform.SettingsOrNull?.Refresh();
                break;

            case WM_DWMCOLORIZATIONCOLORCHANGED:
                _platform.SettingsOrNull?.Refresh();
                return IntPtr.Zero;

            case WM_COMMAND:
                // 菜单命令（HIWORD = 0）；其余（控件 / 加速键通知）交给系统
                if (HiWord(wParam) == 0 && _menuBar is not null && _menuBar.HandleCommand(LoWord(wParam))) return IntPtr.Zero;
                break;

            case WM_SYSCOMMAND:
                // 无原生菜单栏时拦截单按 Alt（SC_KEYMENU, lParam == 0），避免进入不可见的系统菜单循环导致输入框丢失首个字符（#262）；
                // 保留 Alt+Space（lParam == ' '）、Alt+F4（SC_CLOSE）、原生菜单栏以及任务栏最小化/还原。
                if (Win32WindowChromeLogic.ShouldSuppressSysCommandKeyMenu((uint)(long)wParam, lParam, _menuBar is { HasMenu: true }))
                    return IntPtr.Zero;
                if (Win32WindowChromeLogic.ShouldUseBorderlessSysCommandSizeWorkaround(
                        (uint)(long)wParam,
                        _borderless,
                        _resizable,
                        _fullScreen,
                        isMaximized: User32.IsZoomed(hwnd) != 0,
                        inBorderlessResize: _inBorderlessResize))
                {
                    return ExecuteBorderlessResizeMessage(hwnd, msg, wParam, lParam);
                }
                break;

            case WM_THEMECHANGED:
                _platform.RefreshPreferences();
                ApplyDwmDarkMode(refreshFrame: _theme == WindowTheme.System);
                break;

            case WM_CAPTURECHANGED:
                _nativeViewHost?.HandleCaptureChanged(lParam);
                // 捕获被其他窗口夺走（如弹出菜单、Alt+Tab）且仍有按键按下：取消当前指针序列
                if (lParam != _hwnd && _buttons != PointerButtons.None)
                {
                    _buttons = PointerButtons.None;
                    RaisePointer(RawPointerEventType.Cancel, PointerButtons.None, PointerButtons.None, _lastPosition);
                }
                return IntPtr.Zero;

            case WM_KEYDOWN:
            case WM_KEYUP:
            case WM_SYSKEYDOWN:
            case WM_SYSKEYUP:
                if (msg == WM_KEYDOWN || msg == WM_KEYUP) _imeCharFilter.Reset();
                OnKey(msg, wParam, lParam);
                // WM_SYS* 交给系统处理 Alt+F4、Alt+空格 等
                if (msg == WM_SYSKEYDOWN || msg == WM_SYSKEYUP) break;
                return IntPtr.Zero;

            case WM_CHAR:
                // 组合中的 WM_CHAR（拼音等）与结果串的重复投递不交给客户端
                if (!ShouldIgnoreChar((char)((long)wParam & 0xFFFF))) OnChar(wParam, lParam);
                return IntPtr.Zero;

            case WM_IME_CHAR:
                // 输入法的字符已经由 WM_IME_COMPOSITION / WM_CHAR 处理；交给 DefWindowProc 会再生成一个 WM_CHAR
                return IntPtr.Zero;

            case WM_INPUTLANGCHANGE:
                // 切换输入语言：丢弃半个代理对与待丢弃的 WM_CHAR，并清除旧布局残留的死键
                ResetInputState();
                var langResult = User32.DefWindowProcW(hwnd, msg, wParam, lParam);
                _textInput?.EnsureContextAssociated();
                return langResult;

            case WM_SYSCHAR:
                // 去掉 WS_SYSMENU 后 DefWindowProc 不再响应 Alt+空格，需自行弹出系统菜单
                if ((long)wParam == ' ' && IsSystemMenuStyleRemoved)
                {
                    _ = ShowSystemMenu(new Point(0, 0));
                    return IntPtr.Zero;
                }
                // 有菜单栏时把 Alt+字母 交给 DefWindowProc 匹配助记符；
                // 没有菜单可匹配时，交给系统只会响起提示音（仅 Alt+空格 保留给系统菜单）
                if (_menuBar is { HasMenu: true }) break;
                if ((long)wParam == ' ') break;
                return IntPtr.Zero;

            case WM_SETFOCUS:
                Events?.OnFocusChanged(true);
                _textInput?.EnsureContextAssociated();
                _accessibility?.OnWindowFocusChanged(true);
                _nativeViewHost?.HandleWindowFocusChanged(true);
                return IntPtr.Zero;

            case WM_KILLFOCUS:
                _chars.Reset();
                _imeCharFilter.Reset();
                _directManipulation?.OnFocusLost();
                _nativeViewHost?.HandleWindowFocusChanged(false);
                Events?.OnFocusChanged(false);
                _accessibility?.OnWindowFocusChanged(false);
                return IntPtr.Zero;

            case Win32UiaConstants.WmGetObject:
                // UIA 根对象：把 COM provider 交给系统；其他对象（MSAA）仍走 DefWindowProc。
                if (_accessibility is not null && Win32AccessibilityBridge.IsRootObjectRequest(lParam))
                {
                    var accessibilityResult = _accessibility.HandleGetObject(hwnd, wParam, lParam);
                    if (accessibilityResult != IntPtr.Zero) return accessibilityResult;
                }
                break;

            case WM_CLOSE:
                // 用户点击关闭按钮 / Alt+F4：询问框架，同意后先释放低层模态锁再销毁窗口
                if (Events?.OnCloseRequested() != false)
                {
                    ReleaseLowLevelModalBlock();
                    User32.DestroyWindow(_hwnd);
                }
                return IntPtr.Zero;

            case WM_DESTROY:
                OnDestroyed();
                return IntPtr.Zero;

            case WM_NCDESTROY:
            {
                var result = User32.DefWindowProcW(hwnd, msg, wParam, lParam);
                _platform.Unregister(hwnd);
                _hwnd = IntPtr.Zero;
                return result;
            }
        }
        return User32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    void Paint()
    {
        if (_inPaint)
        {
            // 重入 WM_PAINT（例如帧内 COM/TSF/UIA/OLE 调用进入 STA 模态循环）：
            // 验证当前更新区域防止嵌套消息循环空转，标记 _framePending 由外层帧末尾补绘，绝不破坏外层 _inPaint 状态。
            _framePending = true;
            if (_hwnd != IntPtr.Zero)
            {
                PAINTSTRUCT nestedPs;
                var nestedHdc = User32.BeginPaint(_hwnd, &nestedPs);
                if (nestedHdc != IntPtr.Zero)
                {
                    if (!_surface.IsGpuPresented) _surface.Blit(nestedHdc, &nestedPs.rcPaint, SoftwareBlitOrigin.ReentrantPaint);
                    User32.EndPaint(_hwnd, &nestedPs);
                }
            }
            ReportReentrantPaintDiagnostic();
            return;
        }

        _frameScheduled = false;
        DisarmFrameTimer();
        long scheduledDueTicks = _lastFrameDueTicks;
        long paintStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        _lastPaintTimestamp = paintStartTicks;

        // 在进入 OnFrame 之前先经 BeginPaint/EndPaint 消费并验证本次更新区域（且不跨越 DXGI Present 持有 GDI HDC）：
        // 即使 OnFrame 内部触发了 STA COM/TSF/UIA 消息泵，窗口也不再残留脏区域，不会重复派发重入 WM_PAINT。
        RECT paintRect = default;
        bool hasPaintRect = false;
        if (_hwnd != IntPtr.Zero)
        {
            PAINTSTRUCT ps;
            var hdc = User32.BeginPaint(_hwnd, &ps);
            if (hdc != IntPtr.Zero)
            {
                paintRect = ps.rcPaint;
                hasPaintRect = true;
                User32.EndPaint(_hwnd, &ps);
            }
        }

        bool selfFrameInvalidate = _selfFrameInvalidate;
        _selfFrameInvalidate = false;
        _surface.ResetFramePresented();
        _inPaint = true;
        bool presented = false;
        try
        {
            // ShowWindow can synchronously paint, so refresh the HWND geometry here, before
            // OnResized sizes the render target and before the first frame reaches DXGI.
            if (!_syncedFirstVisiblePaint && _shown && _visible && User32.IsIconic(_hwnd) == 0)
            {
                _dpi = Win32Platform.GetWindowDpi(_hwnd);
                UpdateClientSize();
                RefreshLcdText();
                _syncedFirstVisiblePaint = !_clientPx.IsEmpty;
            }
            CheckResize();
            _directManipulation?.Update();
            Events?.OnFrame(_platform.Clock.Elapsed);
        }
        finally
        {
            _inPaint = false;
            presented = _surface.ConsumeFramePresented();
            if (!_closed && _hwnd != IntPtr.Zero && !_surface.IsGpuPresented)
            {
                _surface.ConsumePendingBlit(out bool fullBlit, out var surfaceDamage);
                var hdc = User32.GetDC(_hwnd);
                if (hdc != IntPtr.Zero)
                {
                    // 软件渲染：按 LockForUpdate 累积的精确设备像素损伤与窗口真实暴露区域求并后 BitBlt；
                    // 仅由本类 InvalidateForFrame 注入的 1×1 唤醒区不扩大损伤包围盒。
                    bool selfTinyOnly = selfFrameInvalidate && hasPaintRect
                        && paintRect.Left == 0 && paintRect.Top == 0 && paintRect.Right <= 1 && paintRect.Bottom <= 1;
                    if (fullBlit || (!presented && !hasPaintRect))
                    {
                        _surface.Blit(hdc, null);
                    }
                    else
                    {
                        RECT rc = default;
                        bool hasRc = false;
                        if (hasPaintRect && !selfTinyOnly && paintRect.Right > paintRect.Left && paintRect.Bottom > paintRect.Top)
                        {
                            rc = paintRect;
                            hasRc = true;
                        }
                        if (!surfaceDamage.IsEmpty)
                        {
                            var dr = new RECT(surfaceDamage.X, surfaceDamage.Y, surfaceDamage.Right, surfaceDamage.Bottom);
                            rc = hasRc
                                ? new RECT(Math.Min(rc.Left, dr.Left), Math.Min(rc.Top, dr.Top), Math.Max(rc.Right, dr.Right), Math.Max(rc.Bottom, dr.Bottom))
                                : dr;
                            hasRc = true;
                        }
                        if (hasRc) _surface.Blit(hdc, &rc);
                        else if (!_surface.HasRenderedBitmap) _surface.Blit(hdc, hasPaintRect ? &paintRect : null);
                        else _surface.ResetSoftwareTiming();
                    }
                    User32.ReleaseDC(_hwnd, hdc);
                }
                else
                {
                    _surface.ResetSoftwareTiming();
                }
            }
        }

        if (!_dropTargetAttempted && !_closed)
        {
            _platform.Dispatcher.Post(TryRegisterDropTarget);
        }
        if (!_directManipulationAttempted && !_closed)
        {
            _platform.Dispatcher.Post(TryInitDirectManipulation);
        }

        if (_directManipulation is { NeedsUpdate: true } && !_closed)
        {
            _framePending = true;
        }

        if (_pendingDisplayAffinityGeometryNudge && !_closed && _hwnd != IntPtr.Zero
            && _visible && !_clientPx.IsEmpty && User32.IsIconic(_hwnd) == 0 && !_inSizeMove && !_inBorderlessResize)
        {
            SchedulePendingDisplayAffinityNudge();
        }

        if (_framePending && !_closed && _hwnd != IntPtr.Zero)
        {
            _framePending = false;
            // 连续动画按当前显示器刷新率做无漂移锁相调度，并由 Win32Platform.Run() 的高精度 WaitableTimer + 反饥饿循环驱动；
            // 同时在窗口可见时挂接 WM_TIMER 作为模态循环兜底（不阻塞在 DwmFlush，避免虚拟显卡/混合刷新率显示器卡死）。
            long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            long nextDueTicks = Win32FramePacingLogic.ComputeNextFrameDueTicks(
                paintStartTicks, nowTicks, scheduledDueTicks, FrameIntervalTicks);
            ArmScheduledFrame(nextDueTicks, nowTicks);
        }
        else if (!_frameScheduled)
        {
            _lastFrameDueTicks = 0;
        }
    }

    void ReportReentrantPaintDiagnostic()
    {
        if (_reentrantPaintLogCount >= 5) return;
        _reentrantPaintLogCount++;
        try
        {
            var logPath = Environment.GetEnvironmentVariable("AWAUI_WIN32_LOG");
            if (!string.IsNullOrWhiteSpace(logPath))
            {
                System.IO.File.AppendAllText(logPath,
                    $"[{DateTime.UtcNow:O}] [AwAUI.Win32] Guarded re-entrant WM_PAINT (#{_reentrantPaintLogCount}):{Environment.NewLine}{Environment.StackTrace}{Environment.NewLine}");
            }
        }
        catch { }
    }

    void DisarmFrameTimer()
    {
        if (!_frameTimerArmed || _hwnd == IntPtr.Zero) return;
        _frameTimerArmed = false;
        User32.KillTimer(_hwnd, FrameTimerId);
    }

    /// <summary>绘制回调之外渲染完成（例如框架主动渲染）时立即呈现，不再触发 OnFrame。</summary>
    internal void PresentOutsidePaint()
    {
        if (_inPaint || _closed || _hwnd == IntPtr.Zero) return;
        _surface.ConsumePendingBlit(out bool fullBlit, out var surfaceDamage);
        if (!fullBlit && surfaceDamage.IsEmpty)
        {
            _surface.ResetSoftwareTiming();
            return;
        }
        var hdc = User32.GetDC(_hwnd);
        if (hdc == IntPtr.Zero)
        {
            _surface.ResetSoftwareTiming();
            return;
        }
        if (fullBlit)
        {
            _surface.Blit(hdc, null, SoftwareBlitOrigin.OutsidePaint);
        }
        else
        {
            var rc = new RECT(surfaceDamage.X, surfaceDamage.Y, surfaceDamage.Right, surfaceDamage.Bottom);
            _surface.Blit(hdc, &rc, SoftwareBlitOrigin.OutsidePaint);
        }
        User32.ReleaseDC(_hwnd, hdc);
    }

    void OnDestroyed()
    {
        if (_closed) return;
        DisarmFrameTimer();
        _closed = true;
        _inSizeMove = false;
        _inBorderlessResize = false;
        _pendingDisplayAffinityGeometryNudge = false;
        _displayAffinityNudgePosted = false;
        _inDisplayAffinityNudge = false;
        _nudgeTargetWidth = 0;
        _nudgeTargetHeight = 0;
        _framePending = false;
        _frameScheduled = false;
        _lastFrameDueTicks = 0;
        _buttons = PointerButtons.None;
        _tracking = false;
        _ncTracking = false;
        // 窗口销毁前解除输入法关联并销毁自建的输入上下文
        _textInput?.Release(_hwnd);
        // DirectManipulation 必须在窗口销毁与 OLE 反初始化之前释放
        if (_directManipulation is not null)
        {
            _directManipulation.Dispose();
            _directManipulation = null;
        }
        // OLE 拖放目标必须在窗口销毁前注销
        if (_dropTarget is not null)
        {
            try { Ole32.RevokeDragDrop(_hwnd); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
            _dropTarget.Dispose();
            _dropTarget = null;
        }
        _menuBar?.Dispose();
        _menuBar = null;
        // 模态结束：恢复所有者并把它带回前台（兜底路径：OS 直接销毁窗口时）
        ReleaseLowLevelModalBlock();
        // 无障碍桥先断开 UIA，再释放 provider 引用
        _accessibility?.Dispose();
        _accessibility = null;
        DestroyIcons(_windowIconBig, _windowIconSmall);
        _windowIconBig = IntPtr.Zero;
        _windowIconSmall = IntPtr.Zero;
        // 窗口销毁前先摘除所有原生/合成子视图，再通知框架关闭并销毁视觉树宿主
        _nativeViewHost?.DisposeAll();
        try
        {
            Events?.OnClosed();
        }
        finally
        {
            _compositionHost?.Dispose();
            _compositionHost = null;
            _surface.Dispose();
            _platform.OnWindowClosed(this);
        }
    }

    // ---------------------------------------------------------------- 输入

    static int LoWord(IntPtr value) => (int)((long)value & 0xFFFF);
    static int HiWord(IntPtr value) => (int)(((long)value >> 16) & 0xFFFF);

    /// <summary>GET_X_LPARAM / GET_Y_LPARAM：多显示器下可为负，必须按有符号 16 位解释。</summary>
    Point ClientPoint(int x, int y)
    {
        double scale = RenderScale;
        return new Point((float)(x / scale), (float)(y / scale));
    }

    Point PositionFromLParam(IntPtr lParam) => ClientPoint((short)LoWord(lParam), (short)HiWord(lParam));

    /// <summary>物理像素坐标是否在客户区内（捕获期间指针可在窗口外）。</summary>
    bool IsInsideClient(IntPtr lParam)
    {
        int x = (short)LoWord(lParam), y = (short)HiWord(lParam);
        return x >= 0 && y >= 0 && x < _clientPx.Width && y < _clientPx.Height;
    }

    void StopTracking()
    {
        var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME_CANCEL | TME_LEAVE, hwndTrack = _hwnd };
        User32.TrackMouseEvent(&tme);
        _tracking = false;
    }

    static PointerButtons ButtonsFromMk(int mk)
    {
        var b = PointerButtons.None;
        if ((mk & MK_LBUTTON) != 0) b |= PointerButtons.Left;
        if ((mk & MK_RBUTTON) != 0) b |= PointerButtons.Right;
        if ((mk & MK_MBUTTON) != 0) b |= PointerButtons.Middle;
        if ((mk & MK_XBUTTON1) != 0) b |= PointerButtons.X1;
        if ((mk & MK_XBUTTON2) != 0) b |= PointerButtons.X2;
        return b;
    }

    static TimeSpan MessageTime() => TimeSpan.FromMilliseconds((uint)User32.GetMessageTime());

    void RaisePointer(RawPointerEventType type, PointerButtons changed, PointerButtons buttons, Point position, float dx = 0, float dy = 0)
    {
        var events = Events;
        if (events == null) return;
        float pressure = type == RawPointerEventType.Wheel || (type == RawPointerEventType.Move && buttons == PointerButtons.None) ? 0f : 0.5f;
        events.OnPointer(new RawPointerEvent(type, PointerType.Mouse, 0, position, changed, buttons, KeyMap.Modifiers(),
            MessageTime(), pressure, dx, dy, preciseWheel: false));
    }

    /// <summary>触摸 / 笔经 WM_POINTER 处理之后，仅在 500ms 窗口内忽略系统为旧应用合成的鼠标消息（防止远程桌面 / 虚拟屏驱动永久屏蔽鼠标输入）。</summary>
    bool ShouldIgnoreSyntheticMouseMessage()
    {
        long last = _lastNonMousePointerTicks;
        if (last == 0) return false;
        if (_activePointerContacts.Count == 0 && (System.Diagnostics.Stopwatch.GetTimestamp() - last) > SyntheticMouseSuppressWindowTicks)
            return false;
        return Win32Pointer.IsSyntheticTouchOrPenMouseMessage(User32.GetMessageExtraInfo().ToInt64());
    }

    static bool TryGetPointerInfo(uint pointerId, out POINTER_INFO info)
    {
        POINTER_INFO value = default;
        bool result;
        try { result = User32.GetPointerInfo(pointerId, &value) != 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { result = false; }
        info = value;
        return result;
    }

    /// <summary>读取触摸 / 笔的压感并归一；设备不报告压感时用接触的 0.5 约定，悬停与抬起为 0。</summary>
    static float ReadPointerPressure(uint pointerId, uint pointerType, bool inContact)
    {
        uint raw = 0;
        bool valid = false;
        try
        {
            if (pointerType == Win32Pointer.TypePen)
            {
                POINTER_PEN_INFO pen;
                if (User32.GetPointerPenInfo(pointerId, &pen) != 0)
                {
                    raw = pen.pressure;
                    valid = (pen.penMask & Win32Pointer.MaskPressure) != 0;
                }
            }
            else if (pointerType == Win32Pointer.TypeTouch)
            {
                POINTER_TOUCH_INFO touch;
                if (User32.GetPointerTouchInfo(pointerId, &touch) != 0)
                {
                    raw = touch.pressure;
                    valid = (touch.touchMask & Win32Pointer.MaskPressure) != 0;
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            raw = 0;
            valid = false;
        }
        return Win32Pointer.NormalizePressure(raw, valid, inContact);
    }

    static TimeSpan PointerTimestamp(uint milliseconds) =>
        milliseconds != 0 ? TimeSpan.FromMilliseconds(milliseconds) : MessageTime();

    /// <summary>把 WM_POINTER lParam 的物理屏幕坐标换算成客户区逻辑像素。</summary>
    Point PointerPositionFromLParam(IntPtr lParam)
    {
        var pt = new POINT { X = (short)LoWord(lParam), Y = (short)HiWord(lParam) };
        return PointerPositionFromScreenPoint(pt);
    }

    /// <summary>把 POINTER_INFO 里的物理屏幕坐标换算成客户区逻辑像素。</summary>
    Point PointerPositionFromScreenPoint(POINT pt)
    {
        User32.ScreenToClient(_hwnd, &pt);
        return ClientPoint(pt.X, pt.Y);
    }

    bool TryDispatchCompositionMouse(uint msg, IntPtr wParam, IntPtr lParam, out IntPtr lResult)
    {
        lResult = IntPtr.Zero;
        if (_nativeViewHost is not { HasCompositionSlots: true } host)
            return false;

        // 指针在合成子视图内移动时仍须保持 TME_LEAVE，避免直接从窗口边缘滑出时漏掉 WM_MOUSELEAVE。
        if (msg == WM_MOUSEMOVE && !_tracking && IsInsideClient(lParam))
        {
            var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME_LEAVE, hwndTrack = _hwnd };
            if (User32.TrackMouseEvent(&tme) != 0) _tracking = true;
        }

        bool handled = host.TryDispatchMouseMessage(msg, wParam, lParam, _buttons, out bool enteredFromHost, out lResult);
        if (enteredFromHost && _tracking && !_ncTracking)
        {
            // 鼠标从自绘区域进入合成子视图：补发 Leave 让 AwAUI 按钮/浮层立即清除 :hover。
            RaisePointer(RawPointerEventType.Leave, PointerButtons.None, _buttons, _lastPosition);
        }
        return handled;
    }

    /// <summary>
    /// 处理触摸 / 笔的 WM_POINTER*。PT_MOUSE 默认不进 WM_POINTER（除非应用启用 EnableMouseInPointer，本后端不启用），
    /// 即使收到也交还 DefWindowProc 走既有鼠标路径；PT_TOUCHPAD 的原始触点不是屏幕坐标，不作为触摸点派发。
    /// 返回 false 表示应由 DefWindowProc 生成兼容鼠标消息。
    /// </summary>
    bool OnPointerMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        uint pointerId = (uint)LoWord(wParam); // GET_POINTERID_WPARAM
        if (!TryGetPointerInfo(pointerId, out var info)) return false;
        // 精密触控板的原始触点坐标在触控板设备空间而不是屏幕空间：吞掉以免 DefWindowProc 误合成鼠标，
        // 其滚动由 WM_POINTERWHEEL/HWHEEL 路径处理；触点手势识别（pinch/rotate）需要 InteractionContext，超出本层。
        if (info.pointerType == Win32Pointer.TypeTouchpad) return true;
        if (!Win32Pointer.IsContactDevice(info.pointerType)) return false;

        if (_nativeViewHost is { HasCompositionSlots: true } host
            && host.TryDispatchPointerMessage(msg, pointerId, in info))
        {
            _lastNonMousePointerTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            return true;
        }

        if (!Win32Pointer.TryMapEventType(msg, info.pointerFlags, out var type)) return true;

        bool wasInContact = _activePointerContacts.Contains(pointerId);
        // POINTERCAPTURECHANGED 在每次隐式捕获结束后也会到来；只有仍被跟踪的触点才真正取消
        if (msg == WM_POINTERCAPTURECHANGED && !wasInContact) return true;

        bool inContact = (info.pointerFlags & Win32Pointer.FlagInContact) != 0;
        // WM_POINTERCAPTURECHANGED 的 lParam 是接管捕获的 HWND 而不是坐标；该消息没有新位置，
        // GetPointerInfo 返回的是捕获丢失前最后一份 POINTER_INFO
        var position = msg == WM_POINTERCAPTURECHANGED ? PointerPositionFromScreenPoint(info.ptPixelLocation) : PointerPositionFromLParam(lParam);
        var buttons = Win32Pointer.ButtonsFromFlags(info.pointerFlags);
        var changed = Win32Pointer.ChangedButton(info.ButtonChangeType, type);
        float pressure = ReadPointerPressure(pointerId, info.pointerType, inContact);
        var device = Win32Pointer.MapDevice(info.pointerType);
        _lastNonMousePointerTicks = System.Diagnostics.Stopwatch.GetTimestamp();

        if (type == RawPointerEventType.Down) _activePointerContacts.Add(pointerId);
        else if (type is RawPointerEventType.Up or RawPointerEventType.Cancel) _activePointerContacts.Remove(pointerId);
        Events?.OnPointer(new RawPointerEvent(type, device, pointerId, position, changed, buttons, KeyMap.Modifiers(),
            PointerTimestamp(info.dwTime), pressure));
        return true;
    }

    /// <summary>
    /// DM_POINTERHITTEST：仅把精密触控板（PT_TOUCHPAD）触点交给 DirectManipulation 接管，
    /// 触摸屏与手写笔继续走原生 WM_POINTER* 路径，保证多点触摸识别器不受影响。
    /// </summary>
    bool OnDirectManipulationHitTest(IntPtr wParam)
    {
        uint pointerId = (uint)LoWord(wParam);
        if (!TryGetPointerInfo(pointerId, out var info)) return false;
        if (info.pointerType != Win32Pointer.TypeTouchpad) return false;
        // 光标落在合成 WebView 上方时不绑定 AwAUI DirectManipulation，让精密触控板回落高分辨率滚轮再转发给 WebView2（design/60 §6.2）
        if (_nativeViewHost is { HasCompositionSlots: true } host)
        {
            POINT pt;
            if (User32.GetCursorPos(&pt) != 0 && User32.ScreenToClient(_hwnd, &pt) != 0
                && host.ShouldBypassDirectManipulation(pt.X, pt.Y))
                return false;
        }
        TryInitDirectManipulation();
        if (_directManipulation is null) return false;
        return _directManipulation.OnTouchpadHitTest(pointerId, CurrentCursorPositionOrFallback(_lastPosition));
    }

    /// <summary>
    /// WM_POINTERWHEEL/HWHEEL：触摸板与高分辨率设备的滚动。POINTER_INFO.InputData 保留完整 32 位增量
    /// （wParam 高 16 位只是截断形式）；PT_TOUCHPAD 按连续精确设备处理。
    /// </summary>
    bool OnPointerWheel(bool horizontal, IntPtr wParam, IntPtr lParam)
    {
        uint pointerId = (uint)LoWord(wParam);
        if (!TryGetPointerInfo(pointerId, out var info)) return false;
        if (info.pointerType is not (Win32Pointer.TypeTouch or Win32Pointer.TypePen or Win32Pointer.TypeTouchpad)) return false;
        int raw = info.InputData != 0 ? info.InputData : (short)HiWord(wParam);
        if (_nativeViewHost is { HasCompositionSlots: true } host)
        {
            var clientPt = new POINT { X = (short)LoWord(lParam), Y = (short)HiWord(lParam) };
            User32.ScreenToClient(_hwnd, &clientPt);
            if (host.TryDispatchPointerWheel(horizontal, raw, clientPt.X, clientPt.Y, wParam))
                return true;
        }
        // DirectManipulation 正在接管精密触控板手势时忽略重复的触控板回退滚轮消息
        if (info.pointerType == Win32Pointer.TypeTouchpad && _directManipulation is { IsActive: true }) return true;
        if (!_wheelSettingsRead) ReadWheelSettings();

        bool forcePrecise = info.pointerType == Win32Pointer.TypeTouchpad;
        if (!_wheel.Translate(horizontal, raw, ClientSize, out float dx, out float dy, out var mode, out bool precise, forcePrecise)) return true;
        var position = PointerPositionFromLParam(lParam);
        var device = Win32Pointer.MapDevice(info.pointerType);
        Events?.OnPointer(RawPointerEvent.CreateWheel(position, dx, dy, mode, precise, ScrollPhase.None, ScrollPhase.None,
            _buttons, KeyMap.Modifiers(), PointerTimestamp(info.dwTime), device, pointerId));
        return true;
    }

    void OnMouseMove(IntPtr wParam, IntPtr lParam)
    {
        var pos = PositionFromLParam(lParam);
        _buttons = ButtonsFromMk(LoWord(wParam));
        // 捕获拖动到窗口外时不开始跟踪：对不在窗口上的指针调用 TrackMouseEvent 会立即产生 WM_MOUSELEAVE
        if (!_tracking && IsInsideClient(lParam))
        {
            // 请求在指针离开客户区时收到一次 WM_MOUSELEAVE（每次离开后需重新请求）
            var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME_LEAVE, hwndTrack = _hwnd };
            if (User32.TrackMouseEvent(&tme) != 0) _tracking = true;
            if (!_ncTracking) RaisePointer(RawPointerEventType.Enter, PointerButtons.None, _buttons, pos);
        }
        _lastPosition = pos;
        RaisePointer(RawPointerEventType.Move, PointerButtons.None, _buttons, pos);
    }

    void OnButton(bool down, PointerButtons button, IntPtr wParam, IntPtr lParam)
    {
        var pos = PositionFromLParam(lParam);
        _lastPosition = pos;
        _buttons = ButtonsFromMk(LoWord(wParam));
        if (down) _buttons |= button;
        else _buttons &= ~button;

        // 按下时捕获鼠标，拖出窗口也能收到移动与抬起；全部抬起后在 finally 中保证释放，避免事件异常泄漏鼠标捕获。
        if (down && User32.GetCapture() != _hwnd) User32.SetCapture(_hwnd);
        try
        {
            RaisePointer(down ? RawPointerEventType.Down : RawPointerEventType.Up, button, _buttons, pos);
        }
        finally
        {
            if (!_closed && !down && _buttons == PointerButtons.None && User32.GetCapture() == _hwnd)
                User32.ReleaseCapture();
        }
        if (_closed || down || _buttons != PointerButtons.None) return;
        // 在窗口外抬起：捕获期间不一定收到 WM_MOUSELEAVE，这里补发离开
        if (_tracking && !IsInsideClient(lParam))
        {
            StopTracking();
            RaisePointer(RawPointerEventType.Leave, PointerButtons.None, PointerButtons.None, pos);
        }
    }

    readonly Win32WheelTranslator _wheel = new();
    bool _wheelSettingsRead;

    /// <summary>读取系统的滚轮设置（每格行数 / 字符数）；启动时与 WM_SETTINGCHANGE 后读取。</summary>
    void ReadWheelSettings()
    {
        _wheelSettingsRead = true;
        uint lines = 0, chars = 0;
        if (User32.SystemParametersInfoW(SPI_GETWHEELSCROLLLINES, 0, &lines, 0) != 0) _wheel.LinesPerNotch = lines;
        if (User32.SystemParametersInfoW(SPI_GETWHEELSCROLLCHARS, 0, &chars, 0) != 0) _wheel.CharsPerNotch = chars;
    }

    void OnWheel(bool horizontal, IntPtr wParam, IntPtr lParam)
    {
        if (!_wheelSettingsRead) ReadWheelSettings();
        // 滚轮消息的坐标是屏幕坐标
        var pt = new POINT { X = (short)LoWord(lParam), Y = (short)HiWord(lParam) };
        User32.ScreenToClient(_hwnd, &pt);
        var pos = ClientPoint(pt.X, pt.Y);
        _buttons = ButtonsFromMk(LoWord(wParam));
        int raw = (short)HiWord(wParam); // GET_WHEEL_DELTA_WPARAM
        // 符号约定与 macOS 后端一致：dy > 0 向上滚动；dx > 0 向左滚动（换算见 Input/Win32Wheel.cs）
        if (!_wheel.Translate(horizontal, raw, ClientSize, out float dx, out float dy, out var mode, out bool precise)) return;
        Events?.OnPointer(RawPointerEvent.CreateWheel(pos, dx, dy, mode, precise, ScrollPhase.None, ScrollPhase.None, _buttons,
            KeyMap.Modifiers(), MessageTime()));
    }

    void OnKey(uint msg, IntPtr wParam, IntPtr lParam)
    {
        var events = Events;
        if (events == null) return;
        long lp = (long)lParam;
        int vk = (int)((long)wParam & 0xFFFF);
        // 输入法正在处理的按键（组合中）：属于输入法，不交给框架（与浏览器的 keyCode 229 一致）
        if (vk == VK_PROCESSKEY) return;
        int code = KeyMap.ScanCode(lp, vk);
        var physical = KeyMap.Get(code);
        bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
        bool repeat = down && (lp & (1L << 30)) != 0; // 第 30 位：消息之前该键已按下
        TranslateKey(vk, code, physical, out var logical, out var mods);
        events.OnKey(new RawKeyEvent(down ? RawKeyEventType.Down : RawKeyEventType.Up, physical, mods, repeat, code, MessageTime(), logical));
    }

    /// <summary>
    /// 逻辑键与修饰键：非字符键取虚拟键的键名；字符键用 ToUnicodeEx 按当前布局求出（去掉 Ctrl / Alt 的状态，所以 Ctrl+C 的逻辑键是 c）。
    /// Ctrl 与 Alt 同时按下且在该状态下产生字符时，这是 AltGr（或 Ctrl+Alt 代替 AltGr）：逻辑键取产生的字符，修饰键报告 AltGraph。
    /// ToUnicodeEx 使用 flags = 4（不改变键盘状态、不消耗死键，Windows 10 1607+）。
    /// </summary>
    static void TranslateKey(int vk, int scanCode, PhysicalKey physical, out string? logical, out KeyModifiers mods)
    {
        bool shift = User32.GetKeyState(VK_SHIFT) < 0;
        bool control = User32.GetKeyState(VK_CONTROL) < 0;
        bool alt = User32.GetKeyState(VK_MENU) < 0;
        bool meta = User32.GetKeyState(VK_LWIN) < 0 || User32.GetKeyState(VK_RWIN) < 0;
        logical = Win32Keys.NamedKey(vk, physical);
        if (vk == VK_MENU && physical == PhysicalKey.AltRight && User32.GetKeyState(VK_LCONTROL) < 0) logical = KeyValues.AltGraph;
        if (logical is not null)
        {
            mods = Win32Keys.ResolveModifiers(shift, control, alt, meta, producesTextWithCtrlAlt: false);
            return;
        }
        var state = stackalloc byte[256];
        var buffer = new char[8];
        bool altGrText = false;
        if (User32.GetKeyboardState(state) != 0)
        {
            var layout = User32.GetKeyboardLayout(0);
            uint sc = (uint)(scanCode & 0xFF);
            if (control && alt)
            {
                fixed (char* b = buffer)
                {
                    int r = User32.ToUnicodeEx((uint)vk, sc, state, b, buffer.Length, 4, layout);
                    var withAltGr = Win32Keys.FromToUnicode(r, buffer);
                    if (withAltGr is not null)
                    {
                        altGrText = true;
                        logical = withAltGr;
                    }
                }
            }
            if (!altGrText)
            {
                // 去掉 Ctrl 与 Alt 求逻辑键
                state[VK_CONTROL] = state[VK_LCONTROL] = state[VK_RCONTROL] = 0;
                state[VK_MENU] = state[VK_LMENU] = state[VK_RMENU] = 0;
                fixed (char* b = buffer)
                {
                    int r = User32.ToUnicodeEx((uint)vk, sc, state, b, buffer.Length, 4, layout);
                    logical = Win32Keys.FromToUnicode(r, buffer);
                }
            }
        }
        mods = Win32Keys.ResolveModifiers(shift, control, alt, meta, altGrText);
        logical ??= KeyValues.FromPhysicalKey(physical, mods);
    }

    /// <summary>输入法刚提交了结果串：仅抑制随后由 IMM32 重复投递的同一结果串 WM_CHAR。</summary>
    internal void IgnoreImeResultChars(string? result) => _imeCharFilter.ExpectResult(result);

    /// <summary>组合期间的 WM_CHAR（组合中的拼音、结果串的重复投递）不交给客户端。</summary>
    bool ShouldIgnoreChar(char codeUnit) =>
        _textInput?.Client?.Composition is not null || _imeCharFilter.ShouldIgnore(codeUnit);

    /// <summary>切换输入语言后丢弃陈旧的输入状态：半个代理对、待丢弃的 WM_CHAR，以及旧布局残留的死键。</summary>
    void ResetInputState()
    {
        _chars.Reset();
        _imeCharFilter.Reset();
        FlushDeadKey();
    }

    /// <summary>
    /// 消费键盘布局中尚未落定的死键。ToUnicodeEx 的 flags = 0（而不是 TranslateKey 使用的 4）会改变内核状态：
    /// 用一个空格把死键组合掉，结果本身丢弃。切换输入语言后，旧布局的死键不会带进新布局。
    /// </summary>
    static void FlushDeadKey()
    {
        var state = stackalloc byte[256];
        if (User32.GetKeyboardState(state) == 0) return;
        var buffer = new char[8];
        uint scan = User32.MapVirtualKeyW(VK_SPACE, MAPVK_VK_TO_VSC_EX);
        fixed (char* p = buffer)
            User32.ToUnicodeEx(VK_SPACE, scan, state, p, buffer.Length, 0, User32.GetKeyboardLayout(0));
    }

    void OnChar(IntPtr wParam, IntPtr lParam)
    {
        var text = _chars.Push((char)((long)wParam & 0xFFFF));
        if (text is null) return;
        int repeat = Math.Max(1, LoWord(lParam)); // 第 0–15 位：重复次数
        for (int i = 0; i < repeat && !_closed; i++)
        {
            // 有文本输入客户端时交给它（与输入法的提交同一路径），否则经 OnTextInput
            if (_textInput?.Client is { } client) client.Commit(text);
            else Events?.OnTextInput(text);
        }
    }

    // ---------------------------------------------------------------- 帧缓冲

    /// <summary>
    /// 软件呈现用的帧缓冲：DIB section（32 位 BI_RGB，biHeight 为负表示自上而下），内存顺序 B,G,R,X，
    /// 渲染器直接按 <see cref="PixelFormat.Bgra8888"/> 写入，无需转换。DIB 常驻在一个内存 DC 中供 BitBlt。
    /// </summary>
    sealed class Win32Surface : NativeSurface, IFramebufferSurface, IWin32WindowSurface, ISoftwareLcdTextSurface, ISoftwareRasterTimingSink, IDisposable
    {
        readonly Win32Window _owner;
        readonly Win32SoftwareTiming? _softwareTiming = Win32SoftwareTiming.Create();
        IntPtr _memDC;
        IntPtr _bitmap;
        IntPtr _oldBitmap;
        IntPtr _bits;
        PixelSize _size;
        bool _gpuPresented;
        bool _usingHostCompositionSwapChain;
        bool _framePresented;
        bool _hasRenderedContent;
        bool _needsFullBlit;
        bool _pendingFullBlit;
        PixelRect _pendingDamage;
        long _presentationResetGeneration;
        Locked? _locked;

        public Win32Surface(Win32Window owner) => _owner = owner;

        internal bool HasRenderedBitmap => _bitmap != IntPtr.Zero && _hasRenderedContent;

        /// <summary>HWND（D3D11 交换链据此创建 DXGI 交换链）；窗口销毁后为 <see cref="IntPtr.Zero"/>。</summary>
        public IntPtr Hwnd => _owner._hwnd;

        public long PresentationResetGeneration => System.Threading.Volatile.Read(ref _presentationResetGeneration);

        internal void RequestPresentationReset() => System.Threading.Interlocked.Increment(ref _presentationResetGeneration);

        public LcdPixelGeometry LcdPixelGeometry => _owner._lcdPixelGeometry;

        public override T? GetFeature<T>() where T : class
        {
            if (typeof(T) == typeof(ISoftwareLcdTextSurface) && _owner._lcdText is null) return null;
            if (typeof(T) == typeof(ISoftwareRasterTimingSink) && _softwareTiming is null) return null;
            return base.GetFeature<T>();
        }

        public void RecordSoftwareRasterTiming(in SoftwareRasterTiming timing) => _softwareTiming?.RecordRaster(timing);

        internal void ResetSoftwareTiming() => _softwareTiming?.ResetRaster();

        internal bool IsGpuPresented => _gpuPresented;
        internal bool IsUsingHostCompositionSwapChain => _usingHostCompositionSwapChain;

        public void SetGpuPresented(bool active)
        {
            _gpuPresented = active;
            if (!active) _usingHostCompositionSwapChain = false;
            if (active) _needsFullBlit = true;
        }

        public void NotifyGpuFramePresented() => _framePresented = true;

        public bool RequiresCompositionSwapChain =>
            _owner._transparentBackground
            || _owner._backdrop != WindowBackdrop.None
            || _owner._compositionViewsEverAttached
            || _owner._compositionBackgroundActive;

        public bool RequiresPremultipliedSwapChainAlpha =>
            _owner._transparentBackground
            || _owner._backdrop != WindowBackdrop.None
            || _owner._compositionBackgroundActive;

        public bool TryAttachCompositionSwapChain(IntPtr swapChain)
        {
            var host = _owner.TryEnsureCompositionHost();
            if (host is null || !host.TryAttachSwapChain(swapChain))
                return false;
            _usingHostCompositionSwapChain = true;
            return true;
        }

        public void DetachCompositionSwapChain()
        {
            _usingHostCompositionSwapChain = false;
            _owner._compositionHost?.DetachSwapChain();
        }

        internal void ResetFramePresented()
        {
            _framePresented = false;
            ResetSoftwareTiming();
        }

        internal bool ConsumeFramePresented()
        {
            bool v = _framePresented;
            _framePresented = false;
            return v;
        }

        internal void ConsumePendingBlit(out bool full, out PixelRect damage)
        {
            full = _pendingFullBlit;
            damage = _pendingDamage;
            _pendingFullBlit = false;
            _pendingDamage = default;
        }

        public override PixelSize Size => _owner._clientPx;
        public override double Scale => _owner.RenderScale;

        public ILockedFramebuffer Lock() => LockForUpdate(null);

        public ILockedFramebuffer LockForUpdate(PixelRect? damage)
        {
            if (_owner._closed) throw new ObjectDisposedException(nameof(Win32Window));
            bool readOnly = damage is { IsEmpty: true };
            var size = _owner._clientPx;
            if (size.IsEmpty) size = new PixelSize(1, 1);
            bool recreated = _bitmap == IntPtr.Zero || _size != size;
            if (recreated)
            {
                Recreate(size);
                _hasRenderedContent = false;
                _needsFullBlit = true;
            }
            if (!readOnly)
            {
                bool wasGpu = _gpuPresented;
                _gpuPresented = false;
                _framePresented = true;
                _hasRenderedContent = true;
                if (recreated || wasGpu || _needsFullBlit || damage is null)
                {
                    _pendingFullBlit = true;
                    _pendingDamage = default;
                    _needsFullBlit = false;
                }
                else if (!_pendingFullBlit)
                {
                    var clipped = damage.Value.Intersect(new PixelRect(0, 0, _size.Width, _size.Height));
                    if (!clipped.IsEmpty)
                        _pendingDamage = _pendingDamage.IsEmpty ? clipped : _pendingDamage.Union(clipped);
                }
                // CPU 写入 DIB 前必须确保 GDI 已完成对它的所有批处理操作
                Gdi32.GdiFlush();
            }
            var cached = _locked;
            Locked locked;
            if (cached is null)
            {
                locked = _locked = new Locked(this);
            }
            else if (!cached.InUse)
            {
                locked = cached;
            }
            else
            {
                // 极少见的重入锁（如写锁期间调用 ReadPixels）：分配独立实例避免覆盖外层状态
                locked = new Locked(this);
            }
            locked.Reset(_bits, _size, readOnly);
            return locked;
        }

        void Recreate(PixelSize size)
        {
            if (_memDC == IntPtr.Zero)
            {
                _memDC = Gdi32.CreateCompatibleDC(IntPtr.Zero);
                if (_memDC == IntPtr.Zero) throw new InvalidOperationException("CreateCompatibleDC failed.");
            }
            ReleaseBitmap();

            var info = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)sizeof(BITMAPINFOHEADER),
                    biWidth = size.Width,
                    biHeight = -size.Height, // 负值：自上而下，第 0 行在内存最前
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB,
                },
            };
            void* bits;
            var bitmap = Gdi32.CreateDIBSection(_memDC, &info, DIB_RGB_COLORS, &bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == null)
                throw new OutOfMemoryException($"CreateDIBSection failed for {size.Width}x{size.Height}.");
            _bitmap = bitmap;
            _bits = (IntPtr)bits;
            _size = size;
            _oldBitmap = Gdi32.SelectObject(_memDC, _bitmap);
        }

        void ReleaseBitmap()
        {
            if (_bitmap == IntPtr.Zero) return;
            Gdi32.SelectObject(_memDC, _oldBitmap);
            Gdi32.DeleteObject(_bitmap);
            _bitmap = IntPtr.Zero;
            _bits = IntPtr.Zero;
            _size = default;
        }

        /// <summary>
        /// 把帧缓冲 1:1 拷贝到窗口；尚无帧缓冲时用黑色填充，避免露出未初始化内容。
        /// <paramref name="paintRect"/> 非 null 时只拷贝更新区域（<c>rcPaint</c>）：其他区域的帧缓冲内容与窗口一致，不必整面拷贝。
        /// </summary>
        public void Blit(IntPtr hdc, RECT* paintRect, SoftwareBlitOrigin origin = SoftwareBlitOrigin.Paint)
        {
            if (_bitmap == IntPtr.Zero)
            {
                // GPU 交换链（D3D11 FLIP_DISCARD）直接呈现到 HWND，不能用 GDI 刷黑覆盖/污染重定向表面。
                if (_gpuPresented) return;
                RECT rc;
                if (paintRect == null)
                {
                    rc = new RECT(0, 0, _owner._clientPx.Width, _owner._clientPx.Height);
                    paintRect = &rc;
                }
                User32.FillRect(hdc, paintRect, Gdi32.GetStockObject(BLACK_BRUSH));
                return;
            }
            if (paintRect is null)
            {
                BlitDib(hdc, 0, 0, _size.Width, _size.Height, origin);
                return;
            }
            int x0 = Math.Max(0, Math.Min(paintRect->Left, _size.Width));
            int y0 = Math.Max(0, Math.Min(paintRect->Top, _size.Height));
            int x1 = Math.Max(0, Math.Min(paintRect->Right, _size.Width));
            int y1 = Math.Max(0, Math.Min(paintRect->Bottom, _size.Height));
            if (x1 > x0 && y1 > y0) BlitDib(hdc, x0, y0, x1 - x0, y1 - y0, origin);
        }

        void BlitDib(IntPtr hdc, int x, int y, int width, int height, SoftwareBlitOrigin origin)
        {
            if (_softwareTiming is not { } timing)
            {
                Gdi32.BitBlt(hdc, x, y, width, height, _memDC, x, y, SRCCOPY);
                return;
            }

            long? beforeFlushTicks = null, afterFlushTicks = null;
            bool flushSucceeded = true;
            if (timing.SynchronizeGdi)
            {
                // 只在显式同步测量时清空本线程其他 GDI 工作，避免把它计入本次复制。
                long beforeFlush = System.Diagnostics.Stopwatch.GetTimestamp();
                flushSucceeded = Gdi32.GdiFlush() != 0;
                beforeFlushTicks = System.Diagnostics.Stopwatch.GetTimestamp() - beforeFlush;
            }
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            bool copied = Gdi32.BitBlt(hdc, x, y, width, height, _memDC, x, y, SRCCOPY) != 0;
            long end = System.Diagnostics.Stopwatch.GetTimestamp();
            if (timing.SynchronizeGdi)
            {
                flushSucceeded &= Gdi32.GdiFlush() != 0;
                afterFlushTicks = System.Diagnostics.Stopwatch.GetTimestamp() - end;
            }
            timing.RecordCopy(Hwnd, origin, (long)_size.Width * _size.Height, (long)width * height, end - start,
                beforeFlushTicks, afterFlushTicks, copied && flushSucceeded);
        }

        public void Dispose()
        {
            ReleaseBitmap();
            if (_memDC != IntPtr.Zero)
            {
                Gdi32.DeleteDC(_memDC);
                _memDC = IntPtr.Zero;
            }
        }

        sealed class Locked : ILockedFramebuffer
        {
            readonly Win32Surface _surface;
            bool _readOnly;
            internal bool InUse;
            public Locked(Win32Surface surface) => _surface = surface;

            public void Reset(IntPtr address, PixelSize size, bool readOnly)
            {
                Address = address;
                Size = size;
                _readOnly = readOnly;
                InUse = true;
            }

            public IntPtr Address { get; private set; }
            public PixelSize Size { get; private set; }
            public int RowBytes => Size.Width * 4; // 32 位 DIB 每行天然 4 字节对齐
            public PixelFormat Format => PixelFormat.Bgra8888;

            // 在 WM_PAINT 之外绘制时立即呈现新内容（WM_PAINT 中由 Paint 统一 BitBlt；只读锁与重复释放不触发呈现）
            public void Dispose()
            {
                if (!InUse) return;
                InUse = false;
                if (!_readOnly) _surface._owner.PresentOutsidePaint();
            }
        }
    }
}
