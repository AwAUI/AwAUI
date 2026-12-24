using AwAUI.Graphics;
using AwAUI.Tests.Shared;
using static AwAUI.Tests.Shared.PartialPresentScenarios;

namespace AwAUI.Rhi.D3D11.Tests;

/// <summary>Direct3D 11 上窗口画面的局部重画（见 <see cref="PartialPresentScenarios"/>）。</summary>
public class D3D11PartialPresentTests
{
    [D3D11Theory]
    [InlineData(1, 1.0, true, LcdPixelGeometry.Unknown)]
    [InlineData(2, 2.0, true, LcdPixelGeometry.Unknown)]
    [InlineData(3, 1.25, true, LcdPixelGeometry.Rgb)]
    [InlineData(4, 1.5, false, LcdPixelGeometry.Rgb)]
    public void Random_changes_match_a_full_redraw(int seed, double scale, bool copyable, LcdPixelGeometry lcd)
    {
        lock (D3D11TestSupport.Lock) Random_changes(D3D11TestSupport.Backend.Device, seed, scale, copyable, Content.Plain, tolerance: 1, lcd);
    }

    [D3D11Fact]
    public void Lcd_text_keeps_one_antialiasing_mode()
    {
        lock (D3D11TestSupport.Lock) PartialPresentScenarios.Lcd_text_keeps_one_antialiasing_mode(D3D11TestSupport.Backend.Device, 1.25);
    }

    [D3D11Theory]
    [InlineData(5, 1.0)]
    [InlineData(6, 2.0)]
    public void Shadows_stay_close_to_a_full_redraw(int seed, double scale)
    {
        lock (D3D11TestSupport.Lock) Random_changes(D3D11TestSupport.Backend.Device, seed, scale, true, Content.Shadows, tolerance: 6);
    }

    [D3D11Theory]
    [InlineData(7, 1.0)]
    [InlineData(8, 2.0)]
    public void Fuzzed_content_stays_close_to_a_full_redraw(int seed, double scale)
    {
        lock (D3D11TestSupport.Lock) Random_changes(D3D11TestSupport.Backend.Device, seed, scale, true, Content.Fuzz, tolerance: 4);
    }

    [D3D11Theory]
    [InlineData(1.0, true)]
    [InlineData(1.25, true)]
    [InlineData(2.0, false)]
    public void Scrolling_matches_a_full_redraw(double scale, bool copyable)
    {
        lock (D3D11TestSupport.Lock) PartialPresentScenarios.Scrolling_matches_a_full_redraw(D3D11TestSupport.Backend.Device, scale, copyable);
    }

    [D3D11Theory]
    [InlineData(1.0, false)]
    [InlineData(2.0, false)]
    [InlineData(1.0, true)]
    [InlineData(2.0, true)]
    public void Partial_frames_leave_no_seam_in_blurred_content(double scale, bool backdrop)
    {
        lock (D3D11TestSupport.Lock) Assert.InRange(Partial_blur_difference(D3D11TestSupport.Backend.Device, scale, backdrop), 0, 1);
    }
}
