using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public class WaylandGeometryAndShmTests
{
    [Theory]
    [InlineData(1280, 720, WindowState.FullScreen, 1280, 720)]
    [InlineData(0, 0, WindowState.Normal, 480, 320)]     // 退出全屏后由客户端决定：恢复浮动尺寸
    [InlineData(0, 0, WindowState.FullScreen, 800, 600)] // 其他状态沿用当前尺寸
    [InlineData(640, 0, WindowState.Normal, 640, 320)]
    public void Zero_configure_size_restores_the_floating_size_in_normal_state(
        int width, int height, WindowState state, int expectedWidth, int expectedHeight)
    {
        var size = WaylandGeometry.ResolveConfigureSize(width, height, state, new Size(800, 600), new Size(480, 320));
        Assert.Equal(new Size(expectedWidth, expectedHeight), size);
    }

    [Theory]
    [InlineData(0u, 1.0)]
    [InlineData(120u, 1.0)]
    [InlineData(150u, 1.25)]
    [InlineData(180u, 1.5)]
    [InlineData(240u, 2.0)]
    public void Fractional_scale_converts_from_120ths(uint scale120, double expected)
    {
        Assert.Equal(expected, WaylandGeometry.FractionalScaleToDouble(scale120), precision: 6);
    }

    [Theory]
    [InlineData(802, 610, 1.25, 1003, 763)]
    [InlineData(803, 601, 1.5, 1205, 902)]
    [InlineData(800, 600, 1.0, 800, 600)]
    [InlineData(800, 600, 1.5, 1200, 900)]
    [InlineData(100, 100, 1.25, 125, 125)]
    [InlineData(0, 0, 1.0, 1, 1)]
    [InlineData(100, 100, double.NaN, 100, 100)]
    public void LogicalToPixelSize_scales_and_clamps(float lw, float lh, double scale, int pw, int ph)
    {
        var px = WaylandGeometry.LogicalToPixelSize(new Size(lw, lh), scale);
        Assert.Equal(new PixelSize(pw, ph), px);
    }

    [Fact]
    public void Without_viewporter_round_logical_size_before_applying_integer_scale()
    {
        var size = new Size(640.5f, 136.25f);
        Assert.Equal(new PixelSize(1282, 272), WaylandGeometry.LogicalToPixelSize(size, 2, integerBufferScale: true));
        Assert.Equal(new PixelSize(1281, 273), WaylandGeometry.LogicalToPixelSize(size, 2));
    }

    [Fact]
    public void Shm_stride_and_buffer_size_compute_32bpp_argb_layout()
    {
        int stride = WaylandGeometry.ComputeShmStride(1920);
        int total = WaylandGeometry.ComputeShmBufferSize(new PixelSize(1920, 1080));

        Assert.Equal(1920 * 4, stride);
        Assert.Equal(1920 * 4 * 1080, total);
    }

    [Fact]
    public void Shm_stride_and_buffer_size_guard_invalid_and_overflow_inputs()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WaylandGeometry.ComputeShmStride(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WaylandGeometry.ComputeShmBufferSize(new PixelSize(0, 10)));
        Assert.Throws<OverflowException>(() => WaylandGeometry.ComputeShmStride(int.MaxValue));
    }
}
