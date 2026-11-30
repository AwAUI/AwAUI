using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public class WaylandInputTests
{
    [Theory]
    [InlineData(1u, PhysicalKey.Escape)]
    [InlineData(30u, PhysicalKey.KeyA)]
    [InlineData(57u, PhysicalKey.Space)]
    [InlineData(28u, PhysicalKey.Enter)]
    [InlineData(42u, PhysicalKey.ShiftLeft)]
    [InlineData(29u, PhysicalKey.ControlLeft)]
    [InlineData(105u, PhysicalKey.ArrowLeft)]
    [InlineData(108u, PhysicalKey.ArrowDown)]
    [InlineData(125u, PhysicalKey.MetaLeft)]
    [InlineData(183u, PhysicalKey.F13)]
    [InlineData(194u, PhysicalKey.F24)]
    [InlineData(9999u, PhysicalKey.Unknown)]
    public void Evdev_scancodes_map_to_expected_physical_keys(uint evdev, PhysicalKey expected)
    {
        Assert.Equal(expected, WaylandInput.EvdevToPhysicalKey(evdev));
        if (evdev <= 247)
            Assert.Equal(expected, WaylandInput.XkbKeycodeToPhysicalKey(evdev + 8));
    }

    [Theory]
    [InlineData(WaylandInput.BTN_LEFT, PointerButtons.Left)]
    [InlineData(WaylandInput.BTN_RIGHT, PointerButtons.Right)]
    [InlineData(WaylandInput.BTN_MIDDLE, PointerButtons.Middle)]
    [InlineData(WaylandInput.BTN_SIDE, PointerButtons.X1)]
    [InlineData(WaylandInput.BTN_EXTRA, PointerButtons.X2)]
    [InlineData(0x999u, PointerButtons.None)]
    public void Linux_button_codes_map_to_pointer_buttons(uint button, PointerButtons expected)
    {
        Assert.Equal(expected, WaylandInput.MapPointerButton(button));
    }

    [Fact]
    public void MapModifiers_combines_depressed_latched_and_locked_masks()
    {
        var mods = WaylandInput.MapModifiers(
            depressed: 1u << 0,
            latched: 1u << 2,
            locked: 1u << 7,
            shiftMask: 1u << 0,
            ctrlMask: 1u << 2,
            altMask: 1u << 3,
            metaMask: 1u << 6,
            altGrMask: 1u << 7);

        Assert.True(mods.HasFlag(KeyModifiers.Shift));
        Assert.True(mods.HasFlag(KeyModifiers.Control));
        Assert.True(mods.HasFlag(KeyModifiers.AltGraph));
        Assert.False(mods.HasFlag(KeyModifiers.Alt));
        Assert.False(mods.HasFlag(KeyModifiers.Meta));
    }

    [Fact]
    public void MapAxisWheel_inverts_sign_and_uses_line_mode_for_discrete_wheel()
    {
        var ev = WaylandInput.MapAxisWheel(
            new Point(10, 20),
            WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL,
            value: 15.0,
            axisSource: WaylandNative.WL_POINTER_AXIS_SOURCE_WHEEL,
            discreteSteps: 1,
            value120: 120,
            PointerButtons.None,
            KeyModifiers.None,
            TimeSpan.FromMilliseconds(100));

        Assert.Equal(RawPointerEventType.Wheel, ev.Type);
        Assert.Equal(WheelDeltaMode.Line, ev.WheelDeltaMode);
        Assert.False(ev.PreciseWheel);
        Assert.Equal(0f, ev.WheelDeltaX);
        // Wayland +120 (scroll down) -> negative deltaY in AwAUI convention (positive = scroll up)
        Assert.True(ev.WheelDeltaY < 0f);
    }

    [Fact]
    public void MapAxisWheel_uses_pixel_mode_for_finger_touchpad()
    {
        var ev = WaylandInput.MapAxisWheel(
            new Point(50, 60),
            WaylandNative.WL_POINTER_AXIS_HORIZONTAL_SCROLL,
            value: -12.5,
            axisSource: WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER,
            discreteSteps: null,
            value120: null,
            PointerButtons.None,
            KeyModifiers.Shift,
            TimeSpan.FromMilliseconds(200),
            ScrollPhase.Changed);

        Assert.Equal(WheelDeltaMode.Pixel, ev.WheelDeltaMode);
        Assert.True(ev.PreciseWheel);
        Assert.Equal(12.5f, ev.WheelDeltaX);
        Assert.Equal(0f, ev.WheelDeltaY);
        Assert.Equal(ScrollPhase.Changed, ev.ScrollPhase);
    }

    [Theory]
    [InlineData(0x61u, null, "a")]
    [InlineData(0x01004E2Du, null, "中")]
    [InlineData(0xFE51u, null, KeyValues.Dead)]
    [InlineData(0xFF0Du, null, KeyValues.Enter)]
    [InlineData(0xFF51u, null, "ArrowLeft")]
    [InlineData(0xFFBEu, null, "F1")]
    public void WaylandKeysymToKeyValue_maps_standard_keysyms(uint keysym, string? utf8, string? expected)
    {
        Assert.Equal(expected, WaylandInput.WaylandKeysymToKeyValue(keysym, utf8));
    }
}
