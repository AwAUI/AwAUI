using System;
using System.Linq;
using AwAUI.Browser;
using AwAUI.Platform;

namespace AwAUI.Browser.Tests;

/// <summary>
/// HTML5 拖放（design/04「拖放」）的纯逻辑：effectAllowed 映射、效果交集、格式解析、
/// 进入 / 悬停的格式数据与放下时的完整数据（文本、HTML、URI 列表、自定义 MIME、文件条目）。
/// JS 端的 DOM 接线由 node/drag-smoke.mjs 覆盖；本机没有真实浏览器可用。
/// </summary>
public class BrowserDragCodecTests
{
    [Theory]
    [InlineData("none", DragDropEffects.None)]
    [InlineData("copy", DragDropEffects.Copy)]
    [InlineData("move", DragDropEffects.Move)]
    [InlineData("link", DragDropEffects.Link)]
    [InlineData("copyLink", DragDropEffects.Copy | DragDropEffects.Link)]
    [InlineData("copyMove", DragDropEffects.Copy | DragDropEffects.Move)]
    [InlineData("linkMove", DragDropEffects.Link | DragDropEffects.Move)]
    [InlineData("all", DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link)]
    [InlineData("uninitialized", DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link)]
    [InlineData("", DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link)]
    [InlineData(null, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link)]
    [InlineData("COPY", DragDropEffects.Copy)]
    [InlineData("something-unknown", DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link)]
    public void EffectAllowed_maps_to_source_effects(string? value, DragDropEffects expected) =>
        Assert.Equal(expected, BrowserDragCodec.FromEffectAllowed(value));

    [Theory]
    // 多个位同时存在时按 Copy → Move → Link 的优先级选一个
    [InlineData(DragDropEffects.Copy | DragDropEffects.Move, "copy")]
    [InlineData(DragDropEffects.Move | DragDropEffects.Link, "move")]
    [InlineData(DragDropEffects.Link, "link")]
    [InlineData(DragDropEffects.None, "none")]
    public void Selected_effect_maps_to_a_dom_drop_effect(DragDropEffects effect, string expected) =>
        Assert.Equal(expected, BrowserDragCodec.ToDropEffectName(effect));

    [Fact]
    public void Sanitize_intersects_with_allowed_effects_and_clears_unknown_bits()
    {
        var allowed = DragDropEffects.Copy | DragDropEffects.Move;
        Assert.Equal(DragDropEffects.Move, BrowserDragCodec.Sanitize(DragDropEffects.Move, allowed));
        Assert.Equal(DragDropEffects.None, BrowserDragCodec.Sanitize(DragDropEffects.Link, allowed));
        Assert.Equal(DragDropEffects.None, BrowserDragCodec.Sanitize((DragDropEffects)0x40, allowed));
        Assert.Equal(DragDropEffects.Copy, BrowserDragCodec.Sanitize(DragDropEffects.Copy | DragDropEffects.Link, allowed));
    }

    [Fact]
    public void Modifiers_mask_unknown_bits()
    {
        Assert.Equal(KeyModifiers.Shift | KeyModifiers.Control, BrowserDragCodec.ToModifiers(1 | 2 | 0x80));
        Assert.Equal(KeyModifiers.None, BrowserDragCodec.ToModifiers(0));
    }

    [Fact]
    public void Formats_are_split_and_deduplicated()
    {
        Assert.Equal(new[] { "text/plain", "text/html", "Files" },
            BrowserDragCodec.ParseFormats("text/plain\u001ftext/html\u001ftext/plain\u001fFiles"));
        Assert.Empty(BrowserDragCodec.ParseFormats(""));
        Assert.Empty(BrowserDragCodec.ParseFormats(null));
    }

    [Fact]
    public void Enter_and_over_carry_formats_without_content()
    {
        var data = BrowserDragCodec.DecodeFormatOnly("text/plain\u001fFiles");

        Assert.False(data.IsEmpty); // 有格式（即使没有内容）
        Assert.Null(data.Text);
        Assert.Null(data.Html);
        Assert.Empty(data.Uris);
        Assert.Empty(data.Files);
        Assert.Equal(2, data.Custom.Count);
        Assert.Empty(data.Custom["text/plain"]);
        Assert.Empty(data.Custom["Files"]);
    }

    [Fact]
    public void Drop_decodes_text_html_uris_and_custom_formats()
    {
        string custom =
            Uri.EscapeDataString("application/x-awaui") + "\u001f" + Uri.EscapeDataString("{\"a\":1}") + "\n" +
            Uri.EscapeDataString("text/plain") + "\u001f" + Uri.EscapeDataString("ignored") + "\n" + // 专用字段已表示
            "malformed-record\n";

        var data = BrowserDragCodec.DecodeDrop(
            "text/plain\u001ftext/html\u001ftext/uri-list\u001fapplication/x-awaui",
            "hello", "<b>hi</b>", "https://example.com/a\r\n# comment\r\n\r\nfile:///tmp/x", custom);

        Assert.Equal("hello", data.Text);
        Assert.Equal("<b>hi</b>", data.Html);
        var uri = Assert.Single(data.Uris);
        Assert.Equal("https://example.com/a", uri.AbsoluteUri);
        Assert.False(data.IsEmpty);
        Assert.True(data.Custom.ContainsKey("application/x-awaui"));
        Assert.Equal("{\"a\":1}", System.Text.Encoding.UTF8.GetString(data.Custom["application/x-awaui"]));
        Assert.False(data.Custom.ContainsKey("text/plain"));
    }

    [Fact]
    public void Empty_text_formats_are_treated_as_absent()
    {
        var data = BrowserDragCodec.DecodeDrop("text/plain\u001ftext/html", "", "", "", null);

        Assert.Null(data.Text);
        Assert.Null(data.Html);
        Assert.True(data.IsEmpty);
    }

    [Fact]
    public void Uri_list_keeps_only_absolute_non_file_uris()
    {
        Assert.Empty(BrowserDragCodec.ParseUriList(null));
        Assert.Equal(new[] { new Uri("https://a.example/"), new Uri("mailto:x@example.com") },
            BrowserDragCodec.ParseUriList("https://a.example/\n\n#comment\nnot a uri\nfile:///tmp/a\nmailto:x@example.com"));
    }

    [Fact]
    public void Custom_records_skip_empty_names_and_never_throw_on_bad_escapes()
    {
        string payload =
            "no-separator\n" +        // 没有分隔符
            "\u001fno-name\n" +      // 空名称
            "%E0%A4%A\u001fvalue\n" + // 非法百分号转义（.NET 保留原样，不抛异常）
            "application/json\u001f%7B%7D";

        var records = BrowserDragCodec.ParseCustom(payload);

        Assert.Contains(records, r => r.Key == "application/json" && r.Value == "{}");
        Assert.DoesNotContain(records, r => r.Key.Length == 0);
        Assert.DoesNotContain(records, r => r.Key == "no-separator");
    }
}

/// <summary>matchMedia / CSS 系统色解析的纯逻辑（<see cref="BrowserPreferenceCodec"/>）。</summary>
public class BrowserPreferenceCodecTests
{
    [Fact]
    public void Preference_flags_parse_and_bad_input_is_safe()
    {
        Assert.Equal(new[] { true, false }, BrowserPreferenceCodec.ParsePreferenceFlags(new[] { 1.0, 0 }));
        Assert.Equal(new[] { false, true }, BrowserPreferenceCodec.ParsePreferenceFlags(new[] { 0.0, 2 })); // 非零即 true
        Assert.Equal(new[] { false, false }, BrowserPreferenceCodec.ParsePreferenceFlags(null));
        Assert.Equal(new[] { false, false }, BrowserPreferenceCodec.ParsePreferenceFlags(new[] { 1.0 })); // 截断
    }

    [Fact]
    public void Settings_parse_high_contrast_and_accent_color()
    {
        var snapshot = BrowserPreferenceCodec.ParseSettings("1|1|rgb(0, 122, 255)");

        Assert.True(snapshot.HighContrast);
        Assert.NotNull(snapshot.AccentColor);
        var color = snapshot.AccentColor!.Value;
        Assert.Equal(0, (int)Math.Round(color.R * 255));
        Assert.Equal(122, (int)Math.Round(color.G * 255));
        Assert.Equal(255, (int)Math.Round(color.B * 255));
        Assert.Equal(1f, color.A);
        Assert.False(snapshot.PrimaryPointerCoarse);
        Assert.False(snapshot.AnyPointerCoarse);
    }

    [Fact]
    public void Settings_parse_pointer_capabilities_with_backward_compatible_defaults()
    {
        var coarse = BrowserPreferenceCodec.ParseSettings("0|0||1|1");
        Assert.True(coarse.PrimaryPointerCoarse);
        Assert.True(coarse.AnyPointerCoarse);

        var legacy = BrowserPreferenceCodec.ParseSettings("0|0|");
        Assert.False(legacy.PrimaryPointerCoarse);
        Assert.False(legacy.AnyPointerCoarse);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("not-a-setting")]
    [InlineData("0|0|")]
    [InlineData("0|1|not-a-color")]
    [InlineData("0|1|rgb(1, 2)")]
    [InlineData("0|1|rgb(1, 2, 300)")] // 越界分量被钳制，仍算有效颜色
    public void Settings_bad_input_never_throws(string? payload)
    {
        var snapshot = BrowserPreferenceCodec.ParseSettings(payload);
        Assert.False(snapshot.HighContrast);
    }

    [Theory]
    [InlineData("rgb(10, 20, 30)", 10, 20, 30)]
    [InlineData("rgba(255, 0, 128, 0.5)", 255, 0, 128)]
    [InlineData("rgb(255 0 128 / 0.5)", 255, 0, 128)]
    [InlineData("rgb(100%, 50%, 0%)", 255, 128, 0)]
    [InlineData("#0a141e", 10, 20, 30)]
    [InlineData("color(srgb 0.1 0.2 0.3)", 26, 51, 76)]
    public void Css_colors_parse_to_rgb(string value, int r, int g, int b)
    {
        Assert.True(BrowserPreferenceCodec.TryParseCssColor(value, out var color));
        Assert.Equal(r, (int)Math.Round(color.R * 255));
        Assert.Equal(g, (int)Math.Round(color.G * 255));
        Assert.Equal(b, (int)Math.Round(color.B * 255));
    }

    [Theory]
    [InlineData("")]
    [InlineData("nope")]
    [InlineData("hsl(1, 2%, 3%)")]
    [InlineData("rgb()")]
    [InlineData("color(display-p3 1 0 0)")]
    public void Unsupported_colors_are_rejected(string value) =>
        Assert.False(BrowserPreferenceCodec.TryParseCssColor(value, out _));

    [Fact]
    public void Snapshot_equality_compares_flags_and_color()
    {
        var a = new BrowserPlatformSettingsSnapshot(true, new Color(0.1f, 0.2f, 0.3f));
        var b = new BrowserPlatformSettingsSnapshot(true, new Color(0.1f, 0.2f, 0.3f));
        var c = new BrowserPlatformSettingsSnapshot(true, null);
        Assert.True(a.Equals(b));
        Assert.False(a.Equals(c));
        Assert.False(a.Equals(new BrowserPlatformSettingsSnapshot(true, a.AccentColor, primaryPointerCoarse: true)));
    }
}
