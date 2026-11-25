using AwAUI.Css;
using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Tests.Shared;
using Xunit.Abstractions;

namespace AwAUI.Tailwind.UnitTests;

/// <summary>
/// 微基准：Tailwind 全量样式表（3000 个候选，含 hover / md / dark / group-hover / data-* 等变体）下 2000 个元素的整树重算。
/// 只打印测量结果（线程 CPU 时间与每元素分配），断言只捕捉数量级的退化（CI 机器差异大）。
/// 与 CSS 引擎改动前后对照用：样式表不使用 @scope / @counter-style / attr() / 系统颜色 / 字体相对单位时，这些特性不应带来额外开销。
/// </summary>
public class TailwindRecalcBenchmarkTests
{
    readonly ITestOutputHelper _output;

    public TailwindRecalcBenchmarkTests(ITestOutputHelper output) => _output = output;

    sealed class Node : StyleElement
    {
        readonly List<string> _classes;
        public readonly List<Node> Children = new();
        Node? _parent, _prev, _next;

        public Node(string tag, List<string> classes)
        {
            Tag = tag;
            _classes = classes;
        }

        public ComputedStyle? Style;

        public void Add(Node child)
        {
            child._parent = this;
            if (Children.Count > 0)
            {
                var last = Children[Children.Count - 1];
                last._next = child;
                child._prev = last;
            }
            Children.Add(child);
        }

        public override string Tag { get; }
        public override string? Id => null;
        public override IReadOnlyList<string> Classes => _classes;
        public override string? GetAttribute(string name) => null;
        public override StyleElement? Parent => _parent;
        public override StyleElement? PreviousSibling => _prev;
        public override StyleElement? NextSibling => _next;
        public override StyleElement? FirstChild => Children.Count > 0 ? Children[0] : null;
        public override PseudoStates States => PseudoStates.None;
        public override bool IsEmpty => Children.Count == 0;
        public override ComputedStyle? CurrentStyle => Style;
    }

    static Node BuildTree(IReadOnlyList<string> candidates, int count)
    {
        var rng = new Random(7);
        var tags = new[] { "div", "span", "button", "p", "section", "a" };
        List<string> Classes()
        {
            var list = new List<string>();
            int n = 2 + rng.Next(7);
            for (int i = 0; i < n; i++) list.Add(candidates[rng.Next(candidates.Count)]);
            return list;
        }
        var root = new Node("div", Classes());
        var all = new List<Node> { root };
        for (int i = 1; i < count; i++)
        {
            var parent = all[rng.Next(all.Count)];
            var n = new Node(tags[i % tags.Length], Classes());
            parent.Add(n);
            all.Add(n);
        }
        return root;
    }

    static int ResolveAll(StyleEngine engine, Node root)
    {
        int count = 0;
        var stack = new Stack<(Node, ComputedStyle?)>();
        stack.Push((root, null));
        using var batch = engine.BeginRecalcBatch();
        while (stack.Count > 0)
        {
            var (n, parent) = stack.Pop();
            n.Style = engine.Resolve(n, parent);
            count++;
            for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push((n.Children[i], n.Style));
        }
        return count;
    }

    [Fact]
    public void Full_tree_recalc_with_tailwind_stylesheet()
    {
        var candidates = PerformanceTests.Make3000Candidates();
        string css = TailwindCompiler.CreateDefault().Build(candidates);
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse(css));
        var root = BuildTree(candidates, 2000);

        // 预热（JIT 分层、索引编译、缓存）：足够多轮让热路径进入优化代码
        for (int i = 0; i < 30; i++) ResolveAll(engine, root);

        const int iterations = 60;
        // 与 UI 的全量重算相同：元素带着上一次的样式（结果相同时沿用旧实例），匹配结果缓存开启。
        // 机器负载会把个别轮次拉长数倍：除平均值外报告每轮的最小值与中位数（比较改动前后时看这两项）
        var passes = new double[iterations];
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int resolved = 0;
        for (int i = 0; i < iterations; i++)
        {
            double t0 = ThreadCpuClock.NowMs();
            resolved += ResolveAll(engine, root);
            passes[i] = ThreadCpuClock.NowMs() - t0;
        }
        long alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        Assert.Equal(2000 * iterations, resolved);
        double perPass = passes.Average();
        Array.Sort(passes);
        double min = passes[0], median = passes[iterations / 2];
        _output.WriteLine($"tailwind {css.Length / 1024} KiB; full recalc 2000 elements: avg {perPass:F2} / median {median:F2} / min {min:F2} ms CPU per pass " +
                          $"({median * 1000 / 2000:F2} µs/element median), {alloc / iterations / 2000} B allocated/element");
        Console.WriteLine($"[TailwindRecalc] avg {perPass:F2} median {median:F2} min {min:F2} ms/pass; {alloc / iterations / 2000} B/element");
        Assert.True(perPass < 5000, $"recalc pass took {perPass} ms");
    }
}
