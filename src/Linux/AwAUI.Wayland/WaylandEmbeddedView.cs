using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.Wayland;

/// <summary>
/// 由应用侧提交缓冲区的子表面。子表面使用空输入区，坐标、键盘和抓取仍归父窗口管理。
/// 带独立 Wayland 输入处理的外部 wl_surface 不参与此路由。
/// </summary>
internal interface IWaylandEmbeddedView : IDisposable
{
    IntPtr Surface { get; }
    void SetLayout(in NativeViewLayout layout, in WaylandSubsurfaceGeometry geometry);
    void SetFocus(bool focused);
    void Pointer(in RawPointerEvent e, RawPointerEventType type);
    void Key(uint key, uint keysym, uint time, bool down, KeyModifiers modifiers);
}

internal sealed partial class WaylandNativeViewHostManager
{
    Dictionary<IntPtr, IWaylandEmbeddedView>? _views;
    WaylandNativeViewSlot? _focusedView;
    bool _windowFocused = true;
    WaylandNativeViewSlot? _hover;
    WaylandNativeViewSlot? _grab;
    Dictionary<long, WaylandNativeViewSlot>? _touchTargets;

    internal void Register(IWaylandEmbeddedView view) => (_views ??= new()).Add(view.Surface, view);

    internal void Unregister(IWaylandEmbeddedView view)
    {
        if (_views?.Remove(view.Surface) != true) return;
        for (int i = _slots.Count - 1; i >= 0; i--)
            if (_slots[i].View == view) _slots[i].Dispose();
    }

    internal void ForgetInput(WaylandNativeViewSlot slot)
    {
        if (slot.IsDisposed && slot == _focusedView) _focusedView = null;
        if (slot == _grab) _grab = null;
        if (slot == _hover) _hover = null;
        if (_touchTargets is { Count: > 0 })
            foreach (var pair in _touchTargets)
                if (pair.Value == slot) _touchTargets.Remove(pair.Key);
    }

    WaylandNativeViewSlot? HitTest(Point position)
    {
        WaylandNativeViewSlot? hit = null;
        foreach (var slot in _slots)
        {
            var g = slot.CurrentGeometry;
            if (slot.View is null || !g.IsVisible || slot.Subsurface == IntPtr.Zero) continue;
            if (position.X >= g.X && position.X < g.X + g.Width && position.Y >= g.Y && position.Y < g.Y + g.Height
                && (hit is null || g.ZOrder >= hit.CurrentGeometry.ZOrder))
                hit = slot;
        }
        return hit;
    }

    internal bool DispatchPointer(in RawPointerEvent e)
    {
        if (_views is not { Count: > 0 }) return false;

        WaylandNativeViewSlot? target;
        if (e.Device == PointerType.Touch)
        {
            if (e.Type == RawPointerEventType.Down)
            {
                target = HitTest(e.Position);
                if (target is not null) (_touchTargets ??= new())[e.PointerId] = target;
            }
            else
            {
                target = _touchTargets?.GetValueOrDefault(e.PointerId);
                if (e.Type is RawPointerEventType.Up or RawPointerEventType.Cancel)
                    _touchTargets?.Remove(e.PointerId);
            }
        }
        else
        {
            // 父窗口中开始的拖动不能在跨过子表面时中断。
            if (_grab is null && e.Type != RawPointerEventType.Down && (e.Buttons != PointerButtons.None || e.Type == RawPointerEventType.Up))
                return false;
            target = _grab ?? (e.Type == RawPointerEventType.Leave ? null : HitTest(e.Position));
            if (target != _hover)
            {
                _hover?.View?.Pointer(e, RawPointerEventType.Leave);
                _hover = target;
                if (e.Type != RawPointerEventType.Enter) target?.View?.Pointer(e, RawPointerEventType.Enter);
            }
            if (e.Type == RawPointerEventType.Down) _grab = target;
            if (e.Type is RawPointerEventType.Cancel or RawPointerEventType.Leave ||
                (e.Type == RawPointerEventType.Up && e.Buttons == PointerButtons.None)) _grab = null;
        }

        if (e.Type == RawPointerEventType.Down)
        {
            if (target is null) _focusedView?.Blur();
            else target.Focus();
        }
        if (target is null || target.IsDisposed) return false;
        target.View!.Pointer(e, e.Type);
        return true;
    }

    internal WaylandNativeViewSlot? FocusedSlot() =>
        _windowFocused && _focusedView is { CurrentGeometry.IsVisible: true } slot ? slot : null;

    internal void SetWindowFocus(bool focused)
    {
        _windowFocused = focused;
        if (_focusedView is { } slot) slot.View?.SetFocus(focused && slot.CurrentGeometry.IsVisible);
    }

    internal void SetFocus(WaylandNativeViewSlot slot, bool focused)
    {
        if (slot.View is null) return;
        if (focused)
        {
            if (slot != _focusedView) _focusedView?.Blur();
            _focusedView = slot;
        }
        else if (slot == _focusedView)
        {
            _focusedView = null;
        }
        slot.View.SetFocus(focused && _windowFocused && slot.CurrentGeometry.IsVisible);
    }

    internal static bool IsShortcut(PhysicalKey key, KeyModifiers modifiers) =>
        key is PhysicalKey.Escape or >= PhysicalKey.F1 and <= PhysicalKey.F12 or >= PhysicalKey.F13 and <= PhysicalKey.F24
        || ((modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0
            && (modifiers & KeyModifiers.AltGraph) == 0 && !PhysicalKeys.IsModifier(key));
}
