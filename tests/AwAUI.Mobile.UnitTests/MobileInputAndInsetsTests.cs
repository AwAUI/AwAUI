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
    [InlineData(23, PhysicalKey.Enter)]
    [InlineData(96, PhysicalKey.Enter)]
    [InlineData(97, PhysicalKey.Escape)]
    [InlineData(4, PhysicalKey.Unknown)]
    [InlineData(131, PhysicalKey.F1)]
    [InlineData(142, PhysicalKey.F12)]
    [InlineData(9999, PhysicalKey.Unknown)]
    public void Android_keycode_maps_to_physical_key(int keyCode, PhysicalKey expected)
    {
        Assert.Equal(expected, AndroidInputMapping.MapKeyCode(keyCode));
    }

    [Fact]
    public void Android_dpad_activate_and_tv_form_factor_mapping()
    {
        Assert.True(AndroidInputMapping.IsDpadActivateKeyCode(AndroidInputMapping.KeyCodeDpadCenter));
        Assert.True(AndroidInputMapping.IsDpadActivateKeyCode(AndroidInputMapping.KeyCodeButtonA));
        Assert.False(AndroidInputMapping.IsDpadActivateKeyCode(66)); // physical Enter
        Assert.False(AndroidInputMapping.IsDpadActivateKeyCode(19)); // ArrowUp

        // UiModeTypeTelevision (including combined night-mode bits 0x20 | 0x04) and Leanback feature resolve to Tv.
        Assert.Equal(DeviceFormFactor.Tv, AndroidInputMapping.ResolveFormFactor(AndroidInputMapping.UiModeTypeTelevision, hasLeanbackFeature: false, smallestScreenWidthDp: 540));
        Assert.Equal(DeviceFormFactor.Tv, AndroidInputMapping.ResolveFormFactor(0x20 | AndroidInputMapping.UiModeTypeTelevision, hasLeanbackFeature: false, smallestScreenWidthDp: 540));
        Assert.Equal(DeviceFormFactor.Tv, AndroidInputMapping.ResolveFormFactor(AndroidInputMapping.UiModeTypeNormal, hasLeanbackFeature: true, smallestScreenWidthDp: 540));
        Assert.Equal(DeviceFormFactor.Watch, AndroidInputMapping.ResolveFormFactor(AndroidInputMapping.UiModeTypeWatch, hasLeanbackFeature: false, smallestScreenWidthDp: 200));
        Assert.Equal(DeviceFormFactor.Automotive, AndroidInputMapping.ResolveFormFactor(AndroidInputMapping.UiModeTypeCar, hasLeanbackFeature: false, smallestScreenWidthDp: 800));
        Assert.Equal(DeviceFormFactor.Desktop, AndroidInputMapping.ResolveFormFactor(AndroidInputMapping.UiModeTypeDesk, hasLeanbackFeature: false, smallestScreenWidthDp: 1024));
        Assert.Equal(DeviceFormFactor.Tablet, AndroidInputMapping.ResolveFormFactor(AndroidInputMapping.UiModeTypeNormal, hasLeanbackFeature: false, smallestScreenWidthDp: 600));
        Assert.Equal(DeviceFormFactor.Phone, AndroidInputMapping.ResolveFormFactor(AndroidInputMapping.UiModeTypeNormal, hasLeanbackFeature: false, smallestScreenWidthDp: 411));

        // Touchless Android TV reports pointer: none; phone/tablet report coarse; desktop with mouse reports fine.
        Assert.Equal((PointerCapability.None, PointerCapability.None), AndroidInputMapping.ResolvePointerCapabilities(DeviceFormFactor.Tv, hasTouchscreen: false, hasFinePointer: false));
        Assert.Equal((PointerCapability.Fine, PointerCapability.Fine), AndroidInputMapping.ResolvePointerCapabilities(DeviceFormFactor.Tv, hasTouchscreen: false, hasFinePointer: true));
        Assert.Equal((PointerCapability.Coarse, PointerCapability.Coarse), AndroidInputMapping.ResolvePointerCapabilities(DeviceFormFactor.Phone, hasTouchscreen: true, hasFinePointer: false));
        Assert.Equal((PointerCapability.Fine, PointerCapability.Coarse), AndroidInputMapping.ResolvePointerCapabilities(DeviceFormFactor.Desktop, hasTouchscreen: true, hasFinePointer: true));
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

    [Fact]
    public void Ios_trackpad_pinch_and_rotate_translate_scale_and_radians_to_degrees()
    {
        Assert.True(IosInputMapping.TryCreateTrackpadPinchEvent(
            IosInputMapping.GestureStateChanged, 80, 90, scale: 1.5, lastScale: 1.2,
            IosInputMapping.ModifierCommand, 2.0, out var pinch));
        Assert.Equal(RawGestureKind.Pinch, pinch.Kind);
        Assert.Equal(RawGesturePhase.Changed, pinch.Phase);
        Assert.Equal(1.5f, pinch.Scale, 3);
        Assert.Equal(0.3f, pinch.DeltaScale, 3);
        Assert.Equal(KeyModifiers.Meta, pinch.Modifiers);

        Assert.True(IosInputMapping.TryCreateTrackpadRotateEvent(
            IosInputMapping.GestureStateEnded, 80, 90, rotationRadians: Math.PI / 2.0, lastRotationRadians: Math.PI / 4.0,
            0, 2.5, out var rotate));
        Assert.Equal(RawGestureKind.Rotate, rotate.Kind);
        Assert.Equal(RawGesturePhase.Ended, rotate.Phase);
        Assert.Equal(90f, rotate.RotationDegrees, 2);
        Assert.Equal(45f, rotate.DeltaRotationDegrees, 2);

        Assert.False(IosInputMapping.TryCreateTrackpadPinchEvent(0, 0, 0, 1, 1, 0, 0, out _));
    }

    [Fact]
    public void HarmonyOS_gesture_mapping_converts_physical_coords_and_preserves_fields()
    {
        var ev = AwAUI.HarmonyOS.OhosInputMapping.CreateGestureEvent(
            RawGestureKind.Pinch, RawGesturePhase.Changed,
            physicalX: 300f, physicalY: 600f, renderScale: 3.0,
            scale: 1.25f, deltaScale: 0.05f, rotationDegrees: 0f, deltaRotationDegrees: 0f,
            deltaX: 0f, deltaY: 0f, fingerCount: 2,
            AwAUI.HarmonyOS.OhosKeyModifierFlags.Shift, timestampNanoseconds: 50_000_000L);
        Assert.Equal(RawGestureKind.Pinch, ev.Kind);
        Assert.Equal(RawGesturePhase.Changed, ev.Phase);
        Assert.Equal(new Point(100f, 200f), ev.Position);
        Assert.Equal(1.25f, ev.Scale, 3);
        Assert.Equal(KeyModifiers.Shift, ev.Modifiers);
        Assert.Equal(TimeSpan.FromMilliseconds(50), ev.Timestamp);
    }
}
