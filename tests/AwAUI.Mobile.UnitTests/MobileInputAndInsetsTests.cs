using AwAUI.Android;
using AwAUI.iOS;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

public class MobileInputAndInsetsTests
{
    [Theory]
    [InlineData(29, PhysicalKey.KeyA)]
    [InlineData(54, PhysicalKey.KeyZ)]
    [InlineData(7, PhysicalKey.Digit0)]
    [InlineData(16, PhysicalKey.Digit9)]
    [InlineData(66, PhysicalKey.Enter)]
    [InlineData(67, PhysicalKey.Backspace)]
    [InlineData(111, PhysicalKey.Escape)]
    [InlineData(61, PhysicalKey.Tab)]
    [InlineData(62, PhysicalKey.Space)]
    [InlineData(19, PhysicalKey.ArrowUp)]
    [InlineData(20, PhysicalKey.ArrowDown)]
    [InlineData(21, PhysicalKey.ArrowLeft)]
    [InlineData(22, PhysicalKey.ArrowRight)]
    [InlineData(131, PhysicalKey.F1)]
    [InlineData(142, PhysicalKey.F12)]
    [InlineData(9999, PhysicalKey.Unknown)]
    public void Android_keycode_maps_to_physical_key(int keyCode, PhysicalKey expected)
    {
        Assert.Equal(expected, AndroidInputMapping.MapKeyCode(keyCode));
    }

    [Fact]
    public void Android_meta_state_maps_modifiers()
    {
        int meta = AndroidInputMapping.MetaShiftOn | AndroidInputMapping.MetaCtrlOn | AndroidInputMapping.MetaAltOn | AndroidInputMapping.MetaMetaOn;
        var mods = AndroidInputMapping.MapMetaState(meta);
        Assert.Equal(KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta, mods);
    }

    [Fact]
    public void Android_motion_maps_touch_down_move_up_and_density()
    {
        Assert.True(AndroidInputMapping.TryCreatePointerEvent(
            AndroidInputMapping.ActionDown,
            pointerId: 3,
            xPx: 300f,
            yPx: 600f,
            density: 3.0,
            pressure: 0.8f,
            toolType: AndroidInputMapping.ToolTypeFinger,
            buttonState: 0,
            metaState: 0,
            eventTimeMs: 1234,
            out var down));

        Assert.Equal(RawPointerEventType.Down, down.Type);
        Assert.Equal(PointerType.Touch, down.Device);
        Assert.Equal(3, down.PointerId);
        Assert.Equal(100f, down.Position.X, 3);
        Assert.Equal(200f, down.Position.Y, 3);
        Assert.Equal(PointerButtons.Left, down.ChangedButton);
        Assert.Equal(PointerButtons.Left, down.Buttons);
        Assert.Equal(TimeSpan.FromMilliseconds(1234), down.Timestamp);

        Assert.True(AndroidInputMapping.TryCreatePointerEvent(
            AndroidInputMapping.ActionPointerUp,
            pointerId: 3,
            xPx: 300f,
            yPx: 600f,
            density: 3.0,
            pressure: 0f,
            toolType: AndroidInputMapping.ToolTypeStylus,
            buttonState: 0,
            metaState: 0,
            eventTimeMs: 1250,
            out var up));

        Assert.Equal(RawPointerEventType.Up, up.Type);
        Assert.Equal(PointerType.Pen, up.Device);
    }

    [Fact]
    public void Android_wheel_and_insets_convert_pixels_safely()
    {
        var wheel = AndroidInputMapping.CreateWheelEvent(
            xPx: 200f, yPx: 400f, density: 2.0,
            hScroll: 1f, vScroll: -2f,
            toolType: AndroidInputMapping.ToolTypeMouse,
            buttonState: 0, metaState: 0, eventTimeMs: 50);

        Assert.Equal(RawPointerEventType.Wheel, wheel.Type);
        Assert.Equal(100f, wheel.Position.X, 3);
        Assert.Equal(200f, wheel.Position.Y, 3);
        Assert.Equal(-100f, wheel.WheelDeltaX, 2);
        Assert.Equal(-200f, wheel.WheelDeltaY, 2);

        var insets = AndroidInputMapping.InsetsFromPixels(-10, 48, 0, 120, density: 2.0);
        Assert.Equal(new Thickness(0, 24, 0, 60), insets);
        Assert.Equal(1.0, AndroidInputMapping.NormalizeScale(double.NaN));
        Assert.Equal(1.0, AndroidInputMapping.NormalizeScale(0));
    }

    [Theory]
    [InlineData(0x04, PhysicalKey.KeyA)]
    [InlineData(0x1D, PhysicalKey.KeyZ)]
    [InlineData(0x1E, PhysicalKey.Digit1)]
    [InlineData(0x27, PhysicalKey.Digit0)]
    [InlineData(0x28, PhysicalKey.Enter)]
    [InlineData(0x29, PhysicalKey.Escape)]
    [InlineData(0x2A, PhysicalKey.Backspace)]
    [InlineData(0x3A, PhysicalKey.F1)]
    [InlineData(0x45, PhysicalKey.F12)]
    [InlineData(0x4F, PhysicalKey.ArrowRight)]
    [InlineData(0x52, PhysicalKey.ArrowUp)]
    [InlineData(0xE3, PhysicalKey.MetaLeft)]
    [InlineData(0xE7, PhysicalKey.MetaRight)]
    [InlineData(0xFFFF, PhysicalKey.Unknown)]
    public void Ios_hid_usage_maps_to_physical_key(long hidUsage, PhysicalKey expected)
    {
        Assert.Equal(expected, IosInputMapping.MapHidUsage(hidUsage));
    }

    [Fact]
    public void Ios_modifiers_and_touch_mapping_work_with_predicted_samples()
    {
        long flags = IosInputMapping.ModifierShift | IosInputMapping.ModifierControl | IosInputMapping.ModifierAlternate | IosInputMapping.ModifierCommand;
        Assert.Equal(KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta, IosInputMapping.MapModifiers(flags));

        Assert.True(IosInputMapping.TryCreateTouchEvent(
            IosInputMapping.TouchPhaseMoved,
            IosInputMapping.TouchTypePencil,
            pointerId: 7,
            x: 120.5,
            y: 240.5,
            force: 2.0,
            maxForce: 4.0,
            timestampSeconds: 1.5,
            isPredicted: true,
            out var predicted));

        Assert.Equal(RawPointerEventType.Move, predicted.Type);
        Assert.Equal(PointerType.Pen, predicted.Device);
        Assert.True(predicted.IsPredicted);
        Assert.Equal(0.5f, predicted.Pressure, 3);
        Assert.Equal(120.5f, predicted.Position.X, 3);
        Assert.Equal(240.5f, predicted.Position.Y, 3);
    }

    [Fact]
    public void Ios_safe_area_merges_keyboard_overlap_and_sanitizes_invalid_values()
    {
        var merged = IosInputMapping.MergeSafeAreaWithKeyboard(0, 59, 0, 34, keyboardOverlapHeight: 300);
        Assert.Equal(new Thickness(0, 59, 0, 300), merged);

        var withoutKb = IosInputMapping.MergeSafeAreaWithKeyboard(-5, double.NaN, 10, 34, keyboardOverlapHeight: 0);
        Assert.Equal(new Thickness(0, 0, 10, 34), withoutKb);
    }
}
