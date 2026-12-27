using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

public unsafe class X11Input2Tests
{
    [Fact]
    public void Touchpad_detection_uses_device_properties_instead_of_scroll_resolution()
    {
        Assert.True(X11Input2Logic.HasTouchpadProperty([5, 9, 18], 9, 10));
        Assert.True(X11Input2Logic.HasTouchpadProperty([5, 9, 18], 10, 18));
        Assert.False(X11Input2Logic.HasTouchpadProperty([5, 9, 18], 12, 10));
        Assert.False(X11Input2Logic.HasTouchpadProperty([0], 0, 0));
    }

    [Fact]
    public void Valuator_masks_use_one_bit_per_valuator_number()
    {
        byte* mask = stackalloc byte[3];
        mask[0] = 0b0000_0101; // 0, 2
        mask[1] = 0b1000_0000; // 15
        Assert.True(X11Input2Logic.ValuatorIsSet(mask, 3, 0));
        Assert.True(X11Input2Logic.ValuatorIsSet(mask, 3, 2));
        Assert.True(X11Input2Logic.ValuatorIsSet(mask, 3, 15));
        Assert.False(X11Input2Logic.ValuatorIsSet(mask, 3, 1));
        Assert.False(X11Input2Logic.ValuatorIsSet(mask, 1, 15));
        Assert.Equal(0, X11Input2Logic.ValuatorValueIndex(mask, 3, 0));
        Assert.Equal(1, X11Input2Logic.ValuatorValueIndex(mask, 3, 2));
        Assert.Equal(2, X11Input2Logic.ValuatorValueIndex(mask, 3, 15));
        Assert.Equal(-1, X11Input2Logic.ValuatorValueIndex(mask, 3, 1));
    }

    [Fact]
    public void Mask_length_matches_XIMaskLen()
    {
        Assert.Equal(1, X11Input2Logic.MaskLength(6));  // XI_Motion
        Assert.Equal(2, X11Input2Logic.MaskLength(11)); // XI_HierarchyChanged
        Assert.Equal(3, X11Input2Logic.MaskLength(20)); // XI_TouchEnd
    }

    [Fact]
    public void Pointer_mask_selects_buttons_and_motion_and_touch_only_when_requested()
    {
        Span<byte> mask = stackalloc byte[4];
        mask.Fill(0xFF); // the builder must clear stale bits (e.g. from a SkipLocalsInit stackalloc)

        int len = X11Input2Logic.BuildPointerEventMask(mask, includeTouch: false);
        Assert.Equal(1, len);
        Assert.Equal((byte)((1 << 4) | (1 << 5) | (1 << 6)), mask[0]);
        Assert.Equal(0, mask[1] | mask[2] | mask[3]);

        len = X11Input2Logic.BuildPointerEventMask(mask, includeTouch: true);
        Assert.Equal(3, len);
        Assert.Equal((byte)((1 << 4) | (1 << 5) | (1 << 6)), mask[0]);
        Assert.Equal(0, mask[1]);
        Assert.Equal((byte)((1 << (18 - 16)) | (1 << (19 - 16)) | (1 << (20 - 16))), mask[2]);
        Assert.Equal(0, mask[3]);
    }

    [Fact]
    public void Drag_grab_mask_selects_button_release_and_motion_only()
    {
        Span<byte> mask = stackalloc byte[4];
        mask.Fill(0xFF);

        int len = X11Input2Logic.BuildDragGrabEventMask(mask);
        Assert.Equal(1, len);
        Assert.Equal((byte)((1 << 5) | (1 << 6)), mask[0]); // XI_ButtonRelease | XI_Motion, without XI_ButtonPress
        Assert.Equal(0, mask[1] | mask[2] | mask[3]);
        Assert.Throws<ArgumentException>(() => X11Input2Logic.BuildDragGrabEventMask(Span<byte>.Empty));
    }

    [Fact]
    public void Specific_device_id_rejects_wildcards_and_non_positive()
    {
        Assert.False(X11Input2Logic.IsSpecificDeviceId(-1));
        Assert.False(X11Input2Logic.IsSpecificDeviceId(0)); // XIAllDevices
        Assert.False(X11Input2Logic.IsSpecificDeviceId(1)); // XIAllMasterDevices
        Assert.True(X11Input2Logic.IsSpecificDeviceId(2));  // Virtual core pointer
        Assert.True(X11Input2Logic.IsSpecificDeviceId(12));
    }

    [Fact]
    public void Resolve_pointer_grab_device_prefers_initiating_then_client_pointer_then_default()
    {
        Assert.Equal(5, X11Input2Logic.ResolvePointerGrabDeviceId(5, 3, 2));
        Assert.Equal(3, X11Input2Logic.ResolvePointerGrabDeviceId(0, 3, 2));
        Assert.Equal(3, X11Input2Logic.ResolvePointerGrabDeviceId(1, 3, 2)); // ignore XIAllMasterDevices
        Assert.Equal(2, X11Input2Logic.ResolvePointerGrabDeviceId(0, 1, 2));
        Assert.Equal(0, X11Input2Logic.ResolvePointerGrabDeviceId(0, 1, 1));
    }

    [Fact]
    public void Touch_mapping_uses_primary_button_during_contact()
    {
        Assert.Equal((PointerButtons.Left, PointerButtons.Left), X11Input2Logic.TouchButtons(RawPointerEventType.Down));
        Assert.Equal((PointerButtons.None, PointerButtons.Left), X11Input2Logic.TouchButtons(RawPointerEventType.Move));
        Assert.Equal((PointerButtons.Left, PointerButtons.None), X11Input2Logic.TouchButtons(RawPointerEventType.Up));
    }

    [Theory]
    [InlineData(0, 0, 4095, 0)]
    [InlineData(4095, 0, 4095, 1)]
    [InlineData(2047.5, 0, 4095, 0.5)]
    [InlineData(-100, 0, 4095, 0)]
    [InlineData(5000, 0, 4095, 1)]
    public void Pressure_is_normalized_and_clamped(double value, double min, double max, double expected)
    {
        Assert.Equal((float)expected, X11Input2Logic.NormalizePressure(value, min, max, pressed: true), precision: 4);
    }

    [Fact]
    public void Pressure_is_zero_when_not_pressed_or_range_is_invalid()
    {
        Assert.Equal(0f, X11Input2Logic.NormalizePressure(4095, 0, 4095, pressed: false));
        Assert.Equal(0f, X11Input2Logic.NormalizePressure(1, 1, 1, pressed: true));
    }

    [Fact]
    public void Scroll_valuator_first_sample_is_reference_only_then_accumulates_increments()
    {
        var state = new X11ScrollValuatorState();
        Assert.Equal(0f, state.Update(100, increment: 10, linesPerNotch: 3, horizontal: false));
        float delta = state.Update(90, increment: 10, linesPerNotch: 3, horizontal: false);
        Assert.Equal(WheelDeltas.NotchesToPixels(1, 3), delta, precision: 4);
    }

    [Fact]
    public void Scroll_valuator_negative_increment_preserves_inverted_direction()
    {
        float normal = X11Input2Logic.ScrollDelta(100, 90, increment: 10, linesPerNotch: 3, horizontal: false);
        float inverted = X11Input2Logic.ScrollDelta(100, 90, increment: -10, linesPerNotch: 3, horizontal: false);
        Assert.Equal(-normal, inverted, precision: 4);
    }

    [Fact]
    public void Scroll_valuator_wrap_jump_is_discarded()
    {
        Assert.Equal(0f, X11Input2Logic.ScrollDelta(int.MaxValue / 2.0, 0, 10, 3, false));
    }

    [Fact]
    public void Scroll_valuator_reset_starts_a_new_reference()
    {
        var state = new X11ScrollValuatorState();
        state.Update(100, 10, 3, false);
        state.Reset();
        Assert.Equal(0f, state.Update(20, 10, 3, false));
    }
}
