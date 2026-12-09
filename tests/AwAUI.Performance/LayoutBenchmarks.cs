using AwAUI.Layout;
using BenchmarkDotNet.Attributes;

namespace AwAUI.Performance;

/// <summary>
/// 真实 LayoutEngine。覆盖 P3.1（递归遍历用的列表池预热）。
/// 树结构与 tests/AwAUI.Layout.UnitTests/PerformanceTests 相同：约 1 万个节点的 flex 列 / 行 / 文本叶子。
/// </summary>
public class LayoutBenchmarks
{
    LayoutNode _large = null!;
    LayoutEngine _engine = null!;
    int _flip;

    static LayoutStyle Block => LayoutStyle.Default;
    static LayoutStyle Row => LayoutStyle.Default with { Display = Display.Flex };
    static LayoutStyle Column => LayoutStyle.Default with { Display = Display.Flex, FlexDirection = FlexDirection.Column };

    static LayoutNode Text(string text, LayoutStyle style) => new(style) { Measure = new FakeText(text) };

    static LayoutNode BuildTree(int sections, int rows, int leaves)
    {
        var root = new LayoutNode(Column with { Padding = new(8), RowGap = 4 });
        for (int sct = 0; sct < sections; sct++)
        {
            var section = new LayoutNode(Column with { Padding = new(4), Border = new(1f), RowGap = 2 });
            section.AddChild(Text("section header " + sct, Block));
            for (int r = 0; r < rows; r++)
            {
                var row = new LayoutNode(Row with { ColumnGap = 2, Padding = new(2), FlexWrap = r % 2 == 0 ? FlexWrap.NoWrap : FlexWrap.Wrap, AlignItems = AlignItems.Center });
                for (int i = 0; i < leaves; i++)
                {
                    var style = i % 2 == 0 ? Block with { FlexGrow = 1, FlexBasis = 0, MinWidth = 0 } : Block with { Padding = new(1, 3) };
                    row.AddChild(Text(i % 3 == 0 ? "lorem ipsum" : "do", style));
                }
                section.AddChild(row);
            }
            root.AddChild(section);
        }
        return root;
    }

    [GlobalSetup]
    public void Setup()
    {
        _large = BuildTree(50, 4, 49);
        _engine = new LayoutEngine();
        _engine.Compute(_large, new Size(1600, 900));
    }

    /// <summary>约 1 万节点完整重排（每次视口宽度变化，例如拖动窗口）。</summary>
    [Benchmark]
    public void FullRelayout10k() => _engine.Compute(_large, new Size((_flip ^= 1) == 0 ? 1400 : 1500, 900));

    /// <summary>新建引擎并布局一棵小树（约 120 节点；弹出层 / 离屏测量常见）。包含构造函数里的池预热开销。</summary>
    [Benchmark]
    public void NewEngineSmallTree()
    {
        var tree = BuildTree(2, 3, 19);
        new LayoutEngine().Compute(tree, new Size(800, 600));
    }
}

/// <summary>假文本：单词宽度 = 字符数 × 10，空格 10，行高 20。按可用宽度贪心断行。</summary>
sealed class FakeText : LayoutMeasure
{
    readonly float[] _words;

    public FakeText(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _words = new float[parts.Length];
        for (int i = 0; i < parts.Length; i++) _words[i] = parts[i].Length * 10;
    }

    public override Size Measure(LayoutNode node, in MeasureConstraints c)
    {
        if (_words.Length == 0) return new Size(0, 0);
        float limit = c.Width.Kind switch
        {
            AvailableSpaceKind.MinContent => 0,
            AvailableSpaceKind.MaxContent => float.PositiveInfinity,
            _ => c.Width.Value,
        };
        float line = 0, max = 0;
        int lines = 1;
        bool empty = true;
        foreach (var w in _words)
        {
            if (empty) { line = w; empty = false; }
            else if (line + 10 + w <= limit + 0.001f) line += 10 + w;
            else { max = Math.Max(max, line); lines++; line = w; }
        }
        return new Size(Math.Max(max, line), lines * 20);
    }

    public override float GetBaseline(LayoutNode node, Size contentSize) => 16;
}
