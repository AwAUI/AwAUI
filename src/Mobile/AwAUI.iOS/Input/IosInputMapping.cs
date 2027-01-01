using System;
using AwAUI.Platform;

namespace AwAUI.iOS;

/// <summary>
/// iOS 平台纯逻辑映射（HID 键码、UITouch 指针换算、安全区与软键盘合并）。
/// 不引用任何 <c>UIKit.*</c> / <c>Foundation.*</c> 类型，以便桌面测试项目（net10.0）直接源码链接测试。
/// </summary>
public static class IosInputMapping
{
    // UITouchPhase
    public const int TouchPhaseBegan = 0;
    public const int TouchPhaseMoved = 1;
    public const int TouchPhaseStationary = 2;
    public const int TouchPhaseEnded = 3;
    public const int TouchPhaseCancelled = 4;

    // UITouchType
    public const int TouchTypeDirect = 0;
    public const int TouchTypeIndirect = 1;
    public const int TouchTypePencil = 2;
    public const int TouchTypeIndirectPointer = 3;

    // UIKeyModifierFlags
    public const long ModifierAlphaShift = 1L << 16;
    public const long ModifierShift = 1L << 17;
    public const long ModifierControl = 1L << 18;
    public const long ModifierAlternate = 1L << 19;
    public const long ModifierCommand = 1L << 20;

    /// <summary>把 <c>UITouchType</c> 映射为 <see cref="PointerType"/>。</summary>
    public static PointerType MapTouchType(int touchType) => touchType switch
    {
        TouchTypePencil => PointerType.Pen,
        TouchTypeIndirectPointer => PointerType.Mouse,
        _ => PointerType.Touch,
    };

    /// <summary>把 <c>UIKeyModifierFlags</c> 映射为 <see cref="KeyModifiers"/>。</summary>
    public static KeyModifiers MapModifiers(long flags)
    {
        var mods = KeyModifiers.None;
        if ((flags & ModifierShift) != 0) mods |= KeyModifiers.Shift;
        if ((flags & ModifierControl) != 0) mods |= KeyModifiers.Control;
        if ((flags & ModifierAlternate) != 0) mods |= KeyModifiers.Alt;
        if ((flags & ModifierCommand) != 0) mods |= KeyModifiers.Meta;
        return mods;
    }

    /// <summary>把 <c>UIKeyboardHidUsage</c> 整数值映射为 <see cref="PhysicalKey"/>。</summary>
    public static PhysicalKey MapHidUsage(long hidUsage) => hidUsage switch
    {
        >= 0x04 and <= 0x1D => (PhysicalKey)((int)PhysicalKey.KeyA + (hidUsage - 0x04)),
        0x1E => PhysicalKey.Digit1,
        0x1F => PhysicalKey.Digit2,
        0x20 => PhysicalKey.Digit3,
        0x21 => PhysicalKey.Digit4,
        0x22 => PhysicalKey.Digit5,
        0x23 => PhysicalKey.Digit6,
        0x24 => PhysicalKey.Digit7,
        0x25 => PhysicalKey.Digit8,
        0x26 => PhysicalKey.Digit9,
        0x27 => PhysicalKey.Digit0,
        0x28 => PhysicalKey.Enter,
        0x29 => PhysicalKey.Escape,
        0x2A => PhysicalKey.Backspace,
        0x2B => PhysicalKey.Tab,
        0x2C => PhysicalKey.Space,
        0x2D => PhysicalKey.Minus,
        0x2E => PhysicalKey.Equal,
        0x2F => PhysicalKey.BracketLeft,
        0x30 => PhysicalKey.BracketRight,
        0x31 => PhysicalKey.Backslash,
        0x33 => PhysicalKey.Semicolon,
        0x34 => PhysicalKey.Quote,
        0x35 => PhysicalKey.Backquote,
        0x36 => PhysicalKey.Comma,
        0x37 => PhysicalKey.Period,
        0x38 => PhysicalKey.Slash,
        0x39 => PhysicalKey.CapsLock,
        >= 0x3A and <= 0x45 => (PhysicalKey)((int)PhysicalKey.F1 + (hidUsage - 0x3A)),
        0x49 => PhysicalKey.Insert,
        0x4A => PhysicalKey.Home,
        0x4B => PhysicalKey.PageUp,
        0x4C => PhysicalKey.Delete,
        0x4D => PhysicalKey.End,
        0x4E => PhysicalKey.PageDown,
        0x4F => PhysicalKey.ArrowRight,
        0x50 => PhysicalKey.ArrowLeft,
        0x51 => PhysicalKey.ArrowDown,
        0x52 => PhysicalKey.ArrowUp,
        0x53 => PhysicalKey.NumLock,
        0x54 => PhysicalKey.NumpadDivide,
        0x55 => PhysicalKey.NumpadMultiply,
        0x56 => PhysicalKey.NumpadSubtract,
        0x57 => PhysicalKey.NumpadAdd,
        0x58 => PhysicalKey.NumpadEnter,
        0x59 => PhysicalKey.Numpad1,
        0x5A => PhysicalKey.Numpad2,
        0x5B => PhysicalKey.Numpad3,
        0x5C => PhysicalKey.Numpad4,
        0x5D => PhysicalKey.Numpad5,
        0x5E => PhysicalKey.Numpad6,
        0x5F => PhysicalKey.Numpad7,
        0x60 => PhysicalKey.Numpad8,
        0x61 => PhysicalKey.Numpad9,
        0x62 => PhysicalKey.Numpad0,
        0x63 => PhysicalKey.NumpadDecimal,
        0x65 => PhysicalKey.ContextMenu,
        0x67 => PhysicalKey.NumpadEqual,
        0x85 => PhysicalKey.NumpadComma,
        0xE0 => PhysicalKey.ControlLeft,
        0xE1 => PhysicalKey.ShiftLeft,
        0xE2 => PhysicalKey.AltLeft,
        0xE3 => PhysicalKey.MetaLeft,
        0xE4 => PhysicalKey.ControlRight,
        0xE5 => PhysicalKey.ShiftRight,
        0xE6 => PhysicalKey.AltRight,
        0xE7 => PhysicalKey.MetaRight,
        _ => PhysicalKey.Unknown,
    };

    /// <summary>归一化触摸压力（<c>maximumPossibleForce &lt;= 0</c> 时回退为 0.5）。</summary>
    public static float NormalizePressure(double force, double maximumPossibleForce)
    {
        if (maximumPossibleForce <= 0 || double.IsNaN(force) || double.IsNaN(maximumPossibleForce))
            return 0.5f;
        double ratio = force / maximumPossibleForce;
        if (ratio < 0) return 0f;
        if (ratio > 1) return 1f;
        return (float)ratio;
    }

    /// <summary>合并视图安全区与软键盘底部重叠高度（逻辑像素）。</summary>
    public static Thickness MergeSafeAreaWithKeyboard(double left, double top, double right, double bottom, double keyboardOverlapHeight)
    {
        double safeLeft = Math.Max(0, Sanitize(left));
        double safeTop = Math.Max(0, Sanitize(top));
        double safeRight = Math.Max(0, Sanitize(right));
        double safeBottom = Math.Max(Math.Max(0, Sanitize(bottom)), Math.Max(0, Sanitize(keyboardOverlapHeight)));
        return new Thickness(safeLeft, safeTop, safeRight, safeBottom);
    }

    static double Sanitize(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : v;

    /// <summary>把 <c>UITouch</c> 单个采样构造为 <see cref="RawPointerEvent"/>。</summary>
    public static bool TryCreateTouchEvent(
        int touchPhase,
        int touchType,
        long pointerId,
        double x,
        double y,
        double force,
        double maxForce,
        double timestampSeconds,
        bool isPredicted,
        out RawPointerEvent pointerEvent)
    {
        RawPointerEventType eventType;
        PointerButtons changedButton = PointerButtons.None;
        PointerButtons buttons = PointerButtons.Left;

        switch (touchPhase)
        {
            case TouchPhaseBegan:
                eventType = RawPointerEventType.Down;
                changedButton = PointerButtons.Left;
                break;

            case TouchPhaseMoved:
            case TouchPhaseStationary:
                eventType = RawPointerEventType.Move;
                break;

            case TouchPhaseEnded:
                eventType = RawPointerEventType.Up;
                changedButton = PointerButtons.Left;
                buttons = PointerButtons.None;
                break;

            case TouchPhaseCancelled:
                eventType = RawPointerEventType.Cancel;
                buttons = PointerButtons.None;
                break;

            default:
                pointerEvent = default;
                return false;
        }

        var device = MapTouchType(touchType);
        float pressure = NormalizePressure(force, maxForce);
        var ts = TimeSpan.FromSeconds(double.IsNaN(timestampSeconds) || timestampSeconds < 0 ? 0 : timestampSeconds);

        pointerEvent = new RawPointerEvent(
            eventType,
            device,
            pointerId,
            new Point((float)x, (float)y),
            changedButton,
            buttons,
            KeyModifiers.None,
            ts,
            pressure,
            wheelDeltaX: 0,
            wheelDeltaY: 0,
            preciseWheel: false,
            isPredicted: isPredicted);
        return true;
    }

    // UIGestureRecognizerState
    public const int GestureStatePossible = 0;
    public const int GestureStateBegan = 1;
    public const int GestureStateChanged = 2;
    public const int GestureStateEnded = 3;
    public const int GestureStateCancelled = 4;
    public const int GestureStateFailed = 5;

    /// <summary>把 <c>UIHoverGestureRecognizer</c> 状态与位置映射为鼠标 Enter/Move/Leave 事件。</summary>
    public static bool TryCreateHoverEvent(
        int gestureState,
        double x,
        double y,
        long modifierFlags,
        double timestampSeconds,
        out RawPointerEvent pointerEvent)
    {
        RawPointerEventType eventType;
        switch (gestureState)
        {
            case GestureStateBegan:
                eventType = RawPointerEventType.Enter;
                break;
            case GestureStateChanged:
                eventType = RawPointerEventType.Move;
                break;
            case GestureStateEnded:
            case GestureStateCancelled:
                eventType = RawPointerEventType.Leave;
                break;
            default:
                pointerEvent = default;
                return false;
        }

        var ts = TimeSpan.FromSeconds(double.IsNaN(timestampSeconds) || timestampSeconds < 0 ? 0 : timestampSeconds);
        pointerEvent = new RawPointerEvent(
            eventType,
            PointerType.Mouse,
            pointerId: 0,
            new Point((float)x, (float)y),
            PointerButtons.None,
            PointerButtons.None,
            MapModifiers(modifierFlags),
            ts,
            pressure: 0f);
        return true;
    }

    /// <summary>把触控板滚动手势（<c>UIPanGestureRecognizer</c>）映射为精确滚轮事件。</summary>
    public static bool TryCreateTrackpadScrollEvent(
        int gestureState,
        double x,
        double y,
        double deltaX,
        double deltaY,
        long modifierFlags,
        double timestampSeconds,
        out RawPointerEvent pointerEvent)
    {
        ScrollPhase phase;
        switch (gestureState)
        {
            case GestureStateBegan:
                phase = ScrollPhase.Began;
                break;
            case GestureStateChanged:
                phase = ScrollPhase.Changed;
                break;
            case GestureStateEnded:
                phase = ScrollPhase.Ended;
                break;
            case GestureStateCancelled:
                phase = ScrollPhase.Cancelled;
                break;
            default:
                pointerEvent = default;
                return false;
        }

        var ts = TimeSpan.FromSeconds(double.IsNaN(timestampSeconds) || timestampSeconds < 0 ? 0 : timestampSeconds);
        pointerEvent = RawPointerEvent.CreateWheel(
            new Point((float)x, (float)y),
            (float)Sanitize(deltaX),
            (float)Sanitize(deltaY),
            WheelDeltaMode.Pixel,
            precise: true,
            phase,
            ScrollPhase.None,
            PointerButtons.None,
            MapModifiers(modifierFlags),
            ts,
            PointerType.Mouse);
        return true;
    }

    static bool TryMapGesturePhase(int gestureState, out RawGesturePhase phase)
    {
        switch (gestureState)
        {
            case GestureStateBegan: phase = RawGesturePhase.Began; return true;
            case GestureStateChanged: phase = RawGesturePhase.Changed; return true;
            case GestureStateEnded: phase = RawGesturePhase.Ended; return true;
            case GestureStateCancelled: phase = RawGesturePhase.Cancelled; return true;
            default: phase = RawGesturePhase.None; return false;
        }
    }

    /// <summary>把 iPadOS 触控板捏合手势（<c>UIPinchGestureRecognizer</c>）映射为 <see cref="RawGestureEvent"/>。</summary>
    public static bool TryCreateTrackpadPinchEvent(
        int gestureState,
        double x,
        double y,
        double scale,
        double lastScale,
        long modifierFlags,
        double timestampSeconds,
        out RawGestureEvent gestureEvent)
    {
        if (!TryMapGesturePhase(gestureState, out var phase))
        {
            gestureEvent = default;
            return false;
        }
        float cur = RawGestureEvent.SanitizeScale((float)scale);
        float prev = phase == RawGesturePhase.Began ? 1f : RawGestureEvent.SanitizeScale((float)lastScale);
        var ts = TimeSpan.FromSeconds(double.IsNaN(timestampSeconds) || timestampSeconds < 0 ? 0 : timestampSeconds);
        gestureEvent = RawGestureEvent.CreatePinch(
            phase,
            new Point((float)Sanitize(x), (float)Sanitize(y)),
            cur,
            cur - prev,
            MapModifiers(modifierFlags),
            ts,
            fingerCount: 2);
        return true;
    }

    /// <summary>把 iPadOS 触控板旋转手势（<c>UIRotationGestureRecognizer</c>，弧度顺时针正）映射为 <see cref="RawGestureEvent"/>。</summary>
    public static bool TryCreateTrackpadRotateEvent(
        int gestureState,
        double x,
        double y,
        double rotationRadians,
        double lastRotationRadians,
        long modifierFlags,
        double timestampSeconds,
        out RawGestureEvent gestureEvent)
    {
        if (!TryMapGesturePhase(gestureState, out var phase))
        {
            gestureEvent = default;
            return false;
        }
        const double radToDeg = 180.0 / Math.PI;
        float curDeg = RawGestureEvent.SanitizeFinite((float)(Sanitize(rotationRadians) * radToDeg));
        float prevDeg = phase == RawGesturePhase.Began ? 0f : RawGestureEvent.SanitizeFinite((float)(Sanitize(lastRotationRadians) * radToDeg));
        var ts = TimeSpan.FromSeconds(double.IsNaN(timestampSeconds) || timestampSeconds < 0 ? 0 : timestampSeconds);
        gestureEvent = RawGestureEvent.CreateRotate(
            phase,
            new Point((float)Sanitize(x), (float)Sanitize(y)),
            curDeg,
            curDeg - prevDeg,
            MapModifiers(modifierFlags),
            ts,
            fingerCount: 2);
        return true;
    }

    // ------------------------------------------------------------ 窗口主题与系统材质映射（design/58，D98）

    /// <summary>将跨平台 <see cref="WindowTheme"/> 映射为 <c>UIUserInterfaceStyle</c> 原始枚举值（0=Unspecified, 1=Light, 2=Dark）。</summary>
    public static int ResolveUserInterfaceStyle(WindowTheme theme) => theme switch
    {
        WindowTheme.Light => 1,
        WindowTheme.Dark => 2,
        _ => 0,
    };

    /// <summary>
    /// 将跨平台 <see cref="WindowBackdrop"/> 映射为 iOS <c>UIBlurEffectStyle</c> 系统材质值（iOS 13+ System*Material）；
    /// <see cref="WindowBackdrop.None"/> 返回 -1。
    /// </summary>
    public static int ResolveBlurEffectStyle(WindowBackdrop backdrop) => backdrop switch
    {
        WindowBackdrop.Auto => 8,      // UIBlurEffectStyleSystemMaterial
        WindowBackdrop.Mica => 8,      // UIBlurEffectStyleSystemMaterial
        WindowBackdrop.MicaAlt => 9,   // UIBlurEffectStyleSystemThickMaterial
        WindowBackdrop.Acrylic => 7,   // UIBlurEffectStyleSystemThinMaterial
        WindowBackdrop.Vibrancy => 10, // UIBlurEffectStyleSystemChromeMaterial
        WindowBackdrop.Glass => 8,     // iOS 26+ 优先尝试 UIGlassEffect，旧版回退 SystemMaterial
        _ => -1,
    };

    /// <summary>判断该材质在 iOS 26+ 是否应优先启用 <c>UIGlassEffect</c>。</summary>
    public static bool PrefersLiquidGlass(WindowBackdrop backdrop) =>
        backdrop is WindowBackdrop.Glass or WindowBackdrop.Auto;

    // ------------------------------------------------------------ ProMotion 动态帧率档位映射

    /// <summary>
    /// 根据是否处于连续出帧状态及屏幕最高刷新率计算 <c>CADisplayLink.PreferredFrameRateRange</c>：
    /// 连续滚动/动画时请求高刷（ProMotion 屏 80–120Hz，期望 120Hz）；
    /// 零星单帧（如光标闪烁、低频状态刷新）维持 30–60Hz 档位，降低 ProMotion 频繁拉升带来的功耗与热降频。
    /// </summary>
    public static (float Minimum, float Maximum, float Preferred) ResolvePreferredFrameRateRange(bool highRefresh, int maxScreenHz)
    {
        int cap = maxScreenHz > 0 ? Math.Clamp(maxScreenHz, 60, 240) : 60;
        if (!highRefresh)
            return (30f, Math.Min(60f, cap), Math.Min(60f, cap));
        if (cap >= 90)
            return (80f, cap, cap);
        return (60f, cap, cap);
    }

    /// <summary>
    /// 判断本次 <c>CADisplayLink</c> 回调的目标上屏时刻是否已被上一帧占用而应跳过渲染：
    /// 1) 60Hz→120Hz 切换瞬间可能以相同 <c>TargetTimestamp</c> 连续触发两次，重复提交会把 <c>CAMetalLayer</c> 三缓冲塞满；
    /// 2) 若上一帧因偶发长帧或 <c>nextDrawable</c> 阻塞错过自身目标上屏窗口，跳过紧接着的 1 个冗余 tick 即可排空多余排队深度，
    ///    防止主线程永久锁死在每帧 ~8ms 的 <c>nextDrawable</c> 阻塞态。
    /// </summary>
    public static bool ShouldCoalesceDisplayLinkTick(double targetTimestamp, double minNextTargetTimestamp) =>
        targetTimestamp > 0 && minNextTargetTimestamp > 0 && targetTimestamp <= minNextTargetTimestamp;

    /// <summary>
    /// 计算下一次允许渲染的最小 <c>CADisplayLink.TargetTimestamp</c>。
    /// 正常按时提交的帧只阻止相同目标拍（+0.5ms 容差）；若提交完成时刻距离目标上屏时刻不足 1.5ms（或已超期），
    /// 说明该 drawable 将落到下一拍，顺延 1 拍以排空 <c>CAMetalLayer</c> 队列深度。
    /// </summary>
    public static double ComputeMinNextTargetTimestamp(
        double targetTimestamp,
        double frameStartTimestamp,
        double frameEndNow)
    {
        if (targetTimestamp <= 0) return 0;
        double minNext = targetTimestamp + 0.0005;
        double period = targetTimestamp - frameStartTimestamp;
        if (period is <= 0.001 or > 0.1) return minNext;
        if (Math.Abs(frameEndNow - targetTimestamp) >= 0.25) return minNext;
        double lateThreshold = Math.Min(0.0015, period * 0.2);
        if (frameEndNow >= targetTimestamp - lateThreshold)
        {
            double settled = Math.Max(targetTimestamp, frameEndNow);
            minNext = Math.Max(minNext, settled + period * 1.1);
        }
        return minNext;
    }

    // ------------------------------------------------------------ UITextInput 状态同步与坐标换算

    /// <summary>
    /// 按 UTF-16 码元计算 <c>positionFromPosition:offset:</c> 的目标下标，与 <c>offsetFromPosition:toPosition:</c> 互为逆运算；
    /// 超出文档范围 <c>[0, length]</c> 时返回 null（符合 UIKit 返回 nil 的约定）。
    /// </summary>
    public static int? OffsetUtf16Position(int position, int offset, int length)
    {
        int safeLength = Math.Max(0, length);
        if (position < 0 || position > safeLength) return null;
        long next = (long)position + offset;
        if (next < 0 || next > safeLength) return null;
        return (int)next;
    }

    /// <summary>比较上次与 UIKit 同步的状态和当前客户端状态，判断需要向 <c>UITextInputDelegate</c> 发送哪些变更通知。</summary>
    public static IosTextInputDelegateNotification DiffTextInputSyncState(
        IosTextInputSyncState? lastSynced,
        IosTextInputSyncState current)
    {
        if (lastSynced is not { } prev)
            return IosTextInputDelegateNotification.Text | IosTextInputDelegateNotification.Selection;

        var flags = IosTextInputDelegateNotification.None;
        if (prev.Length != current.Length
            || prev.Composition != current.Composition
            || prev.TextFingerprint != current.TextFingerprint)
        {
            flags |= IosTextInputDelegateNotification.Text;
        }
        if (prev.Selection != current.Selection || flags != IosTextInputDelegateNotification.None)
            flags |= IosTextInputDelegateNotification.Selection;
        return flags;
    }

    /// <summary>
    /// 判断长按点是否落在当前聚焦输入框的有效区域附近（避免在聊天列表等其他区域长按时误触发输入框选词与编辑菜单）。
    /// 客户端未提供有效布局矩形时返回 true（放行），否则对首尾字符与光标矩形并集加宽松边距判断。
    /// </summary>
    public static bool IsPointNearClientBounds(ITextInputClient client, Point point)
    {
        Rect union = default;
        bool hasAny = false;

        static void Include(ref Rect acc, ref bool any, Rect r)
        {
            if (!r.IsFinite || (r.Width <= 0 && r.Height <= 0)) return;
            if (!any)
            {
                acc = r;
                any = true;
                return;
            }
            float left = Math.Min(acc.X, r.X);
            float top = Math.Min(acc.Y, r.Y);
            float right = Math.Max(acc.Right, r.Right);
            float bottom = Math.Max(acc.Bottom, r.Bottom);
            acc = new Rect(left, top, right - left, bottom - top);
        }

        Include(ref union, ref hasAny, client.GetCaretRect());
        int length = Math.Max(0, client.Length);
        Include(ref union, ref hasAny, client.GetTextBounds(TextInputRange.Caret(0)));
        if (length > 0)
            Include(ref union, ref hasAny, client.GetTextBounds(TextInputRange.Caret(length)));

        if (!hasAny) return true;

        // 多行输入框下方可能有大片留白，水平方向也可能很宽（输入内容只有几个字），给予宽松容差；
        // 但明显远离输入框垂直范围（例如在上方消息列表长按）会被干净过滤。
        const float topMargin = 48f;
        float bottomMargin = client.Options.Multiline ? 180f : 48f;
        return point.Y >= union.Y - topMargin && point.Y <= union.Bottom + bottomMargin;
    }
}

/// <summary>需要发送给 <c>UITextInputDelegate</c> 的变更通知类型。</summary>
[Flags]
public enum IosTextInputDelegateNotification
{
    None = 0,
    Selection = 1,
    Text = 2,
}

/// <summary>iOS 文本输入同步快照：区分 UIKit 平台发起的编辑与应用程序外部变更。</summary>
public readonly record struct IosTextInputSyncState(
    int Length,
    TextInputRange Selection,
    TextInputRange? Composition,
    ulong TextFingerprint)
{
    const ulong FnvOffsetBasis = 14695981039346656037UL;
    const ulong FnvPrime = 1099511628211UL;

    public static IosTextInputSyncState Capture(ITextInputClient client)
    {
        int length = Math.Max(0, client.Length);
        var selection = client.Selection.Clamp(length);
        var composition = client.Composition?.Clamp(length);
        ulong fingerprint = ComputeFingerprint(client, length, selection, composition);
        return new IosTextInputSyncState(length, selection, composition, fingerprint);
    }

    static ulong ComputeFingerprint(ITextInputClient client, int length, TextInputRange selection, TextInputRange? composition)
    {
        ulong hash = FnvOffsetBasis;
        if (length == 0) return hash;

        // 短文档（常见输入框）直接对全文算指纹；超长文档采样首尾 + 光标与组合窗口，兼顾 O(1) 性能与等长替换检测。
        if (length <= 256)
        {
            HashString(ref hash, client.GetText(new TextInputRange(0, length)));
            return hash;
        }

        HashString(ref hash, client.GetText(new TextInputRange(0, 64)));
        HashString(ref hash, client.GetText(new TextInputRange(length - 64, length)));

        int selStart = Math.Max(0, selection.Start - 32);
        int selEnd = Math.Min(length, selection.End + 32);
        HashString(ref hash, client.GetText(new TextInputRange(selStart, selEnd)));

        if (composition is { } comp)
            HashString(ref hash, client.GetText(comp));

        return hash;
    }

    static void HashString(ref ulong hash, string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            hash ^= text[i];
            hash *= FnvPrime;
        }
        hash ^= 0xFFFFUL;
        hash *= FnvPrime;
    }
}
