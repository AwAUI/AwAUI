using System;
using System.Text;
using AwAUI.Platform;
using AwAUI.Wayland;
using AwAUI.WebView.Linux;
using AwAUI.WebView.Linux.Interop;
using Xunit;

namespace AwAUI.WebView.UnitTests;

/// <summary>不加载 WPE、无需显示服务器即可验证的 Wayland 嵌入约束。</summary>
public sealed class WpeWebViewTests
{
    [Fact]
    public void Private_runtime_is_opt_in_and_never_searches_relative_paths()
    {
        Assert.Null(new LinuxWebViewBackend().PrepareWpeRuntimeAsync);
        Assert.Throws<ArgumentException>(() => WebKitGtkNative.EnsureWpeLoaded("libWPEWebKit-2.0.so.1"));
        Assert.Throws<ArgumentException>(() => WebKitGtkNative.EnsureWpeLoaded("../runtime/lib.so"));
        Assert.Throws<ArgumentException>(() => WebKitGtkNative.EnsureWpeLoaded("/opt/test/lib.so\0other"));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-1, 60)]
    [InlineData(59940, 60)]
    [InlineData(119880, 120)]
    [InlineData(144000, 144)]
    [InlineData(165000, 165)]
    [InlineData(int.MaxValue, 60)]
    public void Display_link_uses_the_nominal_refresh_rate_of_the_output(int milliHz, int expected) =>
        Assert.Equal(expected, WpeDisplay.RefreshRate(milliHz));

    [Fact]
    public void Unclipped_viewport_resets_the_previous_source_rectangle()
    {
        var bounds = new Rect(30, 40, 241, 129);
        var layout = new NativeViewLayout(bounds, bounds, default, 0, true, 1.25);
        var geometry = WaylandNativeViewLayoutMath.Compute(layout);
        var viewport = WpeViewport.Compute(layout, geometry, new PixelSize(301, 161));

        Assert.Equal(new WpeViewport(-256, -256, -256, -256, 241, 129), viewport);
    }

    [Fact]
    public void Clip_tracks_the_attached_buffer_while_a_new_scale_is_pending()
    {
        var layout = new NativeViewLayout(new Rect(10, 20, 200, 120), new Rect(60, 50, 180, 90), default, 0, true, 1.25);
        var geometry = WaylandNativeViewLayoutMath.Compute(layout);
        var before = WpeViewport.Compute(layout, geometry, new PixelSize(200, 120));
        var after = WpeViewport.Compute(layout, geometry, new PixelSize(250, 150));

        Assert.Equal(new WpeViewport(50 * 256, 30 * 256, 150 * 256, 90 * 256, 150, 90), before);
        Assert.Equal(new WpeViewport(125 * 128, 75 * 128, 375 * 128, 225 * 128, 150, 90), after);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(301, 161)]
    [InlineData(482, 258)]
    public void Fractional_clipping_never_exceeds_the_buffer_edges(int width, int height)
    {
        var layout = new NativeViewLayout(new Rect(0.1f, 0.1f, 241, 129), new Rect(239.7f, 127.8f, 4, 4), default, 0, true, 1.25);
        var geometry = WaylandNativeViewLayoutMath.Compute(layout);
        var viewport = WpeViewport.Compute(layout, geometry, new PixelSize(width, height));

        Assert.True(geometry.IsVisible && geometry.IsClipped);
        Assert.InRange(viewport.X, 0, width * 256 - 1);
        Assert.InRange(viewport.Y, 0, height * 256 - 1);
        Assert.Equal(width * 256, viewport.X + viewport.Width);
        Assert.Equal(height * 256, viewport.Y + viewport.Height);
    }

    [Fact]
    public void Wpe_modifier_bits_match_keyboard_and_button_protocol_values()
    {
        Assert.Equal(0u, WpeView.Modifiers(KeyModifiers.None));
        Assert.Equal(1u, WpeView.Modifiers(KeyModifiers.Control));
        Assert.Equal(2u, WpeView.Modifiers(KeyModifiers.Shift));
        Assert.Equal(12u, WpeView.Modifiers(KeyModifiers.Alt | KeyModifiers.Meta));
        Assert.Equal(0x1503u, WpeView.Modifiers(KeyModifiers.Shift | KeyModifiers.Control,
            PointerButtons.Left | PointerButtons.Right | PointerButtons.X2));
    }

    [Fact]
    public void Clipboard_import_requires_a_paste_gesture()
    {
        Assert.True(WpeView.IsPaste('v', KeyModifiers.Control));
        Assert.True(WpeView.IsPaste('V', KeyModifiers.Control | KeyModifiers.Shift));
        Assert.True(WpeView.IsPaste(0xff63, KeyModifiers.Shift));
        Assert.False(WpeView.IsPaste('v', KeyModifiers.None));
        Assert.False(WpeView.IsPaste('v', KeyModifiers.Control | KeyModifiers.AltGraph));
        Assert.False(WpeView.IsPaste('c', KeyModifiers.Control));
    }

    [Fact]
    public void Surrounding_text_converts_utf8_indices_to_utf16_without_splitting_surrogates()
    {
        var state = WpeInputMethod.DecodeSurrounding("中🎧文"u8, 7, 3);
        Assert.Equal("中🎧文", state.Text);
        Assert.Equal(new TextInputRange(1, 3), state.Selection);
    }

    [Fact]
    public void Long_surrounding_text_stays_within_the_protocol_limit_around_the_caret()
    {
        string text = new string('字', 3000) + "🎧" + new string('文', 2200);
        var state = WpeInputMethod.DecodeSurrounding(Encoding.UTF8.GetBytes(text), 9004, 9000);
        Assert.InRange(Encoding.UTF8.GetByteCount(state.Text), 1, 4000);
        Assert.DoesNotContain('\ufffd', state.Text);
        Assert.Equal("🎧", state.Text[state.Selection.Start..state.Selection.End]);
    }

    [Theory]
    [InlineData(5, TextInputContentType.Url)]
    [InlineData(6, TextInputContentType.Email)]
    [InlineData(8, TextInputContentType.Password)]
    [InlineData(9, TextInputContentType.Password)]
    [InlineData(11, TextInputContentType.Search)]
    public void Web_input_purpose_and_private_hint_reach_the_text_client(int purpose, TextInputContentType type)
    {
        var options = WpeInputMethod.MapOptions(purpose, 1 << 11);
        Assert.Equal(type, options.ContentType);
        Assert.False(options.AutoCorrect);
    }
}
