using AwAUI.Browser;
using AwAUI.Platform;

namespace AwAUI.Browser.Tests;

/// <summary>WheelEvent.deltaMode → <see cref="WheelDeltaMode"/>（框架按它决定是否平滑、按页时按滚动容器的页尺寸重新换算）。</summary>
public class WheelModeTests
{
    static readonly Size Client = new(640, 440);

    static DomWheelSample Wheel(double dx, double dy, int mode, double legacy = double.NaN, double timeMs = 1000) =>
        new(10, 20, 640, 440, dx, dy, mode, legacy, 0, 0, timeMs);

    [Fact]
    public void Legacy_multiples_of_120_inside_a_precise_pixel_gesture_keep_their_mode_until_a_gap_or_unit_change()
    {
        double last = double.NegativeInfinity;
        bool Precise(double time, double legacy, int mode = DomProtocol.DeltaPixel) =>
            PointerTranslator.TranslateWheel(Wheel(0, -legacy / 3, mode, legacy, time), Client, ref last).PreciseWheel;

        Assert.False(Precise(0, -120));
        Assert.True(Precise(100, -27));
        Assert.True(Precise(116, -120));
        Assert.True(Precise(132, -240));
        Assert.False(Precise(250, -120));
        Assert.True(Precise(300, 18));
        Assert.False(Precise(316, 120, DomProtocol.DeltaLine));
        Assert.False(Precise(332, 120));
    }

    [Fact]
    public void Delta_modes_map_to_wheel_modes_and_browsers_never_report_phases()
    {
        var px = PointerTranslator.TranslateWheel(Wheel(0, 53, DomProtocol.DeltaPixel), Client);
        Assert.Equal(WheelDeltaMode.Pixel, px.WheelDeltaMode);
        Assert.True(px.PreciseWheel);
        Assert.Equal(-53, px.WheelDeltaY);
        Assert.Equal(ScrollPhase.None, px.ScrollPhase);
        Assert.Equal(ScrollPhase.None, px.MomentumPhase);

        // 像素模式但旧式 wheelDeltaY 是 120 的倍数：鼠标滚轮，不是精确设备
        var notch = PointerTranslator.TranslateWheel(Wheel(0, 100, DomProtocol.DeltaPixel, -120), Client);
        Assert.Equal(WheelDeltaMode.Pixel, notch.WheelDeltaMode);
        Assert.False(notch.PreciseWheel);

        var line = PointerTranslator.TranslateWheel(Wheel(0, 3, DomProtocol.DeltaLine), Client);
        Assert.Equal(WheelDeltaMode.Line, line.WheelDeltaMode);
        Assert.Equal(-3 * DomProtocol.WheelLineStep, line.WheelDeltaY);

        var page = PointerTranslator.TranslateWheel(Wheel(0, 1, DomProtocol.DeltaPage), Client);
        Assert.Equal(WheelDeltaMode.Page, page.WheelDeltaMode);
        Assert.Equal(-440, page.WheelDeltaY);
    }

    [Fact]
    public void Browser_gestures_translate_pinch_and_rotate_with_logical_coordinates()
    {
        var pinch = PointerTranslator.TranslateGesture(
            new DomGestureSample(kind: 0, phase: 2, offsetX: 160, offsetY: 110, rectWidth: 320, rectHeight: 220,
                scale: 1.4, deltaScale: 0.1, rotation: 0, deltaRotation: 0, modifiers: 2, timeMs: 250),
            Client);
        Assert.Equal(RawGestureKind.Pinch, pinch.Kind);
        Assert.Equal(RawGesturePhase.Changed, pinch.Phase);
        Assert.Equal(new Point(320, 220), pinch.Position);
        Assert.Equal(1.4f, pinch.Scale, 3);
        Assert.Equal(0.1f, pinch.DeltaScale, 3);
        Assert.Equal(KeyModifiers.Control, pinch.Modifiers);

        var rotate = PointerTranslator.TranslateGesture(
            new DomGestureSample(kind: 1, phase: 3, offsetX: 10, offsetY: 20, rectWidth: 640, rectHeight: 440,
                scale: 1, deltaScale: 0, rotation: 45, deltaRotation: 5, modifiers: 0, timeMs: 300),
            Client);
        Assert.Equal(RawGestureKind.Rotate, rotate.Kind);
        Assert.Equal(RawGesturePhase.Ended, rotate.Phase);
        Assert.Equal(45f, rotate.RotationDegrees, 3);
        Assert.Equal(5f, rotate.DeltaRotationDegrees, 3);
    }
}
