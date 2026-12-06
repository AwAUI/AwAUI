using System.Diagnostics;
using System.Globalization;
using System.Text;
using AwAUI.Graphics;
using AwAUI.UI;

namespace AwAUI.TestSupport;

/// <summary>
/// 新布局（行内格式化上下文 + 表格布局，design/27）开关关闭 / 开启两种模式的对照与开销测量，供组件库、DataGrid、DevTools 的对照测试共用。
/// <list type="bullet">
/// <item><see cref="Compare"/>：两棵按相同节点构建的元素树逐个比较包围盒（跳过文本节点：开启时文本节点的几何是文字区间的选区矩形之并，
/// 关闭时是匿名文本段落的盒，按设计不同），再逐像素比较两张渲染结果。</item>
/// <item><see cref="Measure"/>：稳态帧（每次只做一个小改动再执行一帧）的平均分配字节（<see cref="GC.GetAllocatedBytesForCurrentThread"/>，
/// 帧在当前线程上执行）、样式 / 布局 / 绘制耗时（<see cref="RenderPipeline.LastTimings"/>）与展开后的 DisplayList 命令数。</item>
/// </list>
/// 环境变量 <c>AWAUI_LAYOUT_PERF_OUT=路径</c> 时把测量结果追加到该文件（人工对比用，不参与断言）。
/// </summary>
static class LayoutModeParity
{
    /// <summary>
    /// 新布局的默认开关状态（与 <see cref="RenderPipeline"/> 的读取方式相同）：默认开启；设置环境变量 <c>AWAUI_NEW_LAYOUT=0</c>（或 <c>false</c>）时关闭。
    /// </summary>
    public static bool NewLayoutFromEnvironment =>
        !string.Equals(Environment.GetEnvironmentVariable("AWAUI_NEW_LAYOUT"), "0", StringComparison.Ordinal)
        && !string.Equals(Environment.GetEnvironmentVariable("AWAUI_NEW_LAYOUT"), "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>同时设置两个开关。</summary>
    public static void Apply(RenderPipeline pipeline, bool on)
    {
        pipeline.TableLayoutEnabled = on;
        pipeline.InlineFormattingEnabled = on;
    }

    public sealed record Diff(int Rects, int Pixels, string Details)
    {
        public override string ToString() => $"rects={Rects} pixels={Pixels}\n{Details}";
    }

    /// <summary>比较两种模式下的元素几何与像素。<paramref name="tolerance"/> 是包围盒各分量允许的差（逻辑像素）。</summary>
    /// <param name="ignore">不比较像素的区域（设备像素；例如显示窗口序号之类与布局无关、两次构建必然不同的文字）。</param>
    /// <param name="skip">不比较几何的元素（连同其后代），与 <paramref name="ignore"/> 配合排除内容本身就不同的部分。</param>
    public static Diff Compare(Element offRoot, Element onRoot, Bitmap? off, Bitmap? on, float tolerance = 0.5f, int maxLines = 24, IReadOnlyList<Rect>? ignore = null,
        Func<Element, bool>? skip = null)
    {
        var sb = new StringBuilder();
        int rects = 0;
        var stack = new Stack<(Element A, Element B, string Path)>();
        stack.Push((offRoot, onRoot, "root"));
        while (stack.Count > 0)
        {
            var (a, b, path) = stack.Pop();
            if (a.IsTextNode || b.IsTextNode) continue;
            if (skip is not null && (skip(a) || skip(b))) continue;
            // 关闭模式下 text 与 span 是段落：后代并入段落、没有自己的盒（包围盒取段落的），开启时 inline-flex 的 span 中的后代有自己的盒。
            // 只比较到段落本身为止（像素比较仍覆盖其内容）
            bool paragraph = a.Tag is "text" or "span";
            var ra = a.BoundingRect;
            var rb = b.BoundingRect;
            if (Math.Abs(ra.X - rb.X) > tolerance || Math.Abs(ra.Y - rb.Y) > tolerance
                || Math.Abs(ra.Width - rb.Width) > tolerance || Math.Abs(ra.Height - rb.Height) > tolerance)
            {
                if (++rects <= maxLines) sb.Append("  ").Append(path).Append(" off=").Append(ra).Append(" on=").Append(rb).AppendLine();
            }
            if (a.Children.Count != b.Children.Count)
            {
                if (++rects <= maxLines) sb.Append("  child count differs at ").Append(path).AppendLine();
                continue;
            }
            if (paragraph) continue;
            for (int i = a.Children.Count - 1; i >= 0; i--)
                stack.Push((a.Children[i], b.Children[i], path + " > " + Describe(b.Children[i])));
        }

        int pixels = 0;
        if (off is not null && on is not null)
        {
            if (off.Size != on.Size) pixels = -1;
            else
            {
                var pa = off.ToRgbaUnpremultiplied();
                var pb = on.ToRgbaUnpremultiplied();
                int w = off.Width;
                for (int i = 0; i + 3 < pa.Length; i += 4)
                {
                    if (pa[i] == pb[i] && pa[i + 1] == pb[i + 1] && pa[i + 2] == pb[i + 2] && pa[i + 3] == pb[i + 3]) continue;
                    if (ignore is not null && Ignored(ignore, (i / 4) % w, (i / 4) / w)) continue;
                    pixels++;
                }
            }
        }
        return new Diff(rects, pixels, sb.ToString());
    }

    static bool Ignored(IReadOnlyList<Rect> ignore, int x, int y)
    {
        for (int i = 0; i < ignore.Count; i++)
            if (ignore[i].Contains(new Point(x + 0.5f, y + 0.5f))) return true;
        return false;
    }

    static string Describe(Element e)
    {
        var sb = new StringBuilder(e.Tag);
        if (e.Id is { } id) sb.Append('#').Append(id);
        if (e.GetAttribute("data-slot") is { } slot) sb.Append('[').Append(slot).Append(']');
        if (e.ClassName is { Length: > 0 } cls)
            foreach (var c in cls.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3)) sb.Append('.').Append(c);
        return sb.ToString();
    }

    public readonly record struct FrameCost(double AllocBytes, double StyleMs, double LayoutMs, double PaintMs, int Commands, int Elements)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"alloc/frame={AllocBytes,9:F0} B  style={StyleMs,7:F3} ms  layout={LayoutMs,7:F3} ms  paint={PaintMs,7:F3} ms  commands={Commands,6}  elements={Elements,6}");
    }

    /// <summary>
    /// 稳态帧开销：先执行 <paramref name="warmup"/> 次（JIT 分层与缓存预热），再测 <paramref name="samples"/> 次，每次调用
    /// <paramref name="mutate"/> 后执行一帧。返回每帧平均值；命令数取最后一帧展开后的 DisplayList。
    /// </summary>
    public static FrameCost Measure(UIRoot root, Action<int> mutate, int warmup = 200, int samples = 400)
    {
        var pipeline = (RenderPipeline)root.Pipeline!;
        for (int i = 0; i < warmup; i++)
        {
            mutate(i);
            root.RunFrame();
        }
        double style = 0, layout = 0, paint = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples; i++)
        {
            mutate(warmup + i);
            root.RunFrame();
            var t = pipeline.LastTimings;
            style += t.StyleMs;
            layout += t.LayoutMs;
            paint += t.PaintMs;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        return new FrameCost((double)allocated / samples, style / samples, layout / samples, paint / samples,
            CountCommands(pipeline.Frame), CountElements(root.RootElement));
    }

    /// <summary>
    /// 一次整树重排（视口宽度在两个值之间切换）的耗时与分配：反映布局算法本身（而不是增量路径）的开销。
    /// </summary>
    public static FrameCost MeasureRelayout(UIRoot root, float width, float height, int warmup = 30, int samples = 60)
    {
        var pipeline = (RenderPipeline)root.Pipeline!;
        float scale = pipeline.Scale;
        return Measure(root, i => pipeline.SetViewport(new Size(i % 2 == 0 ? width - 37 : width, height), scale), warmup, samples);
    }

    /// <summary>
    /// 全量重算样式的耗时与分配，反映 UA 样式表的规则数与选择器索引的开销：
    /// <paramref name="sheets"/> 为 true 时交替加入 / 移除一个空的作者样式表（含样式表变化后失效索引的重建，与全部样式表的规则数相关）；
    /// 为 false 时交替改变安全区（环境变化，所有元素重新级联，不重建索引）。样式不变，布局与绘制基本走缓存。
    /// </summary>
    public static FrameCost MeasureRestyle(UIRoot root, bool sheets, int warmup = 100, int samples = 200)
    {
        var pipeline = (RenderPipeline)root.Pipeline!;
        if (!sheets) return Measure(root, i => pipeline.SetSafeArea(new Platform.Thickness(0, 0, 0, i % 2)), warmup, samples);
        var probe = AwAUI.Css.StyleSheet.Parse(".aw-restyle-probe { color: red; }", "restyle-probe.css");
        Css.Cascade.CascadeStyleSheet? added = null;
        return Measure(root, _ =>
        {
            if (added is null) added = pipeline.AddStyleSheet(probe);
            else
            {
                pipeline.RemoveStyleSheet(added);
                added = null;
            }
        }, warmup, samples);
    }

    /// <summary>展开嵌套 DisplayList 后的绘制命令数（不计 Save / Restore / Translate / DrawDisplayList）。</summary>
    public static int CountCommands(DisplayList list) => Count(list, 0);

    static int Count(DisplayList list, int depth)
    {
        if (depth > 256) return 0;
        int n = 0;
        var r = list.GetReader();
        while (r.MoveNext())
        {
            switch (r.Op)
            {
                case DrawOp.Save:
                case DrawOp.Restore:
                case DrawOp.Translate:
                    break;
                case DrawOp.DrawDisplayList:
                    n += Count(r.GetResource<DisplayList>(r.Read<Graphics.Commands.DrawDisplayListCmd>().DisplayListRef), depth + 1);
                    break;
                default:
                    n++;
                    break;
            }
        }
        return n;
    }

    public static int CountElements(Element root)
    {
        int n = 0;
        var stack = new Stack<Element>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            n++;
            for (int i = 0; i < e.Children.Count; i++) stack.Push(e.Children[i]);
        }
        return n;
    }

    /// <summary>
    /// 每个界面实例保留的托管内存：先构建两次预热（静态缓存、JIT），再构建 <paramref name="count"/> 个并保持可达，取完整回收后的增量均值。
    /// 同一进程中先后测两种模式时，前一种模式留下的进程级缓存与 ArrayPool 的修剪会让增量失真（实测可为负），
    /// 所以每个进程只测一种模式（<see cref="RetainedMode"/>）。
    /// </summary>
    public static long RetainedPerInstance(Func<object> build, int count = 8)
    {
        var warm = new List<object> { build(), build() };
        long before = CompactedHeapSize();
        var kept = new List<object>(count);
        for (int i = 0; i < count; i++) kept.Add(build());
        long after = CompactedHeapSize();
        GC.KeepAlive(kept);
        GC.KeepAlive(warm);
        return (after - before) / count;
    }

    /// <summary>
    /// 压缩式完整回收（含大对象堆）之后的堆大小。不压缩时 <see cref="GC.GetTotalMemory"/> 含第 2 代中的碎片（被回收对象留下的空隙），
    /// 它取决于此前的分配模式：实测同一界面的存活字节数相同，而碎片相差数百 KB / 实例，掩盖了真正的常驻内存差异。
    /// </summary>
    static long CompactedHeapSize()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        return GC.GetTotalMemory(false);
    }

    /// <summary>保留内存测量的模式（<c>AWAUI_LAYOUT_PERF_MODE=off|on</c>，每个进程一种），未设置时为 null（不测）。</summary>
    public static bool? RetainedMode => Environment.GetEnvironmentVariable("AWAUI_LAYOUT_PERF_MODE") switch
    {
        "off" => false,
        "on" => true,
        _ => null,
    };

    /// <summary>测量输出（<c>AWAUI_LAYOUT_PERF_OUT</c>）。</summary>
    public static void Report(string scene, string mode, FrameCost cost) => Report($"{scene,-34} {mode,-4} {cost}");

    public static void Report(string line)
    {
        Debug.WriteLine(line);
        if (Environment.GetEnvironmentVariable("AWAUI_LAYOUT_PERF_OUT") is { Length: > 0 } path)
        {
            lock (s_reportLock) File.AppendAllText(path, line + Environment.NewLine);
        }
    }

    /// <summary>是否运行开销测量（耗时较长，只在 <c>AWAUI_LAYOUT_PERF=1</c> 时运行）。</summary>
    public static bool PerfEnabled => Environment.GetEnvironmentVariable("AWAUI_LAYOUT_PERF") == "1";

    static readonly object s_reportLock = new();
}
