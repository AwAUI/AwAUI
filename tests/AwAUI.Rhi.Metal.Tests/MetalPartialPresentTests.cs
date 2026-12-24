using AwAUI.Graphics;
using AwAUI.Tests.Shared;
using static AwAUI.Tests.Shared.PartialPresentScenarios;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>Metal 上窗口画面的局部重画（见 <see cref="PartialPresentScenarios"/>）。</summary>
public class MetalPartialPresentTests
{
    [MetalTheory]
    [InlineData(1, 1.0, false, LcdPixelGeometry.Unknown)]
    [InlineData(2, 2.0, false, LcdPixelGeometry.Unknown)]
    [InlineData(3, 2.0, true, LcdPixelGeometry.Rgb)]
    [InlineData(4, 1.5, true, LcdPixelGeometry.Rgb)]
    public void Random_changes_match_a_full_redraw(int seed, double scale, bool copyable, LcdPixelGeometry lcd)
    {
        lock (MetalTestSupport.Lock) Random_changes(MetalTestSupport.Backend.Device, seed, scale, copyable, Content.Plain, tolerance: 1, lcd);
    }

    [MetalFact]
    public void Lcd_text_keeps_one_antialiasing_mode()
    {
        lock (MetalTestSupport.Lock) PartialPresentScenarios.Lcd_text_keeps_one_antialiasing_mode(MetalTestSupport.Backend.Device, 1.5);
    }

    [MetalTheory]
    [InlineData(5, 1.0)]
    [InlineData(6, 2.0)]
    public void Shadows_stay_close_to_a_full_redraw(int seed, double scale)
    {
        lock (MetalTestSupport.Lock) Random_changes(MetalTestSupport.Backend.Device, seed, scale, false, Content.Shadows, tolerance: 6);
    }

    [MetalTheory]
    [InlineData(7, 1.0)]
    [InlineData(8, 2.0)]
    public void Fuzzed_content_stays_close_to_a_full_redraw(int seed, double scale)
    {
        lock (MetalTestSupport.Lock) Random_changes(MetalTestSupport.Backend.Device, seed, scale, true, Content.Fuzz, tolerance: 4);
    }

    [MetalTheory]
    [InlineData(1.0, false)]
    [InlineData(2.0, true)]
    public void Scrolling_matches_a_full_redraw(double scale, bool copyable)
    {
        lock (MetalTestSupport.Lock) PartialPresentScenarios.Scrolling_matches_a_full_redraw(MetalTestSupport.Backend.Device, scale, copyable);
    }

    [MetalTheory]
    [InlineData(1.0, false)]
    [InlineData(2.0, false)]
    [InlineData(1.0, true)]
    [InlineData(2.0, true)]
    public void Partial_frames_leave_no_seam_in_blurred_content(double scale, bool backdrop)
    {
        lock (MetalTestSupport.Lock) Assert.InRange(Partial_blur_difference(MetalTestSupport.Backend.Device, scale, backdrop), 0, 1);
    }
}
