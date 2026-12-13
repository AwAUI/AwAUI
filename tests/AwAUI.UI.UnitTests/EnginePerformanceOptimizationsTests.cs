using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>基础使用热路径的引擎优化回归测试（双代缓存、图片空闲 LRU、TextEditHistory 字符上限、Label 零属性分配、Sticky 增量跟踪）。</summary>
public sealed class EnginePerformanceOptimizationsTests
{
    static byte[] Png(int w, int h, Color color)
    {
        using var bmp = new Bitmap(new PixelSize(w, h));
        bmp.Clear(color);
        return PngCodec.Encode(bmp);
    }

    sealed class CountingImageSource : ImageSource
    {
        readonly string _key;
        readonly byte[] _png;
        public int LoadCount { get; private set; }

        public CountingImageSource(string key, byte[] png) { _key = key; _png = png; }

        public override object Key => _key;

        public override bool PreferAsync => false;

        protected internal override ImageContent Load(ImageLoadContext context)
        {
            LoadCount++;
            return ImageContent.Decode(_png, context);
        }
    }

    [Fact]
    public void ImageCache_retains_static_bitmaps_within_lru_budget_and_skips_redecode()
    {
        var show = new State<int>(1);
        var srcA = new CountingImageSource("a", Png(16, 16, Color.White));
        var srcB = new CountingImageSource("b", Png(16, 16, Color.Black));
        var h = new PipelineHarness(new Lambda
        {
            Render = () => show.Value switch
            {
                1 => new Div { Children = [new Image { Id = "img", Source = srcA }] },
                2 => new Div { Children = [new Image { Id = "img", Source = srcB }] },
                _ => new Div(),
            },
        });
        // 每张 16x16 位图估算至少 4096 字节；配额仅容下 1 张，验证 LRU 淘汰与热图命中。
        h.Root.Images.MaxRetainedDecodedBytes = 4096;
        Assert.Equal(1, srcA.LoadCount);
        Assert.Equal(1, h.Root.Images.Count);

        // 卸载 A：进入空闲保留池，不增加活跃 Count。
        show.Value = 0;
        h.Frame();
        Assert.Equal(0, h.Root.Images.Count);
        Assert.Equal(1, h.Root.Images.RetainedCount);

        // 重新挂载 A：直接命中保留池，不重复解码。
        show.Value = 1;
        h.Frame();
        Assert.Equal(1, srcA.LoadCount);
        Assert.Equal(1, h.Root.Images.Count);
        Assert.Equal(0, h.Root.Images.RetainedCount);

        // 卸载 A 再加载并卸载 B：B 挤出 A（LRU 容量 4096）。
        show.Value = 0;
        h.Frame();
        Assert.Equal(1, h.Root.Images.RetainedCount);

        show.Value = 2;
        h.Frame();
        Assert.Equal(1, srcB.LoadCount);

        show.Value = 0;
        h.Frame();
        Assert.Equal(1, h.Root.Images.RetainedCount);

        // B 仍命中缓存；A 已被 LRU 淘汰，重新挂载会再次解码。
        show.Value = 2;
        h.Frame();
        Assert.Equal(1, srcB.LoadCount);

        show.Value = 1;
        h.Frame();
        Assert.Equal(2, srcA.LoadCount);

        // NotifyChanged 会让空闲保留池中的对应条目失效。
        show.Value = 0;
        h.Frame();
        Assert.Equal(1, h.Root.Images.RetainedCount);
        Assert.False(h.Root.Images.NotifyChanged(srcA));
        Assert.Equal(0, h.Root.Images.RetainedCount);
    }

    [Fact]
    public void InlineStyle_two_generation_cache_preserves_hot_static_styles_across_dynamic_bursts()
    {
        var h = new PipelineHarness(new Div { Id = "box", Style = "padding: 8px; margin: 4px" });
        var el = h.El("box");
        var hotStyle = h.Pipeline.GetInlineStyle("padding: 8px; margin: 4px", el, cacheable: true);

        // 连续写入 2500 个一次性动态内联样式（超过 2048 总量），期间持续访问静态热样式，
        // 双代缓存会将热样式晋升到当前代，不会像全量 Clear() 那样把热样式洗掉。
        for (int i = 0; i < 2500; i++)
        {
            if (i % 500 == 0)
            {
                var check = h.Pipeline.GetInlineStyle("padding: 8px; margin: 4px", el, cacheable: true);
                Assert.Same(hotStyle, check);
            }
            h.Pipeline.GetInlineStyle($"margin-left: {i}px", el, cacheable: true);
        }

        var afterBurst = h.Pipeline.GetInlineStyle("padding: 8px; margin: 4px", el, cacheable: true);
        Assert.Same(hotStyle, afterBurst);
    }

    [Fact]
    public void TextEditHistory_bounds_total_characters_for_large_documents()
    {
        var history = new TextEditHistory("", 0, 0);
        string chunk = new string('x', 500_000); // 500K chars per snapshot
        for (int i = 1; i <= 10; i++)
        {
            string doc = chunk + i;
            history.Record(doc, doc.Length, doc.Length, TextEditHistory.EditKind.Other, 0, doc.Length);
        }

        int undoCount = 0;
        while (history.TryUndo(out _, out _, out _))
            undoCount++;

        // 10 * 500K = 5M 字符，超过 2M 上限后应淘汰较早快照，同时仍保留可用撤销步数。
        Assert.InRange(undoCount, 1, 4);
    }

    [Fact]
    public void Label_without_For_does_not_allocate_attributes_map()
    {
        var label = new Label { Id = "lbl", Children = [new Text("Name")] };
        var h = new PipelineHarness(label);
        Assert.Equal("lbl", h.El("lbl").Id);
        Assert.Null(h.El("lbl").GetAttribute("for"));
        Assert.Null(label.AttributesOrNull);
    }

    [Fact]
    public void ScrollShift_recovers_after_sticky_element_unmounts()
    {
        var showSticky = new State<bool>(true);
        var ctrl = new ScrollController();
        var h = new PipelineHarness(new Lambda
        {
            Render = () =>
            {
                var items = new NodeList();
                for (int i = 0; i < 30; i++)
                    items.Add(new Div { Key = i, Style = "height: 40px; background: #ffffff" });
                var scroller = new Div
                {
                    Id = "scroll",
                    ScrollController = ctrl,
                    Style = "width: 200px; height: 200px; overflow-y: auto; background: #ffffff",
                    Children = items,
                };
                var rootChildren = new NodeList { scroller };
                if (showSticky.Value)
                    rootChildren.Add(new Div { Id = "stk", Style = "position: sticky; top: 0; height: 20px" });
                return new Div { Style = "width: 400px; height: 400px; background: #ffffff", Children = rootChildren };
            },
        });
        h.Pipeline.ScrollShiftOptimization = true;

        // 存在 sticky 时禁用 ScrollShift
        ctrl.ScrollTo(0, 40);
        h.Frame();
        Assert.Null(h.Pipeline.LastScrollShift);

        // 卸载 sticky 后，追踪集合惰性清理，纯滚动重新启用 ScrollShift
        showSticky.Value = false;
        h.Frame();
        ctrl.ScrollTo(0, 80);
        h.Frame();
        Assert.NotNull(h.Pipeline.LastScrollShift);
    }
}
