using AwAUI.MacOS;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>桌面触摸 / 手写笔 / 压感输入的平台纯逻辑（Win32 与 macOS 的解析、归一与编号约定）。</summary>
public class DesktopPointerInputTests
{
    [Theory]
    [InlineData(Win32Pointer.TypeTouch, PointerType.Touch)]
    [InlineData(Win32Pointer.TypeTouchpad, PointerType.Touch)]
    [InlineData(Win32Pointer.TypePen, PointerType.Pen)]
    [InlineData(Win32Pointer.TypeMouse, PointerType.Mouse)]
    [InlineData(Win32Pointer.TypePointer, PointerType.Mouse)]
    public void Win32_pointer_types_map_to_the_pointer_model(uint type, PointerType expected)
    {
        Assert.Equal(expected, Win32Pointer.MapDevice(type));
    }

    [Fact]
    public void Win32_only_screen_positioned_devices_become_contacts()
    {
        Assert.True(Win32Pointer.IsContactDevice(Win32Pointer.TypeTouch));
        Assert.True(Win32Pointer.IsContactDevice(Win32Pointer.TypePen));
        Assert.False(Win32Pointer.IsContactDevice(Win32Pointer.TypeMouse));
        // 精密触控板原始触点在设备空间，不是屏幕坐标
        Assert.False(Win32Pointer.IsContactDevice(Win32Pointer.TypeTouchpad));
    }

    [Fact]
    public void Win32_pointer_flags_and_button_change_type_map_to_buttons()
    {
        uint flags = Win32Pointer.FlagFirstButton | Win32Pointer.FlagThirdButton | Win32Pointer.FlagFifthButton;
        Assert.Equal(PointerButtons.Left | PointerButtons.Middle | PointerButtons.X2, Win32Pointer.ButtonsFromFlags(flags));
        Assert.Equal(PointerButtons.None, Win32Pointer.ButtonsFromFlags(Win32Pointer.FlagInRange | Win32Pointer.FlagInContact));

        Assert.Equal(PointerButtons.Left, Win32Pointer.ChangedButton(Win32Pointer.ChangeFirstDown, RawPointerEventType.Down));
        Assert.Equal(PointerButtons.Right, Win32Pointer.ChangedButton(Win32Pointer.ChangeSecondUp, RawPointerEventType.Up));
        Assert.Equal(PointerButtons.Middle, Win32Pointer.ChangedButton(Win32Pointer.ChangeThirdDown, RawPointerEventType.Down));
        Assert.Equal(PointerButtons.X1, Win32Pointer.ChangedButton(Win32Pointer.ChangeFourthUp, RawPointerEventType.Up));
        Assert.Equal(PointerButtons.X2, Win32Pointer.ChangedButton(Win32Pointer.ChangeFifthDown, RawPointerEventType.Down));
        // 触摸接触没有独立的按钮迁移类型：down/up 仍按 Left（与移动端后端一致）
        Assert.Equal(PointerButtons.Left, Win32Pointer.ChangedButton(Win32Pointer.ChangeNone, RawPointerEventType.Down));
        Assert.Equal(PointerButtons.None, Win32Pointer.ChangedButton(Win32Pointer.ChangeNone, RawPointerEventType.Move));
    }

    [Fact]
    public void Win32_pointer_messages_map_including_cancellation()
    {
        Assert.True(Win32Pointer.TryMapEventType(Win32Pointer.MessageDown, 0, out var type));
        Assert.Equal(RawPointerEventType.Down, type);
        Assert.True(Win32Pointer.TryMapEventType(Win32Pointer.MessageUp, 0, out type));
        Assert.Equal(RawPointerEventType.Up, type);
        Assert.True(Win32Pointer.TryMapEventType(Win32Pointer.MessageEnter, 0, out type));
        Assert.Equal(RawPointerEventType.Enter, type);
        Assert.True(Win32Pointer.TryMapEventType(Win32Pointer.MessageLeave, 0, out type));
        Assert.Equal(RawPointerEventType.Leave, type);
        Assert.True(Win32Pointer.TryMapEventType(Win32Pointer.MessageUpdate, 0, out type));
        Assert.Equal(RawPointerEventType.Move, type);
        Assert.True(Win32Pointer.TryMapEventType(Win32Pointer.MessageUpdate, Win32Pointer.FlagCanceled, out type));
        Assert.Equal(RawPointerEventType.Cancel, type);
        Assert.True(Win32Pointer.TryMapEventType(Win32Pointer.MessageCaptureChanged, 0, out type));
        Assert.Equal(RawPointerEventType.Cancel, type);
        Assert.False(Win32Pointer.TryMapEventType(Win32Pointer.MessageWheel, 0, out _));
    }

    [Fact]
    public void Win32_pressure_is_normalized_to_w3c_range()
    {
        Assert.Equal(0.5f, Win32Pointer.NormalizePressure(512, hasPressure: true, inContact: true), 4);
        Assert.Equal(1f, Win32Pointer.NormalizePressure(1024, true, true));
        Assert.Equal(1f, Win32Pointer.NormalizePressure(2000, true, true));
        Assert.Equal(0.5f, Win32Pointer.NormalizePressure(0, hasPressure: false, inContact: true));
        Assert.Equal(0f, Win32Pointer.NormalizePressure(1024, true, inContact: false));
    }

    [Fact]
    public void Win32_synthetic_touch_or_pen_mouse_messages_are_detected_even_when_sign_extended()
    {
        Assert.True(Win32Pointer.IsSyntheticTouchOrPenMouseMessage(0xFF515700));
        Assert.True(Win32Pointer.IsSyntheticTouchOrPenMouseMessage(0xFF515780));
        Assert.True(Win32Pointer.IsSyntheticTouchOrPenMouseMessage(unchecked((int)0xFF515780)));
        Assert.False(Win32Pointer.IsSyntheticTouchOrPenMouseMessage(0));
        Assert.False(Win32Pointer.IsSyntheticTouchOrPenMouseMessage(0xFF515600));
    }

    [Fact]
    public void Win32_continuous_pointer_wheel_bypasses_page_quantization()
    {
        var translator = new Win32WheelTranslator { LinesPerNotch = Win32WheelTranslator.WheelPageScroll };
        var size = new Size(800, 600);
        Assert.True(translator.Translate(false, Win32WheelTranslator.WheelDelta, size, out _, out float dy, out var mode, out bool precise, forcePrecise: true));
        Assert.True(precise);
        Assert.Equal(WheelDeltaMode.Pixel, mode);
        Assert.Equal(100, dy, 3);

        // 不强制精确时保持既有按页累加行为
        translator = new Win32WheelTranslator { LinesPerNotch = Win32WheelTranslator.WheelPageScroll };
        Assert.True(translator.Translate(false, Win32WheelTranslator.WheelDelta, size, out _, out dy, out mode, out precise));
        Assert.False(precise);
        Assert.Equal(WheelDeltaMode.Page, mode);
        Assert.Equal(600, dy);
    }

    [Theory]
    [InlineData(MacPointerInput.EventTypeTabletPoint, 0L, true)]
    [InlineData(1UL, MacPointerInput.SubtypeTabletPoint, true)]
    [InlineData(MacPointerInput.EventTypeTabletProximity, 0L, false)]
    [InlineData(1UL, MacPointerInput.SubtypeTouch, false)]
    public void Mac_tablet_point_detection_covers_native_events_and_mouse_subtypes(ulong type, long subtype, bool expected)
    {
        Assert.Equal(expected, MacPointerInput.IsTabletPoint(type, subtype));
    }

    [Fact]
    public void Mac_tablet_button_mask_maps_tip_and_barrel_buttons()
    {
        Assert.Equal(PointerButtons.None, MacPointerInput.TabletButtons(0));
        Assert.Equal(PointerButtons.Left, MacPointerInput.TabletButtons(MacPointerInput.PenTipMask));
        Assert.Equal(PointerButtons.Right, MacPointerInput.TabletButtons(MacPointerInput.PenLowerSideMask));
        Assert.Equal(PointerButtons.Middle, MacPointerInput.TabletButtons(MacPointerInput.PenUpperSideMask));
        Assert.Equal(PointerButtons.Left | PointerButtons.Right,
            MacPointerInput.TabletButtons(MacPointerInput.PenTipMask | MacPointerInput.PenLowerSideMask));
    }

    [Fact]
    public void Mac_first_tablet_button_transition_supplies_changed_button_and_direction()
    {
        var changed = MacPointerInput.FirstButtonTransition(PointerButtons.None, PointerButtons.Left, out var type);
        Assert.Equal((PointerButtons.Left, RawPointerEventType.Down), (changed, type));
        changed = MacPointerInput.FirstButtonTransition(PointerButtons.Left | PointerButtons.Right, PointerButtons.Right, out type);
        Assert.Equal((PointerButtons.Left, RawPointerEventType.Up), (changed, type));
        changed = MacPointerInput.FirstButtonTransition(PointerButtons.Right, PointerButtons.Right, out type);
        Assert.Equal((PointerButtons.None, RawPointerEventType.Move), (changed, type));
    }

    [Fact]
    public void Mac_pressure_is_clamped_and_inactive_events_report_zero()
    {
        Assert.Equal(0.5f, MacPointerInput.ClampPressure(0.5), 4);
        Assert.Equal(1f, MacPointerInput.ClampPressure(2));
        Assert.Equal(0f, MacPointerInput.ClampPressure(-1));
        Assert.Equal(0f, MacPointerInput.ClampPressure(double.NaN));

        Assert.Equal(0.5f, MacPointerInput.ResolvePressure(0, pressureSensitive: false, active: true));
        Assert.Equal(0f, MacPointerInput.ResolvePressure(0, pressureSensitive: false, active: false));
        Assert.Equal(0.25f, MacPointerInput.ResolvePressure(0.25, pressureSensitive: true, active: true), 4);
        Assert.Equal(0f, MacPointerInput.PressureForEvent(0.8, true, RawPointerEventType.Up, PointerButtons.None));
        Assert.Equal(0f, MacPointerInput.PressureForEvent(0.8, true, RawPointerEventType.Leave, PointerButtons.None));
        Assert.Equal(0.8f, MacPointerInput.PressureForEvent(0.8, true, RawPointerEventType.Move, PointerButtons.Left), 4);
    }

    [Fact]
    public void Mac_pen_and_touch_pointer_ids_use_disjoint_stable_namespaces()
    {
        long pen = MacPointerInput.TabletPointerId(42);
        long samePen = MacPointerInput.TabletPointerId(42);
        long touch = MacPointerInput.TouchPointerId(42, 7);
        Assert.Equal(pen, samePen);
        Assert.NotEqual(0, pen);
        Assert.NotEqual(pen, touch);
        Assert.NotEqual(MacPointerInput.TouchPointerId(1, 7), MacPointerInput.TouchPointerId(2, 7));
    }

    [Fact]
    public void Mac_positions_flip_y_and_normalized_touch_positions_are_clamped()
    {
        Assert.Equal(new Point(10, 30), MacPointerInput.PositionInView(10, 20, 50));
        Assert.Equal(new Point(50, 25), MacPointerInput.NormalizedTouchPosition(0.5, 0.5, 100, 50));
        Assert.Equal(new Point(100, 0), MacPointerInput.NormalizedTouchPosition(2, 1, 100, 50));
        Assert.Equal(new Point(0, 50), MacPointerInput.NormalizedTouchPosition(-1, 0, 100, 50));
    }

    [Fact]
    public void Mac_event_property_guards_match_nsevent_validity()
    {
        Assert.True(MacPointerInput.CanReadSubtype(MacPointerInput.EventTypeMouseMoved));
        Assert.True(MacPointerInput.CanReadSubtype(MacPointerInput.EventTypeScrollWheel));
        Assert.False(MacPointerInput.CanReadSubtype(MacPointerInput.EventTypeMouseEntered));
        Assert.False(MacPointerInput.CanReadSubtype(MacPointerInput.EventTypeMouseExited));

        Assert.True(MacPointerInput.CanReadPressure(MacPointerInput.EventTypeLeftMouseDown));
        Assert.True(MacPointerInput.CanReadPressure(MacPointerInput.EventTypeLeftMouseDragged));
        Assert.True(MacPointerInput.CanReadPressure(MacPointerInput.EventTypeTabletPoint));
        Assert.True(MacPointerInput.CanReadPressure(MacPointerInput.EventTypePressure));
        Assert.False(MacPointerInput.CanReadPressure(MacPointerInput.EventTypeMouseMoved));
        Assert.False(MacPointerInput.CanReadPressure(MacPointerInput.EventTypeMouseEntered));
    }

    [Fact]
    public void Mac_touch_scroll_detection_uses_subtype_or_phases()
    {
        Assert.True(MacPointerInput.IsTouchScrollDevice(MacPointerInput.SubtypeTouch, 0, 0));
        Assert.True(MacPointerInput.IsTouchScrollDevice(0, 1, 0));
        Assert.True(MacPointerInput.IsTouchScrollDevice(0, 0, 2));
        Assert.False(MacPointerInput.IsTouchScrollDevice(0, 0, 0));
    }
}
