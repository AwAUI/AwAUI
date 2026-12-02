using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// <see cref="SizeToContentResolver"/> 的平台无关语义：单轴 / 双轴合并、min/max 约束与冲突顺序
/// （先 max 后 min，min 胜出）、非有限测量值与约束的处理。各桌面后端与 UI 宿主共用这份计算，
/// 这里的用例就是「统一语义」的成文规格。
/// </summary>
public class SizeToContentResolverTests
{
    [Fact]
    public void Manual_keeps_the_current_size()
    {
        var size = SizeToContentResolver.Resolve(SizeToContent.Manual, new Size(500, 400), new Size(200, 100));
        Assert.Equal(new Size(200, 100), size);
    }

    [Fact]
    public void Width_takes_only_the_measured_width()
    {
        var size = SizeToContentResolver.Resolve(SizeToContent.Width, new Size(500, 400), new Size(200, 100));
        Assert.Equal(new Size(500, 100), size);
    }

    [Fact]
    public void Height_takes_only_the_measured_height()
    {
        var size = SizeToContentResolver.Resolve(SizeToContent.Height, new Size(500, 400), new Size(200, 100));
        Assert.Equal(new Size(200, 400), size);
    }

    [Fact]
    public void WidthAndHeight_takes_both_measured_axes()
    {
        var size = SizeToContentResolver.Resolve(SizeToContent.WidthAndHeight, new Size(500, 400), new Size(200, 100));
        Assert.Equal(new Size(500, 400), size);
    }

    [Fact]
    public void Min_and_max_clamp_the_measured_size()
    {
        var size = SizeToContentResolver.Resolve(SizeToContent.WidthAndHeight, new Size(500, 40), new Size(200, 100),
            minWidth: 100, minHeight: 60, maxWidth: 300, maxHeight: 500);
        Assert.Equal(new Size(300, 60), size);
    }

    [Fact]
    public void Min_wins_over_max_when_the_constraints_conflict()
    {
        // CSS 的 clamp 顺序：先应用 max 再应用 min，因此 min > max 时最终是 min。
        var size = SizeToContentResolver.Resolve(SizeToContent.WidthAndHeight, new Size(500, 400), new Size(200, 100),
            minWidth: 250, minHeight: 180, maxWidth: 100, maxHeight: 90);
        Assert.Equal(new Size(250, 180), size);
    }

    [Fact]
    public void NaN_and_infinite_constraints_are_ignored()
    {
        var size = SizeToContentResolver.Resolve(SizeToContent.WidthAndHeight, new Size(500, 400), new Size(200, 100),
            minWidth: double.NaN, minHeight: double.PositiveInfinity, maxWidth: double.NegativeInfinity, maxHeight: double.NaN);
        Assert.Equal(new Size(500, 400), size);
    }

    [Fact]
    public void Non_finite_measured_axes_fall_back_to_the_current_size()
    {
        var size = SizeToContentResolver.Resolve(SizeToContent.WidthAndHeight,
            new Size(float.NaN, float.PositiveInfinity), new Size(200, 100));
        Assert.Equal(new Size(200, 100), size);
    }

    [Fact]
    public void Negative_measured_axes_fall_back_to_the_current_size()
    {
        var size = SizeToContentResolver.Resolve(SizeToContent.WidthAndHeight, new Size(-50, -1), new Size(200, 100));
        Assert.Equal(new Size(200, 100), size);
    }

    [Fact]
    public void Constraints_still_apply_to_the_fallback_current_size()
    {
        var size = SizeToContentResolver.Resolve(SizeToContent.WidthAndHeight, new Size(float.NaN, 400), new Size(200, 100),
            minWidth: 250);
        Assert.Equal(new Size(250, 400), size);
    }

    [Fact]
    public void Manual_axes_are_clamped_too()
    {
        // 高度不跟随内容（保持当前值），但 min/max 是窗口级约束，对两个轴都生效。
        var size = SizeToContentResolver.Resolve(SizeToContent.Width, new Size(500, 400), new Size(200, 1000),
            maxHeight: 600);
        Assert.Equal(new Size(500, 600), size);
    }

    [Fact]
    public void Clamp_never_returns_negative_or_non_finite_values()
    {
        Assert.Equal(0, SizeToContentResolver.Clamp(-10, null, null));
        Assert.Equal(0, SizeToContentResolver.Clamp(double.NaN, null, null));
        Assert.Equal(5, SizeToContentResolver.Clamp(3, 5, null));
        Assert.Equal(8, SizeToContentResolver.Clamp(30, null, 8));
    }

    [Fact]
    public void Axis_helpers_match_the_mode_flags()
    {
        Assert.False(SizeToContentResolver.UsesContentWidth(SizeToContent.Manual));
        Assert.False(SizeToContentResolver.UsesContentHeight(SizeToContent.Manual));
        Assert.True(SizeToContentResolver.UsesContentWidth(SizeToContent.Width));
        Assert.False(SizeToContentResolver.UsesContentHeight(SizeToContent.Width));
        Assert.False(SizeToContentResolver.UsesContentWidth(SizeToContent.Height));
        Assert.True(SizeToContentResolver.UsesContentHeight(SizeToContent.Height));
        Assert.True(SizeToContentResolver.UsesContentWidth(SizeToContent.WidthAndHeight));
        Assert.True(SizeToContentResolver.UsesContentHeight(SizeToContent.WidthAndHeight));
    }
}
