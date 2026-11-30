using AwAUI.Controls;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUI.Controls.UnitTests;

public class ColorPickerTests
{
    [Fact]
    public void ColorMath_roundtrips_rgb_and_hsv()
    {
        var red = Color.FromRgb(255, 0, 0);
        var (h, s, v, a) = ColorMath.ColorToHsv(red);
        Assert.Equal(0, h, 2);
        Assert.Equal(1, s, 2);
        Assert.Equal(1, v, 2);
        Assert.Equal(1, a, 2);

        var green = ColorMath.HsvToColor(120, 1, 1);
        Assert.Equal("#00FF00", ColorMath.FormatHex(green));

        var blue = ColorMath.HsvToColor(240, 1, 1, 0.5);
        Assert.Equal("#800000FF", ColorMath.FormatHex(blue, includeAlpha: true));
    }

    [Theory]
    [InlineData("#FF3366", false, 255, 51, 102, 255)]
    [InlineData("00AAFF", false, 0, 170, 255, 255)]
    [InlineData("#80112233", true, 17, 34, 51, 128)]
    [InlineData("#F0A", false, 255, 0, 170, 255)]
    public void ColorMath_parses_hex_formats(string hex, bool allowAlpha, byte r, byte g, byte b, byte a)
    {
        Assert.True(ColorMath.TryParseHex(hex, allowAlpha, out var parsed));
        Assert.Equal(ColorMath.FormatHex(Color.FromRgba(r, g, b, a), allowAlpha), ColorMath.FormatHex(parsed, allowAlpha));
    }

    [Fact]
    public void ColorMath_rejects_invalid_hex_or_alpha_when_disabled()
    {
        Assert.False(ColorMath.TryParseHex("#12345", true, out _));
        Assert.False(ColorMath.TryParseHex("#GGGGGG", true, out _));
        Assert.False(ColorMath.TryParseHex("#80112233", allowAlpha: false, out _));
    }

    [Fact]
    public void ColorView_clicking_swatch_updates_color()
    {
        Color? latest = null;
        var palette = new[] { Color.FromRgb(255, 0, 0), Color.FromRgb(0, 255, 0) };
        var h = new UIHarness(() => new ColorView
        {
            DefaultColor = Color.Black,
            PaletteColors = palette,
            ColorChanged = c => latest = c,
        });

        var swatches = h.FindAll(e => e.GetAttribute("part") == "swatch");
        Assert.Equal(2, swatches.Count);

        h.Click(swatches[1]);

        Assert.NotNull(latest);
        Assert.Equal("#00FF00", ColorMath.FormatHex(latest!.Value));
        var hexInput = h.FindAll(e => e.Role == Role.TextBox).Single();
        Assert.Equal("#FF00FF00", ((InputElement)hexInput).Value);
    }

    [Fact]
    public void ColorView_spectrum_pointer_and_keyboard_update_saturation_and_value()
    {
        Color? latest = null;
        var h = new UIHarness(() => new ColorView
        {
            DefaultColor = Color.FromRgb(255, 0, 0),
            IsAlphaEnabled = false,
            ColorChanged = c => latest = c,
        });

        var spectrum = h.FindAll(e => e.GetAttribute("part") == "spectrum").Single();
        var rect = spectrum.GetBoundingClientRect();

        // Center => ~50% saturation, ~50% value
        h.ClickAt(rect.Center);
        Assert.NotNull(latest);
        var hsvCenter = ColorMath.ColorToHsv(latest!.Value);
        Assert.InRange(hsvCenter.S, 0.4, 0.6);
        Assert.InRange(hsvCenter.V, 0.4, 0.6);

        // ArrowLeft decreases saturation
        var prevS = hsvCenter.S;
        h.Root.FocusManager.Focus(spectrum, FocusOrigin.Programmatic);
        h.Key(PhysicalKey.ArrowLeft, "ArrowLeft", KeyModifiers.Shift);
        var nextS = ColorMath.ColorToHsv(latest.Value).S;
        Assert.True(nextS < prevS);
    }

    [Fact]
    public void ColorView_hue_slider_and_hex_input_update_color()
    {
        Color? latest = null;
        var h = new UIHarness(() => new ColorView
        {
            DefaultColor = Color.FromRgb(255, 0, 0),
            IsAlphaEnabled = false,
            ColorChanged = c => latest = c,
        });

        var hueSlider = h.FindAll(e => e.Role == Role.Slider && e.AriaLabel == "Hue").Single();
        var rect = hueSlider.GetBoundingClientRect();
        // Middle of hue slider (~180 deg = cyan)
        h.ClickAt(rect.Center);

        Assert.NotNull(latest);
        var (hue, _, _, _) = ColorMath.ColorToHsv(latest!.Value);
        Assert.InRange(hue, 160, 200);

        // Typing a valid hex updates color
        var hexInput = (InputElement)h.FindAll(e => e.Role == Role.TextBox).Single();
        h.Click(hexInput);
        h.Key(PhysicalKey.End, "End");
        for (int i = 0; i < 10; i++) h.Key(PhysicalKey.Backspace, "Backspace");
        h.TypeText("#336699");

        Assert.Equal("#336699", ColorMath.FormatHex(latest!.Value));
    }

    [Fact]
    public void ColorPicker_opens_and_closes_popup_and_updates_trigger_swatch()
    {
        bool? openState = null;
        Color? picked = null;
        var palette = new[] { Color.FromRgb(0, 128, 255) };

        var h = new UIHarness(() => new ColorPicker
        {
            DefaultColor = Color.FromRgb(255, 0, 0),
            PaletteColors = palette,
            IsOpenChanged = o => openState = o,
            ColorChanged = c => picked = c,
        });

        // Initially closed
        Assert.Empty(h.FindAll(e => e.GetAttribute("part") == "spectrum"));

        var trigger = h.FindAll(e => e.GetAttribute("part") == "trigger").Single();
        h.Click(trigger);

        Assert.True(openState);
        Assert.Single(h.FindAll(e => e.GetAttribute("part") == "spectrum"));

        // Pick swatch inside popup
        var swatch = h.FindAll(e => e.GetAttribute("part") == "swatch" && e.GetAttribute("data-color") == "#0080FF").Single();
        h.Click(swatch);
        Assert.NotNull(picked);
        Assert.Equal("#0080FF", ColorMath.FormatHex(picked!.Value));

        // Escape closes popup
        h.Escape();
        Assert.False(openState);
        Assert.Empty(h.FindAll(e => e.GetAttribute("part") == "spectrum"));
    }

    [Fact]
    public void ColorPicker_renders_with_fluent_theme_variants()
    {
        var h = new UIHarness(() => new ColorView { DefaultColor = Color.FromRgb(59, 130, 246) });
        h.Pipeline.AddStyleSheet(FluentTheme.StyleSheet);
        h.Root.RootElement.SetAttributeOverride("data-aw-fluent", "");

        FluentTheme.SetVariant(h.Root, FluentThemeVariant.Dark);
        h.Frame();
        FluentTheme.SetVariant(h.Root, FluentThemeVariant.HighContrast);
        h.Frame();

        Assert.Single(h.FindAll(e => e.GetAttribute("part") == "spectrum"));
    }
}
