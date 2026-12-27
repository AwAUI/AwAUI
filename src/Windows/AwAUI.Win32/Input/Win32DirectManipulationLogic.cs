using System;
using AwAUI.Platform;

namespace AwAUI.Win32;

// 本目录（Input/）只含与 Win32 API 无关的纯逻辑：由 AwAUI.Platform.UnitTests 源码链接在任意系统上测试。

/// <summary><c>DIRECTMANIPULATION_STATUS</c> 枚举（与 Windows SDK <c>directmanipulation.h</c> 一致）。</summary>
internal enum Win32DirectManipulationStatus
{
    Building = 0,
    Enabled = 1,
    Disabled = 2,
    Running = 3,
    Inertia = 4,
    Ready = 5,
    Suspended = 6,
}

/// <summary>DirectManipulation 状态机输出的一条框架事件（可能是滚动指针事件，或捏合手势事件）。</summary>
internal readonly struct Win32DirectManipulationOutput
{
    public bool IsGesture { get; }
    public RawPointerEvent PointerEvent { get; }
    public RawGestureEvent GestureEvent { get; }

    Win32DirectManipulationOutput(RawPointerEvent pointer)
    {
        IsGesture = false;
        PointerEvent = pointer;
        GestureEvent = default;
    }

    Win32DirectManipulationOutput(RawGestureEvent gesture)
    {
        IsGesture = true;
        PointerEvent = default;
        GestureEvent = gesture;
    }

    public static Win32DirectManipulationOutput FromWheel(in RawPointerEvent e) => new(e);
    public static Win32DirectManipulationOutput FromGesture(in RawGestureEvent e) => new(e);
}

/// <summary>
/// Windows DirectManipulation 精密触控板手势的状态机（纯逻辑）：
/// <list type="bullet">
/// <item>接收 <c>OnViewportStatusChanged</c> 与 <c>OnContentUpdated</c> 的 2D 仿射变换矩阵 <c>[m11, m12, m21, m22, tx, ty]</c>。</item>
/// <item>自动区分双指平滑滚动（含 <see cref="ScrollPhase"/> 手指相位与 <see cref="RawPointerEvent.MomentumPhase"/> 系统惯性相位）与双指捏合缩放（<see cref="RawGestureEvent"/>）。</item>
/// <item>平移增量按渲染缩放 <c>renderScale</c> 换算成逻辑像素；符号与 AwAUI 滚轮约定一致（<c>tx</c> / <c>ty</c> 增大 = 内容向右 / 向下移动）。</item>
/// </list>
/// </summary>
internal sealed class Win32DirectManipulationTracker
{
    enum GestureMode : byte { None, Scroll, Pinch }

    const float ScaleThreshold = 1e-3f;
    const float TranslationEpsilon = 1e-4f;

    Win32DirectManipulationStatus _status = Win32DirectManipulationStatus.Ready;
    GestureMode _mode = GestureMode.None;
    bool _hasTransform;
    bool _scrollBegan;
    bool _momentumBegan;
    bool _pinchBegan;
    float _lastTx;
    float _lastTy;
    float _startScale = 1f;
    float _lastScale = 1f;

    /// <summary>视口当前是否处于需要每帧驱动 <c>IDirectManipulationUpdateManager::Update</c> 的活跃状态。</summary>
    public bool NeedsUpdate => _status is Win32DirectManipulationStatus.Running or Win32DirectManipulationStatus.Inertia;

    /// <summary>双指停在原处时没有平移增量，但手指阶段仍未结束。捏合和惯性均不计入。</summary>
    public bool HasScrollContact => _status == Win32DirectManipulationStatus.Running && _scrollBegan;

    /// <summary>当前是否正在跟踪一次触控板手势（平移、惯性或捏合）。</summary>
    public bool IsActive => _status is Win32DirectManipulationStatus.Running or Win32DirectManipulationStatus.Inertia || _mode != GestureMode.None;

    /// <summary>重置全部状态（例如窗口失去焦点、视口重建或释放时）。</summary>
    public void Reset()
    {
        _status = Win32DirectManipulationStatus.Ready;
        _mode = GestureMode.None;
        _hasTransform = false;
        _scrollBegan = false;
        _momentumBegan = false;
        _pinchBegan = false;
        _lastTx = 0f;
        _lastTy = 0f;
        _startScale = 1f;
        _lastScale = 1f;
    }

    /// <summary>
    /// 视口状态变化（<c>IDirectManipulationViewportEventHandler::OnViewportStatusChanged</c>）。
    /// 返回是否需要调用方在状态回到 <c>Ready</c> 时把内容变换归位，并向 <paramref name="emit"/> 写出阶段结束 / 取消事件。
    /// </summary>
    public bool OnStatusChanged(
        Win32DirectManipulationStatus current,
        Win32DirectManipulationStatus previous,
        Point position,
        PointerButtons buttons,
        KeyModifiers modifiers,
        TimeSpan timestamp,
        Action<Win32DirectManipulationOutput> emit)
    {
        _ = previous;
        var prev = _status;
        _status = current;

        if (current == Win32DirectManipulationStatus.Running)
        {
            // 若从上一轮惯性直接被手指再次接管：先结束上一轮惯性相位
            if (prev == Win32DirectManipulationStatus.Inertia && _momentumBegan)
            {
                emit(Win32DirectManipulationOutput.FromWheel(RawPointerEvent.CreateWheel(
                    position, 0f, 0f, WheelDeltaMode.Pixel, precise: true,
                    ScrollPhase.None, ScrollPhase.Ended, buttons, modifiers, timestamp, PointerType.Touch)));
                _momentumBegan = false;
            }
            if (prev != Win32DirectManipulationStatus.Running)
            {
                _mode = GestureMode.None;
                _hasTransform = false;
                _scrollBegan = false;
                _pinchBegan = false;
                _startScale = 1f;
                _lastScale = 1f;
            }
            return false;
        }

        if (current == Win32DirectManipulationStatus.Inertia)
        {
            // 手指抬起进入系统惯性：先收尾手指相位（Ended），后续 OnContentUpdated 发出 MomentumPhase.Began/Changed
            if (_mode == GestureMode.Scroll && _scrollBegan)
            {
                emit(Win32DirectManipulationOutput.FromWheel(RawPointerEvent.CreateWheel(
                    position, 0f, 0f, WheelDeltaMode.Pixel, precise: true,
                    ScrollPhase.Ended, ScrollPhase.None, buttons, modifiers, timestamp, PointerType.Touch)));
                _scrollBegan = false;
            }
            else if (_mode == GestureMode.Pinch && _pinchBegan)
            {
                // 捏合不启用惯性；若系统仍短暂过渡到 Inertia，立即结束捏合
                emit(Win32DirectManipulationOutput.FromGesture(RawGestureEvent.CreatePinch(
                    RawGesturePhase.Ended, position, _lastScale, 0f, modifiers, timestamp, fingerCount: 2)));
                _pinchBegan = false;
                _mode = GestureMode.None;
            }
            return false;
        }

        if (current is Win32DirectManipulationStatus.Ready or Win32DirectManipulationStatus.Disabled or Win32DirectManipulationStatus.Suspended)
        {
            bool cancelled = current is Win32DirectManipulationStatus.Disabled or Win32DirectManipulationStatus.Suspended;
            FlushTerminal(cancelled, position, buttons, modifiers, timestamp, emit);
            return current == Win32DirectManipulationStatus.Ready;
        }

        return false;
    }

    /// <summary>
    /// 内容变换更新（<c>IDirectManipulationViewportEventHandler::OnContentUpdated</c>）。
    /// <paramref name="scale"/> 为矩阵的 <c>m11</c>，<paramref name="tx"/>/<paramref name="ty"/> 为 <c>m31</c>/<c>m32</c>（物理像素）。
    /// </summary>
    public void OnContentUpdated(
        float scale,
        float tx,
        float ty,
        double renderScale,
        Point position,
        PointerButtons buttons,
        KeyModifiers modifiers,
        TimeSpan timestamp,
        Action<Win32DirectManipulationOutput> emit)
    {
        if (_status is not (Win32DirectManipulationStatus.Running or Win32DirectManipulationStatus.Inertia))
            return;

        if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0f) scale = 1f;
        if (float.IsNaN(tx) || float.IsInfinity(tx)) tx = _lastTx;
        if (float.IsNaN(ty) || float.IsInfinity(ty)) ty = _lastTy;
        double invDpi = renderScale > 0 && !double.IsNaN(renderScale) && !double.IsInfinity(renderScale) ? 1.0 / renderScale : 1.0;

        if (!_hasTransform)
        {
            _hasTransform = true;
            _lastTx = tx;
            _lastTy = ty;
            _startScale = scale;
            _lastScale = 1f;
            // 若首帧矩阵本身已带有明显缩放（相对 1.0），以 1.0 为基准立即进入 Pinch
            if (Math.Abs(scale - 1f) > ScaleThreshold && _status == Win32DirectManipulationStatus.Running)
            {
                _startScale = 1f;
                EmitPinch(scale, position, modifiers, timestamp, emit);
            }
            return;
        }

        float normalizedScale = RawGestureEvent.SanitizeScale(scale / (_startScale > 0f ? _startScale : 1f));
        float dxDip = (float)((tx - _lastTx) * invDpi);
        float dyDip = (float)((ty - _lastTy) * invDpi);
        _lastTx = tx;
        _lastTy = ty;

        // 判定模式：在 Running 阶段出现明显缩放则锁定为 Pinch；否则为 Scroll
        if (_mode == GestureMode.None)
        {
            if (_status == Win32DirectManipulationStatus.Running && Math.Abs(normalizedScale - 1f) > ScaleThreshold)
            {
                _mode = GestureMode.Pinch;
            }
            else if (Math.Abs(dxDip) > TranslationEpsilon || Math.Abs(dyDip) > TranslationEpsilon)
            {
                _mode = GestureMode.Scroll;
            }
            else
            {
                return;
            }
        }

        if (_mode == GestureMode.Pinch)
        {
            if (_status != Win32DirectManipulationStatus.Running) return;
            EmitPinch(normalizedScale, position, modifiers, timestamp, emit);
            return;
        }

        // Scroll 模式
        if (Math.Abs(dxDip) <= TranslationEpsilon && Math.Abs(dyDip) <= TranslationEpsilon)
            return;

        if (_status == Win32DirectManipulationStatus.Running)
        {
            var phase = _scrollBegan ? ScrollPhase.Changed : ScrollPhase.Began;
            _scrollBegan = true;
            emit(Win32DirectManipulationOutput.FromWheel(RawPointerEvent.CreateWheel(
                position, dxDip, dyDip, WheelDeltaMode.Pixel, precise: true,
                phase, ScrollPhase.None, buttons, modifiers, timestamp, PointerType.Touch)));
        }
        else if (_status == Win32DirectManipulationStatus.Inertia)
        {
            var momentum = _momentumBegan ? ScrollPhase.Changed : ScrollPhase.Began;
            _momentumBegan = true;
            emit(Win32DirectManipulationOutput.FromWheel(RawPointerEvent.CreateWheel(
                position, dxDip, dyDip, WheelDeltaMode.Pixel, precise: true,
                ScrollPhase.None, momentum, buttons, modifiers, timestamp, PointerType.Touch)));
        }
    }

    void EmitPinch(float normalizedScale, Point position, KeyModifiers modifiers, TimeSpan timestamp,
        Action<Win32DirectManipulationOutput> emit)
    {
        float deltaScale = normalizedScale - _lastScale;
        if (_pinchBegan && Math.Abs(deltaScale) <= 1e-6f) return;
        var phase = _pinchBegan ? RawGesturePhase.Changed : RawGesturePhase.Began;
        _pinchBegan = true;
        _mode = GestureMode.Pinch;
        _lastScale = normalizedScale;
        emit(Win32DirectManipulationOutput.FromGesture(RawGestureEvent.CreatePinch(
            phase, position, normalizedScale, deltaScale, modifiers, timestamp, fingerCount: 2)));
    }

    void FlushTerminal(
        bool cancelled,
        Point position,
        PointerButtons buttons,
        KeyModifiers modifiers,
        TimeSpan timestamp,
        Action<Win32DirectManipulationOutput> emit)
    {
        if (_mode == GestureMode.Pinch && _pinchBegan)
        {
            emit(Win32DirectManipulationOutput.FromGesture(RawGestureEvent.CreatePinch(
                cancelled ? RawGesturePhase.Cancelled : RawGesturePhase.Ended,
                position, _lastScale, 0f, modifiers, timestamp, fingerCount: 2)));
        }
        else if (_mode == GestureMode.Scroll)
        {
            if (_momentumBegan)
            {
                emit(Win32DirectManipulationOutput.FromWheel(RawPointerEvent.CreateWheel(
                    position, 0f, 0f, WheelDeltaMode.Pixel, precise: true,
                    ScrollPhase.None, cancelled ? ScrollPhase.Cancelled : ScrollPhase.Ended,
                    buttons, modifiers, timestamp, PointerType.Touch)));
            }
            else if (_scrollBegan)
            {
                emit(Win32DirectManipulationOutput.FromWheel(RawPointerEvent.CreateWheel(
                    position, 0f, 0f, WheelDeltaMode.Pixel, precise: true,
                    cancelled ? ScrollPhase.Cancelled : ScrollPhase.Ended, ScrollPhase.None,
                    buttons, modifiers, timestamp, PointerType.Touch)));
            }
        }

        _mode = GestureMode.None;
        _hasTransform = false;
        _scrollBegan = false;
        _momentumBegan = false;
        _pinchBegan = false;
        _lastTx = 0f;
        _lastTy = 0f;
        _startScale = 1f;
        _lastScale = 1f;
    }
}
