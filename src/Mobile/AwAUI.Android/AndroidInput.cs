using System;
using Android.Views;
using AwAUI.Platform;

namespace AwAUI.Android;

/// <summary>
/// 把 Android <see cref="MotionEvent"/> 与 <see cref="KeyEvent"/> 翻译为 <see cref="IWindowEvents"/> 回调。
/// </summary>
internal static class AndroidInput
{
    public static bool DispatchMotionEvent(AndroidWindow window, MotionEvent e)
    {
        var events = window.Events;
        if (events is null) return false;

        double density = window.RenderScale;
        int action = (int)e.ActionMasked;
        int buttonState = (int)e.ButtonState;
        int metaState = (int)e.MetaState;

        if (action == AndroidInputMapping.ActionScroll)
        {
            float h = e.GetAxisValue(Axis.Hscroll);
            float v = e.GetAxisValue(Axis.Vscroll);
            var wheel = AndroidInputMapping.CreateWheelEvent(
                e.GetX(), e.GetY(), density, h, v,
                (int)e.GetToolType(0), buttonState, metaState, e.EventTime);
            events.OnPointer(wheel);
            return true;
        }

        if (action == AndroidInputMapping.ActionMove)
        {
            int history = e.HistorySize;
            int count = e.PointerCount;
            for (int h = 0; h < history; h++)
            {
                long histTime = e.GetHistoricalEventTime(h);
                for (int p = 0; p < count; p++)
                {
                    if (AndroidInputMapping.TryCreatePointerEvent(
                        action,
                        e.GetPointerId(p),
                        e.GetHistoricalX(p, h),
                        e.GetHistoricalY(p, h),
                        density,
                        e.GetHistoricalPressure(p, h),
                        (int)e.GetToolType(p),
                        buttonState,
                        metaState,
                        histTime,
                        out var pe))
                    {
                        events.OnPointer(pe);
                    }
                }
            }
        }

        int pointerCount = e.PointerCount;
        int actionIndex = e.ActionIndex;
        bool isSinglePointerAction = action is AndroidInputMapping.ActionDown
            or AndroidInputMapping.ActionUp
            or AndroidInputMapping.ActionPointerDown
            or AndroidInputMapping.ActionPointerUp;

        if (isSinglePointerAction && actionIndex >= 0 && actionIndex < pointerCount)
        {
            if (AndroidInputMapping.TryCreatePointerEvent(
                action,
                e.GetPointerId(actionIndex),
                e.GetX(actionIndex),
                e.GetY(actionIndex),
                density,
                e.GetPressure(actionIndex),
                (int)e.GetToolType(actionIndex),
                buttonState,
                metaState,
                e.EventTime,
                out var pe))
            {
                events.OnPointer(pe);
                return true;
            }
            return false;
        }

        bool dispatched = false;
        for (int p = 0; p < pointerCount; p++)
        {
            if (AndroidInputMapping.TryCreatePointerEvent(
                action,
                e.GetPointerId(p),
                e.GetX(p),
                e.GetY(p),
                density,
                e.GetPressure(p),
                (int)e.GetToolType(p),
                buttonState,
                metaState,
                e.EventTime,
                out var pe))
            {
                events.OnPointer(pe);
                dispatched = true;
            }
        }
        return dispatched;
    }

    public static bool DispatchKeyEvent(AndroidWindow window, KeyEvent e, bool isDown)
    {
        var events = window.Events;
        if (events is null) return false;

        var physical = AndroidInputMapping.MapKeyCode((int)e.KeyCode);
        var modifiers = AndroidInputMapping.MapMetaState((int)e.MetaState);
        int unicode = e.GetUnicodeChar(e.MetaState);
        string? logical = unicode > 0 ? char.ConvertFromUtf32(unicode) : null;

        var raw = new RawKeyEvent(
            isDown ? RawKeyEventType.Down : RawKeyEventType.Up,
            physical,
            modifiers,
            isRepeat: e.RepeatCount > 0,
            nativeCode: (int)e.KeyCode,
            TimeSpan.FromMilliseconds(e.EventTime),
            logical);
        events.OnKey(raw);

        if (isDown && unicode > 0 && window.TextInput?.Client is null && (modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
            events.OnTextInput(char.ConvertFromUtf32(unicode));

        return physical != PhysicalKey.Unknown || unicode > 0;
    }
}
