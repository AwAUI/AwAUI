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

        int pointerCount = e.PointerCount;
        if (pointerCount <= 0) return false;

        bool isSinglePointerAction = action is AndroidInputMapping.ActionDown
            or AndroidInputMapping.ActionUp
            or AndroidInputMapping.ActionPointerDown
            or AndroidInputMapping.ActionPointerUp;

        long eventTime = e.EventTime;

        if (isSinglePointerAction)
        {
            int actionIndex = e.ActionIndex;
            if (actionIndex >= 0 && actionIndex < pointerCount)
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
                    eventTime,
                    out var pe))
                {
                    events.OnPointer(pe);
                    return true;
                }
                return false;
            }
        }

        if (action == AndroidInputMapping.ActionMove)
        {
            Span<int> pointerIds = pointerCount <= 16 ? stackalloc int[pointerCount] : new int[pointerCount];
            Span<int> toolTypes = pointerCount <= 16 ? stackalloc int[pointerCount] : new int[pointerCount];
            for (int p = 0; p < pointerCount; p++)
            {
                pointerIds[p] = e.GetPointerId(p);
                toolTypes[p] = (int)e.GetToolType(p);
            }

            int history = e.HistorySize;
            for (int h = 0; h < history; h++)
            {
                long histTime = e.GetHistoricalEventTime(h);
                for (int p = 0; p < pointerCount; p++)
                {
                    if (AndroidInputMapping.TryCreatePointerEvent(
                        action,
                        pointerIds[p],
                        e.GetHistoricalX(p, h),
                        e.GetHistoricalY(p, h),
                        density,
                        e.GetHistoricalPressure(p, h),
                        toolTypes[p],
                        buttonState,
                        metaState,
                        histTime,
                        out var pe))
                    {
                        events.OnPointer(pe);
                    }
                }
            }

            bool moveDispatched = false;
            for (int p = 0; p < pointerCount; p++)
            {
                if (AndroidInputMapping.TryCreatePointerEvent(
                    action,
                    pointerIds[p],
                    e.GetX(p),
                    e.GetY(p),
                    density,
                    e.GetPressure(p),
                    toolTypes[p],
                    buttonState,
                    metaState,
                    eventTime,
                    out var pe))
                {
                    events.OnPointer(pe);
                    moveDispatched = true;
                }
            }
            return moveDispatched;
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
                eventTime,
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

        int keyCode = (int)e.KeyCode;
        // Android TV 上焦点经过文本框时不自动弹出软键盘；当用户按遥控器 OK（DPAD_CENTER / BUTTON_A）时先唤出 TV IME。
        if (window.TryConsumeTvImeActivationKey(keyCode, isDown))
            return true;

        var metaState = e.MetaState;
        var physical = AndroidInputMapping.MapKeyCode(keyCode);
        var modifiers = AndroidInputMapping.MapMetaState((int)metaState);
        int unicode = e.GetUnicodeChar(metaState);
        string? logical = unicode > 0 ? char.ConvertFromUtf32(unicode) : null;

        var raw = new RawKeyEvent(
            isDown ? RawKeyEventType.Down : RawKeyEventType.Up,
            physical,
            modifiers,
            isRepeat: e.RepeatCount > 0,
            nativeCode: keyCode,
            TimeSpan.FromMilliseconds(e.EventTime),
            logical);
        events.OnKey(raw);

        if (isDown && logical is not null && window.TextInput?.Client is null && (modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
            events.OnTextInput(logical);

        return physical != PhysicalKey.Unknown || unicode > 0;
    }
}
