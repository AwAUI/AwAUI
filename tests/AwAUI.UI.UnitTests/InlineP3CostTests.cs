using System.Diagnostics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化第 3 期的开销测量（design/27 §4 P3「性能」）：图文段落中用到 / 不用图层组（opacity / filter）与 ::first-line / ::first-letter 时，
/// 稳态帧（无变化）、只换颜色的帧（行内元素悬停换色）与改宽度的帧（首行断点随之变化）的每帧分配与耗时，以及 10 万字富文本的首帧与增量编辑。
/// 断言的是分配（稳态帧不分配、用到新特性不增加稳态分配）；时间只输出（用 -c Release 测数字，见测试输出）。
/// </summary>
public class InlineP3CostTests(Xunit.Abstractions.ITestOutputHelper output)
{
    sealed class Tag : ElementNode
    {
        readonly string _tag;

        public Tag(string tag, params Node[] children)
        {
            _tag = tag;
            foreach (var c in children) Children.Add(c);
        }

        protected internal override Element CreateElement() => new Element(_tag);
    }

    const string Css = """
        root { font-size: 13px; line-height: 18px; color: #1f2328; }
        .p { margin-bottom: 6px; }
        .hl { background-color: #fde68a; padding: 1px 2px; }
        .lk { color: #1d4ed8; text-decoration: underline; }
        .hot { color: #dc2626; }
        .fx::first-line { font-weight: 700; color: #0f766e; }
        .fx::first-letter { font-size: 22px; color: #b91c1c; padding-right: 2px; }
        .op { opacity: 0.7; }
        .gs { filter: grayscale(1); }
        """;

    /// <summary>40 个段落，每段若干行内元素；<paramref name="p3"/> 时段落带首行 / 首字母，部分行内元素带 opacity / filter。</summary>
    static Node Scene(bool p3, int hot, int width)
    {
        var list = new NodeList();
        for (int i = 0; i < 40; i++)
        {
            list.Add(new Div
            {
                Key = i,
                Class = p3 ? "p fx" : "p",
                Children =
                [
                    "Paragraph " + i + " opens with plain words before ",
                    new Tag("b", "bold words") { Key = 1 },
                    ", a ",
                    new Tag("a", "link that wraps") { Key = 2, Class = i == hot ? "lk hot" : "lk" },
                    " and ",
                    new Tag("span", "a highlighted phrase") { Key = 3, Class = p3 ? "hl op" : "hl" },
                    " then ",
                    new Tag("i", "muted tail") { Key = 4, Class = p3 ? "gs" : "" },
                    " to finish the paragraph.",
                ],
            });
        }
        return new Div { Style = $"width: {width}px", Children = list };
    }

    readonly record struct Cost(double Bytes, double Ms);

    static Cost Measure(PipelineHarness h, Action change, int frames)
    {
        // 预热（JIT、缓存与池）
        for (int i = 0; i < 10; i++)
        {
            change();
            h.Frame();
        }
        var times = new List<double>(frames);
        var bytes = new List<long>(frames);
        for (int i = 0; i < frames; i++)
        {
            change();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            h.Frame();
            sw.Stop();
            bytes.Add(GC.GetAllocatedBytesForCurrentThread() - before);
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        // 分配取每帧的中位数而不是平均值：预热之后仍可能有一次性的分配（分层 JIT 换入新代码、首次初始化等），
        // 平均到 200 帧上会让最先测的配置多出十几字节（CI 上见过 55.52 对 40），而它们不是每帧的开销
        bytes.Sort();
        return new Cost(bytes[bytes.Count / 2], times[times.Count / 2]);
    }

    [Fact]
    public void Frame_cost_with_and_without_p3_features()
    {
        var results = new Dictionary<string, (Cost Steady, Cost Recolor, Cost Resize)>();
        foreach (var (name, inline, p3) in new[] { ("off", false, false), ("on, no P3", true, false), ("on, P3", true, true) })
        {
            var hot = new State<int>(0);
            var width = new State<int>(520);
            var h = new PipelineHarness(new Lambda { Render = () => Scene(p3, hot.Value, width.Value) }, Css, 640, 2400, 1, inlineFormatting: inline);
            var steady = Measure(h, () => { }, 200);
            int k = 0;
            var recolor = Measure(h, () => hot.Value = ++k % 40, 100);
            int j = 0;
            var resize = Measure(h, () => width.Value = 480 + (++j % 2) * 40, 40);
            results[name] = (steady, recolor, resize);
            output.WriteLine(FormattableString.Invariant(
                $"{name,-10}: steady {steady.Bytes:F0} B / {steady.Ms:F3} ms; recolor {recolor.Bytes / 1024:F1} KB / {recolor.Ms:F3} ms; resize {resize.Bytes / 1024:F1} KB / {resize.Ms:F3} ms"));
        }
        // 稳态帧：用到新特性不增加分配（测试宿主自身每帧有几十字节的固定分配，三种情况相同）
        Assert.Equal(results["off"].Steady.Bytes, results["on, no P3"].Steady.Bytes);
        Assert.Equal(results["off"].Steady.Bytes, results["on, P3"].Steady.Bytes);
        Assert.True(results["off"].Steady.Bytes < 256, $"steady {results["off"].Steady.Bytes} B");
    }

    [Fact]
    public void Hundred_thousand_character_rich_text()
    {
        // 第一轮只预热（JIT），不输出
        int warm = 0;
        foreach (bool firstLine in new[] { false, false, true })
        {
            var text = new State<string>("x");
            Node Tree()
            {
                var children = new NodeList();
                for (int i = 0; i < 2000; i++)
                {
                    children.Add("Words in run " + i.ToString("D4") + " of the long text ");
                    children.Add(new Tag("b", i == 1000 ? text.Value : "bold") { Key = i });
                }
                return new Div { Class = firstLine ? "fx" : "", Style = "width: 600px", Children = children };
            }
            var sw = Stopwatch.StartNew();
            var h = new PipelineHarness(new Lambda { Render = Tree }, Css, 640, 400, 1, inlineFormatting: true);
            double mount = sw.Elapsed.TotalMilliseconds;
            int n = 0;
            var edit = Measure(h, () => text.Value = "edit " + (++n), 10);
            if (warm++ == 0) continue;
            output.WriteLine(FormattableString.Invariant(
                $"100k chars, first-line {(firstLine ? "on " : "off")}: mount {mount:F1} ms; text edit {edit.Ms:F2} ms, {edit.Bytes / 1048576:F2} MB per frame"));
        }
    }
}
