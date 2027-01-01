using System;
using System.Collections.Generic;
using AwAUI.Platform;
using Foundation;
using UIKit;

namespace AwAUI.iOS;

internal sealed class IosTouchState
{
    struct Entry
    {
        public IntPtr Handle;
        public long Id;
    }

    readonly Entry[] _slots = new Entry[16];
    Dictionary<IntPtr, long>? _overflow;
    long _nextId = 1;

    public long GetOrCreateId(UITouch touch)
    {
        IntPtr handle = touch.Handle.Handle;
        if (handle == IntPtr.Zero) return _nextId++;

        int freeIndex = -1;
        var slots = _slots;
        for (int i = 0; i < slots.Length; i++)
        {
            IntPtr slotHandle = slots[i].Handle;
            if (slotHandle == handle)
                return slots[i].Id;
            if (freeIndex < 0 && slotHandle == IntPtr.Zero)
                freeIndex = i;
        }

        if (_overflow is not null && _overflow.TryGetValue(handle, out long existingId))
            return existingId;

        long id = _nextId++;
        if (freeIndex >= 0)
        {
            slots[freeIndex].Handle = handle;
            slots[freeIndex].Id = id;
        }
        else
        {
            _overflow ??= new Dictionary<IntPtr, long>();
            _overflow[handle] = id;
        }
        return id;
    }

    public void Remove(UITouch touch)
    {
        IntPtr handle = touch.Handle.Handle;
        if (handle == IntPtr.Zero) return;

        var slots = _slots;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].Handle == handle)
            {
                slots[i].Handle = IntPtr.Zero;
                slots[i].Id = 0;
                return;
            }
        }
        _overflow?.Remove(handle);
    }
}

/// <summary>把 <see cref="UITouch"/> 与 <see cref="UIPress"/> 翻译为 <see cref="IWindowEvents"/>。</summary>
internal static class IosInput
{
    public static void DispatchTouches(IosWindow window, UIView view, IosTouchState state, NSSet touches, UIEvent? evt)
    {
        var events = window.Events;
        if (events is null || touches.Count == 0) return;

        // 单指触摸（点击、滚动、拖拽，占移动端 99% 场景）直接走 AnyObject，避免 NSSet.GetEnumerator() 的每帧托管枚举器分配。
        if (touches.Count == 1)
        {
            if (touches.AnyObject is UITouch singleTouch)
                DispatchSingleTouch(events, view, state, singleTouch, evt);
            return;
        }

        foreach (NSObject obj in touches)
        {
            if (obj is UITouch touch)
                DispatchSingleTouch(events, view, state, touch, evt);
        }
    }

    static void DispatchSingleTouch(IWindowEvents events, UIView view, IosTouchState state, UITouch touch, UIEvent? evt)
    {
        long pointerId = state.GetOrCreateId(touch);
        int phase = (int)touch.Phase;
        int touchType = (int)touch.Type;

        // Apple Pencil 笔迹需要 240Hz 合并/预测采样保持书写平滑；
        // 普通手指直接触摸在 iOS 上已按 VSync 频率（60/120Hz）派发，直接消费主采样点即可，
        // 避免每帧分配 UITouch[] 托管数组并把单帧命中测试/手势派发放大 2–4 倍。
        UITouch[]? coalesced = phase == IosInputMapping.TouchPhaseMoved && touchType == IosInputMapping.TouchTypePencil
            ? evt?.GetCoalescedTouches(touch)
            : null;
        if (coalesced is { Length: > 0 })
        {
            for (int i = 0; i < coalesced.Length; i++)
            {
                var sample = coalesced[i];
                var loc = sample.GetPreciseLocation(view);
                if (IosInputMapping.TryCreateTouchEvent(
                    phase, touchType, pointerId,
                    (double)loc.X, (double)loc.Y,
                    (double)sample.Force, (double)sample.MaximumPossibleForce,
                    sample.Timestamp, isPredicted: false, out var pe))
                {
                    events.OnPointer(pe);
                }
            }
        }
        else
        {
            var loc = touchType == IosInputMapping.TouchTypePencil
                ? touch.GetPreciseLocation(view)
                : touch.LocationInView(view);
            if (IosInputMapping.TryCreateTouchEvent(
                phase, touchType, pointerId,
                (double)loc.X, (double)loc.Y,
                (double)touch.Force, (double)touch.MaximumPossibleForce,
                touch.Timestamp, isPredicted: false, out var pe))
            {
                events.OnPointer(pe);
            }
        }

        if (phase == IosInputMapping.TouchPhaseMoved
            && touchType == IosInputMapping.TouchTypePencil
            && evt?.GetPredictedTouches(touch) is { Length: > 0 } predicted)
        {
            for (int i = 0; i < predicted.Length; i++)
            {
                var sample = predicted[i];
                var loc = sample.LocationInView(view);
                if (IosInputMapping.TryCreateTouchEvent(
                    phase, touchType, pointerId,
                    (double)loc.X, (double)loc.Y,
                    (double)sample.Force, (double)sample.MaximumPossibleForce,
                    sample.Timestamp, isPredicted: true, out var pe))
                {
                    events.OnPointer(pe);
                }
            }
        }

        if (phase is IosInputMapping.TouchPhaseEnded or IosInputMapping.TouchPhaseCancelled)
            state.Remove(touch);
    }

    public static bool DispatchPresses(IosWindow window, NSSet<UIPress> presses, bool isDown)
    {
        var events = window.Events;
        if (events is null) return false;

        bool handled = false;
        foreach (UIPress press in presses)
        {
            var key = press.Key;
            if (key is null) continue;
            var physical = IosInputMapping.MapHidUsage((long)key.KeyCode);
            var mods = IosInputMapping.MapModifiers((long)key.ModifierFlags);
            string? chars = key.Characters;
            var raw = new RawKeyEvent(
                isDown ? RawKeyEventType.Down : RawKeyEventType.Up,
                physical,
                mods,
                isRepeat: false,
                nativeCode: (int)key.KeyCode,
                TimeSpan.FromSeconds(press.Timestamp),
                string.IsNullOrEmpty(chars) ? null : chars);
            events.OnKey(raw);
            if (isDown && !string.IsNullOrEmpty(chars) && window.TextInput?.Client is null && (mods & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
                events.OnTextInput(chars);
            handled = true;
        }
        return handled;
    }
}
