using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

public class WindowInputRegionTests
{
    [Fact]
    public void Region_preserves_the_original_rectangles_when_the_caller_reuses_storage()
    {
        var first = new Rect(1.25f, 2, 10, 12);
        var second = new Rect(60, 4, 8, 8);
        Rect[] bounds = [first, second];
        var region = new WindowInputRegion(bounds);
        bounds[0] = default;
        Assert.Equal(new WindowInputRegion(first, second), region);
        Assert.NotEqual(WindowInputRegion.Empty, region);
    }

    [Fact]
    public void Cloning_options_retains_layer_input_and_backdrop_without_sharing_mutable_settings()
    {
        var options = new WindowOptions
        {
            AppId = "test-overlay",
            InputRegion = new WindowInputRegion(new Rect(20, 30, 70, 14)),
            DesktopLayer = new DesktopLayerOptions { Layer = DesktopLayer.Top, Output = "DP-2" },
            Backdrop = WindowBackdrop.Vibrancy,
            BackdropCornerRadius = 16,
            TransparentBackground = true,
            CanActivate = false,
        };
        var copy = options.Clone();
        Assert.NotSame(options, copy);
        Assert.Equal(options.AppId, copy.AppId);
        Assert.Same(options.InputRegion, copy.InputRegion);
        Assert.Same(options.DesktopLayer, copy.DesktopLayer);
        Assert.Equal(WindowBackdrop.Vibrancy, copy.Backdrop);
        Assert.Equal(16, copy.BackdropCornerRadius);
        Assert.True(copy.TransparentBackground);
        Assert.False(copy.CanActivate);
        copy.InputRegion = null;
        copy.DesktopLayer = null;
        Assert.NotNull(options.InputRegion);
        Assert.NotNull(options.DesktopLayer);
    }

    [Fact]
    public void Invalid_desktop_layer_options_are_rejected_before_creating_a_window()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DesktopLayerOptions { Layer = (DesktopLayer)4 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DesktopLayerOptions { Anchor = (DesktopAnchor)16 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DesktopLayerOptions { ExclusiveZone = -2 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DesktopLayerOptions { Margin = new Thickness(double.NaN) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DesktopLayerOptions { Margin = new Thickness(double.MaxValue) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowOptions { BackdropCornerRadius = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowOptions { BackdropCornerRadius = double.PositiveInfinity });
    }

    [Fact]
    public void Default_and_empty_input_regions_have_distinct_meanings()
    {
        var options = new WindowOptions();
        Assert.Null(options.InputRegion);
        options.InputRegion = WindowInputRegion.Empty;
        Assert.Empty(options.InputRegion.Rectangles.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowInputRegion(new Rect(float.NaN, 1, 1, 1)));
    }

    [Fact]
    public void Desktop_layer_fill_anchored_axes_defaults_to_true_and_survives_option_cloning()
    {
        var defaults = new DesktopLayerOptions();
        Assert.True(defaults.FillAnchoredAxes);

        var fixedSize = new DesktopLayerOptions
        {
            Anchor = DesktopAnchor.Top | DesktopAnchor.Left | DesktopAnchor.Right,
            FillAnchoredAxes = false,
        };
        Assert.False(fixedSize.FillAnchoredAxes);

        var options = new WindowOptions { DesktopLayer = fixedSize };
        var copy = options.Clone();
        Assert.Same(fixedSize, copy.DesktopLayer);
        Assert.False(copy.DesktopLayer!.FillAnchoredAxes);
    }
}
