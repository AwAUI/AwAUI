using System.Globalization;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;

namespace AwAUI.UI.UnitTests;

public sealed class MixedLiveTextTests
{
    static UIHost CreateHost(State<int> tick, State<int> width, State<int> tone, int count, float scale, bool incremental,
        bool clipped = false, [CallerFilePath] string file = "")
    {
        var fonts = new FontCollection();
        fonts.RegisterFile(Path.Combine(Path.GetDirectoryName(file)!, "..", "TestFiles", "Fonts", "NotoSans-Regular.ttf"));
        fonts.SetGenericFamily("sans-serif", "Noto Sans");
        var row = new Div { Class = clipped ? "row constrained" : "row" };
        for (int i = 0; i < count; i++)
        {
            int index = i;
            var label = Text.BindFormatted(() => tick.Value * 10 + index, "D", CultureInfo.InvariantCulture);
            label.Id = $"t{i}";
            row.Children.Add(new Div { Id = $"p{i}", Class = "cell", Children = [label] });
        }
        var extra = Text.BindFormatted(() => width.Value, "D", CultureInfo.InvariantCulture);
        extra.Id = "extra";
        row.Children.Add(new Div { Id = "end", BindClass = () => tone.Value switch
            { 0 => "cell", 1 => "cell on", 3 => "cell clipped", _ => "cell outlined" }, Children = [extra] });
        return AwApp.CreateHost(new HeadlessPlatform { DefaultScale = scale },
            new WindowOptions { Size = new Size((count + 1) * 48, 70) },
            new SoftwareRenderBackend { UseNativeGlyphRasterization = false }, new DefaultTextEngine(fonts),
            row, h =>
            {
                h.Pipeline.IncludeAppStyleSheets = false;
                h.Pipeline.IncrementalPaint = h.PartialRaster = incremental;
                h.Root.Clock = new ManualUIClock();
            }, [StyleSheet.Parse("""
                :root { font-family:sans-serif; font-size:12px; background:white }
                .row { display:flex; flex-direction:row }
                .constrained { overflow:hidden; height:18px; border-radius:8px }
                .constrained .cell { background:#3377aa55 }
                .cell { width:48px; height:30px; display:flex; align-items:center; justify-content:center }
                .on { background:#faa }
                .clipped { overflow:hidden; pointer-events:none; color:#805 }
                .outlined { background:#cdf; border-radius:6px; border:2px solid #026; box-shadow:1px 1px 1px #0004 }
                text { white-space:nowrap }
                """)]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dense_pairs_share_rounded_parent_clip_and_respect_highlights(bool monotonic)
    {
        const int count = 24;
        var tick = new State<int>(1);
        var width = new State<int>(7);
        var tone = new State<int>(0);
        using var h = CreateHost(tick, width, tone, count, 1.5f, true, clipped: true);
        using var full = CreateHost(tick, width, tone, count, 1.5f, false, clipped: true);
        h.Pipeline.MonotonicCullingEnabled = monotonic;
        full.Pipeline.MonotonicCullingEnabled = false;
        h.RunFrame();
        full.RunFrame();
        foreach (var value in new[] { 145, 2, 322, 5 })
        {
            tick.Value = width.Value = value;
            foreach (var host in new[] { h, full })
            {
                var text = host.Root.RootElement.ById("t9");
                if (value > 10) host.Root.Selection.SetHighlights(text, [new TextHighlightSpan(0, 2, Background: new Color(1, 1, 0, 0.6f))]);
                else host.Root.Selection.ClearAllHighlights();
                host.RunFrame();
            }
            Assert.True(h.Pipeline.TextPairsRecorded > 0);
            var actual = ((HeadlessWindow)h.Window).Framebuffer!.ToRgbaUnpremultiplied();
            var expected = ((HeadlessWindow)full.Window).Framebuffer!.ToRgbaUnpremultiplied();
            Assert.True(actual.AsSpan().SequenceEqual(expected));
            foreach (int y in new[] { 1, 14, 19 })
            for (int x = 1; x < 48 * (count + 1); x += 5)
            {
                var at = new Point(x, y);
                Assert.Equal(full.Pipeline.HitTest(at)?.Id, h.Pipeline.HitTest(at)?.Id);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dense_live_labels_keep_local_highlights_with_or_without_selection_highlights(bool registered)
    {
        const int count = 32;
        var tick = new State<int>(1);
        var width = new State<int>(5);
        var tone = new State<int>(0);
        using var recent = CreateHost(tick, width, tone, count, 1.25f, true);
        using var full = CreateHost(tick, width, tone, count, 1.25f, false);
        foreach (var host in new[] { recent, full })
        {
            host.RunFrame();
            var label = Assert.IsType<TextElement>(host.Root.RootElement.ById("t7"));
            label.SetHighlightSpans([new TextHighlightSpan(0, 2, Background: new Color(0, 1, 0, 1))]);
            if (registered)
                host.Root.Selection.SetHighlights(host.Root.RootElement.ById("t9"),
                    [new TextHighlightSpan(0, 1, Background: new Color(1, 0, 0, 1))]);
            host.RunFrame();
        }
        foreach (var value in new[] { 321, 3, 1097 })
        {
            tick.Value = width.Value = value;
            recent.RunFrame();
            full.RunFrame();
            Assert.True(recent.Pipeline.TextPairsRecorded > 0);
            var actual = ((HeadlessWindow)recent.Window).Framebuffer!.ToRgbaUnpremultiplied();
            var expected = ((HeadlessWindow)full.Window).Framebuffer!.ToRgbaUnpremultiplied();
            Assert.True(actual.AsSpan().SequenceEqual(expected));
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void Moving_a_row_after_local_layout_repositions_each_live_label(float scale)
    {
        const int count = 22;
        var tick = new State<int>(1);
        var width = new State<int>(7);
        var tone = new State<int>(0);
        using var h = CreateHost(tick, width, tone, count, scale, true);
        using var full = CreateHost(tick, width, tone, count, scale, false);
        full.Pipeline.ForceFullGeometryWalk = true;
        h.RunFrame();
        full.RunFrame();
        foreach (int value in new[] { 156, 1, 451, 4, 965, 7 })
        {
            tick.Value = width.Value = value;
            foreach (var host in new[] { h, full })
            {
                host.Root.RequestAfterLayout(() =>
                {
                    var first = host.Root.RootElement.ById("p0");
                    first.Parent!.SetStyleOverride("margin-left", value > 10 ? "2.75px" : "0.25px");
                    first.SetStyleOverride("width", value > 10 ? "38px" : "42px");
                });
                host.RunFrame();
            }
            var actual = ((HeadlessWindow)h.Window).Framebuffer!.ToRgbaUnpremultiplied();
            var expected = ((HeadlessWindow)full.Window).Framebuffer!.ToRgbaUnpremultiplied();
            Assert.True(actual.AsSpan().SequenceEqual(expected));
            for (int i = 0; i < count; i++)
                Assert.Equal(full.Root.RootElement.ById($"t{i}").BoundingRect, h.Root.RootElement.ById($"t{i}").BoundingRect);
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void Direct_text_pairs_preserve_hit_order_and_fall_back_for_effects(float scale)
    {
        const int count = 18;
        var tick = new State<int>(4);
        var width = new State<int>(1);
        var tone = new State<int>(0);
        using var h = CreateHost(tick, width, tone, count, scale, true);
        using var full = CreateHost(tick, width, tone, count, scale, false);
        h.RunFrame();
        full.RunFrame();
        foreach (var value in new[] { 112, 3, 432, 123456789, 8 })
        {
            tick.Value = width.Value = value;
            tone.Value = value switch { 3 => 2, 123456789 => 3, _ => 0 };
            h.RunFrame();
            full.RunFrame();
            Assert.True(h.Pipeline.TextPairsRecorded >= count);
            if (tone.Value is 2 or 3) Assert.Equal(count, h.Pipeline.TextPairsRecorded);
            var actual = ((HeadlessWindow)h.Window).Framebuffer!.ToRgbaUnpremultiplied();
            var expected = ((HeadlessWindow)full.Window).Framebuffer!.ToRgbaUnpremultiplied();
            Assert.True(actual.AsSpan().SequenceEqual(expected));
            for (int x = 1; x < 48 * (count + 1); x += 3)
            {
                var at = new Point(x, 14);
                Assert.Equal(full.Pipeline.HitTest(at)?.Id, h.Pipeline.HitTest(at)?.Id);
            }
        }
    }

    [Theory]
    [InlineData(2, 1f)]
    [InlineData(12, 1.5f)]
    public void Stable_siblings_keep_their_measurements_and_match_full_raster_across_repaints(int count, float scale)
    {
        var tick = new State<int>(22);
        var width = new State<int>(7);
        var tone = new State<int>(0);
        using var h = CreateHost(tick, width, tone, count, scale, true);
        using var full = CreateHost(tick, width, tone, count, scale, false);
        void Check()
        {
            h.RunFrame();
            full.RunFrame();
            var actual = ((HeadlessWindow)h.Window).Framebuffer!.ToRgbaUnpremultiplied();
            var expected = ((HeadlessWindow)full.Window).Framebuffer!.ToRgbaUnpremultiplied();
            Assert.True(actual.AsSpan().SequenceEqual(expected), $"tick={tick.Value}, width={width.Value}, tone={tone.Value}");
            Assert.Equal(full.Root.RootElement.ById("extra").BoundingRect, h.Root.RootElement.ById("extra").BoundingRect);
            Assert.Equal((tick.Value * 10).ToString("D", CultureInfo.InvariantCulture),
                h.Root.RootElement.ById("t0").Render!.Paragraph!.Layout.Text);
        }
        Check();
        var first = h.Root.RootElement.ById("t0");
        Assert.True(first.Render!.HasLiveTextSlot);
        tick.Value = 33;
        width.Value = 888;
        Check();
        Assert.False(h.Pipeline.LastFramePureComposite);
        Assert.Equal(1, h.Pipeline.LastTimings.ParagraphsBuilt);
        tick.Value = 55;
        tone.Value = 1;
        Check();
        Assert.Equal(0, h.Pipeline.LastTimings.ParagraphsBuilt);
        h.Pipeline.InvalidateAll();
        Check();
        tick.Value = 66;
        width.Value = 4;
        Check();
        Assert.Equal(1, h.Pipeline.LastTimings.ParagraphsBuilt);
        tick.Value = 77;
        Check();
        Assert.True(h.Pipeline.LastFramePureComposite);
        h.Pipeline.InvalidateAll();
        Check();
    }

    [Theory]
    [InlineData(1f, true)]
    [InlineData(1.5f, false)]
    public void Batch_of_resizing_labels_matches_full_layout_and_resets_decoration_cache(float scale, bool partial)
    {
        const int count = 18;
        var tick = new State<int>(4);
        var width = new State<int>(1);
        var tone = new State<int>(0);
        using var h = CreateHost(tick, width, tone, count, scale, true);
        using var full = CreateHost(tick, width, tone, count, scale, false);
        h.PartialRaster = partial;
        foreach (var value in new[] { 4, 123, 9, 12345, 3, 12345678, 12, 4 })
        {
            tick.Value = value;
            width.Value = value;
            tone.Value = value % 3;
            h.RunFrame();
            full.RunFrame();
            var actual = ((HeadlessWindow)h.Window).Framebuffer!.ToRgbaUnpremultiplied();
            var expected = ((HeadlessWindow)full.Window).Framebuffer!.ToRgbaUnpremultiplied();
            Assert.True(actual.AsSpan().SequenceEqual(expected), $"tick={value}, partial={partial}");
            for (int i = 0; i < count; i++)
            {
                var label = h.Root.RootElement.ById($"t{i}");
                Assert.Equal(full.Root.RootElement.ById($"t{i}").BoundingRect, label.BoundingRect);
                Assert.Equal((value * 10 + i).ToString(CultureInfo.InvariantCulture), label.Render!.Paragraph!.Layout.Text);
            }
        }
    }
}
