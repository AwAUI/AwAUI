using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;

namespace AwAUI.Charts.UnitTests;

sealed partial class ChartTestHost : Component
{
    public Func<Node> Render { get; set; } = () => new Fragment();
    protected override Node Build() => Render();
}

sealed partial class SampleVectorAdapter : VectorChartAdapter
{
    protected override void RenderVectorChart(DrawingSurfacePaintContext context) { }
    protected override ChartHitTestResult? HitTestData(Point localPoint, Size logicalSize) => null;
}

public sealed class ChartScalingAndRenderingTests
{
    [Fact]
    public void ChartScale_ComputesNiceRangeAndMapsCoordinates()
    {
        var range = ChartScale.ComputeNiceRange(3, 97, targetTicks: 5);
        Assert.True(range.Min <= 3);
        Assert.True(range.Max >= 97);
        Assert.True(range.Ticks.Count >= 4);

        var plot = new Rect(40, 20, 400, 200);
        Assert.Equal(40f, ChartScale.MapX(0, 0, 10, plot), 2);
        Assert.Equal(440f, ChartScale.MapX(10, 0, 10, plot), 2);
        Assert.Equal(220f, ChartScale.MapY(0, 0, 100, plot), 2);
        Assert.Equal(20f, ChartScale.MapY(100, 0, 100, plot), 2);
    }

    [Fact]
    public void LineChart_RendersDisplayListAndHitTestsPoints()
    {
        var chart = new LineChart
        {
            Title = "Revenue",
            Width = 500,
            Height = 300,
            Smooth = true,
            XLabels = new[] { "Jan", "Feb", "Mar", "Apr" },
            Series = new[]
            {
                new ChartSeries("2025", new double[] { 10, 40, 25, 60 }) { ShowArea = true },
                new ChartSeries("2026", new double[] { 15, 30, 50, 80 }),
            },
        };

        var list = chart.RenderDisplayList();
        Assert.False(list.IsEmpty);
        int lineCount = 0, markerCount = 0;
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == DrawOp.DrawLines) lineCount += reader.GetLines().Length;
            if (reader.Op == DrawOp.FillCircleUnion) markerCount += reader.GetPoints().Length;
        }
        Assert.Equal(chart.ComputeRanges().YRange.Ticks.Count + 2, lineCount);
        Assert.Equal(8, markerCount);
        Assert.True(list.Bounds.Width > 0 && list.Bounds.Height > 0);

        var bounds = new Rect(0, 0, chart.Width, chart.Height);
        var plot = chart.ComputePlotArea(bounds);
        var (xMin, xMax, yRange) = chart.ComputeRanges();
        var pts = chart.MapSeriesPoints(chart.Series[1], plot, xMin, xMax, yRange.Min, yRange.Max);

        var hit = chart.HitTest(pts[2], bounds);
        Assert.NotNull(hit);
        Assert.Equal(1, hit!.SeriesIndex);
        Assert.Equal(2, hit.PointIndex);
        Assert.Equal(50, hit.Value);
        Assert.Equal("Mar", hit.Label);
        Assert.Contains("2026", hit.TooltipText);

        // Far outside plot area -> no hit
        Assert.Null(chart.HitTest(new Point(0, 0), bounds));
    }

    [Fact]
    public void BarChart_GroupedAndStacked_ComputeGeometryDisplayListAndHitTest()
    {
        var grouped = new BarChart
        {
            Title = "Sales",
            Width = 480,
            Height = 280,
            Mode = BarChartMode.Grouped,
            Categories = new[] { "Q1", "Q2", "Q3" },
            Series = new[]
            {
                new ChartSeries("North", new double[] { 20, 40, 30 }),
                new ChartSeries("South", new double[] { 10, 25, 45 }),
            },
        };

        var groupedList = grouped.RenderDisplayList();
        Assert.False(groupedList.IsEmpty);
        Assert.True(groupedList.CommandCount >= 6);

        var bounds = new Rect(0, 0, grouped.Width, grouped.Height);
        var plot = grouped.ComputePlotArea(bounds);
        var groupedBars = grouped.ComputeBars(plot, grouped.ComputeYRange());
        Assert.Equal(6, groupedBars.Count);

        var barCenter = new Point(
            groupedBars[3].Rect.X + groupedBars[3].Rect.Width * 0.5f,
            groupedBars[3].Rect.Y + groupedBars[3].Rect.Height * 0.5f);
        var hit = grouped.HitTest(barCenter, bounds);
        Assert.NotNull(hit);
        Assert.Equal(groupedBars[3].SeriesIndex, hit!.SeriesIndex);
        Assert.Equal(groupedBars[3].CategoryIndex, hit.PointIndex);
        Assert.Equal(groupedBars[3].Value, hit.Value);

        var stacked = new BarChart
        {
            Width = 480,
            Height = 280,
            Mode = BarChartMode.Stacked,
            Categories = new[] { "Q1", "Q2" },
            Series = new[]
            {
                new ChartSeries("North", new double[] { 20, 40 }),
                new ChartSeries("South", new double[] { 30, 50 }),
            },
        };

        var stackedRange = stacked.ComputeYRange();
        Assert.True(stackedRange.Max >= 90);
        var stackedBars = stacked.ComputeBars(stacked.ComputePlotArea(bounds), stackedRange);
        Assert.Equal(4, stackedBars.Count);
        // Stacked second series in Q1 sits directly above first series
        Assert.Equal(stackedBars[0].Rect.Top, stackedBars[1].Rect.Bottom, 1);

        var stackedList = stacked.RenderDisplayList();
        Assert.False(stackedList.IsEmpty);
    }

    [Fact]
    public void PieChart_PieAndDonut_ComputeSlicesDisplayListAndHitTest()
    {
        var pie = new PieChart
        {
            Title = "Market Share",
            Width = 360,
            Height = 300,
            InnerRadiusRatio = 0.55f,
            Slices = new[]
            {
                new PieSlice("Alpha", 50),
                new PieSlice("Beta", 30),
                new PieSlice("Gamma", 20),
            },
        };

        var list = pie.RenderDisplayList();
        Assert.False(list.IsEmpty);
        Assert.Equal(3, list.CommandCount);

        var bounds = new Rect(0, 0, pie.Width, pie.Height);
        var plot = pie.ComputePlotArea(bounds);
        var slices = pie.ComputeSlices(plot);
        Assert.Equal(3, slices.Count);
        Assert.Equal(0.5, slices[0].Fraction, 3);
        Assert.True(slices[0].InnerRadius > 0);

        // Center hole of donut should miss hit-test
        Assert.Null(pie.HitTest(slices[0].Center, bounds));

        // Midpoint of first slice (right side, since StartAngle = -90 deg and 50% sweeps to +90 deg)
        float rMid = (slices[0].InnerRadius + slices[0].OuterRadius) * 0.5f;
        var hitPoint = new Point(slices[0].Center.X + rMid, slices[0].Center.Y);
        var hit = pie.HitTest(hitPoint, bounds);
        Assert.NotNull(hit);
        Assert.Equal(0, hit!.PointIndex);
        Assert.Equal("Alpha", hit.Label);
        Assert.Equal(50, hit.Value);
    }

    [Theory]
    [InlineData("line")]
    [InlineData("bar")]
    [InlineData("pie")]
    public void HeadlessRenderPipeline_RendersChartsAndHandlesHover(string kind)
    {
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(640, 480), 1f);
        var root = new UIRoot { Pipeline = pipeline };

        ChartBase chart = kind switch
        {
            "line" => new LineChart
            {
                Title = "Line",
                Width = 400,
                Height = 240,
                Series = new[] { new ChartSeries("S1", new double[] { 10, 30, 20 }) },
            },
            "bar" => new BarChart
            {
                Title = "Bar",
                Width = 400,
                Height = 240,
                Categories = new[] { "A", "B", "C" },
                Series = new[] { new ChartSeries("S1", new double[] { 10, 30, 20 }) },
            },
            _ => new PieChart
            {
                Title = "Pie",
                Width = 320,
                Height = 240,
                Slices = new[] { new PieSlice("A", 60), new PieSlice("B", 40) },
            },
        };

        root.Mount(new ChartTestHost { Render = () => chart });
        for (int i = 0; i < 10; i++)
        {
            root.RunFrame();
            if (!root.NeedsFrame) break;
        }

        var parts = CollectElements(root.RootElement);
        Assert.Contains(parts, e => e.GetAttribute("part") == "title");
        Assert.Contains(parts, e => e.GetAttribute("part") == "legend");
        Assert.Contains(parts, e => e.GetAttribute("part") == "plot");
        int expectedPoints = kind == "pie" ? 2 : 3;
        Assert.Equal(expectedPoints, parts.Count(e => e.GetAttribute("part") == "data-point"));
    }

    [Fact]
    public void LineChart_LiveUiTree_ContainsVectorStrokeAndDataPointTargets()
    {
        var color = Color.FromRgb(220, 38, 38);
        var chart = new LineChart
        {
            Title = "Revenue",
            Width = 400,
            Height = 240,
            Series = new[]
            {
                new ChartSeries("Sales", new double[] { 10, 30, 20 }) { Color = color, ShowArea = true },
            },
        };

        var (root, pipeline) = Mount(chart);
        var elements = CollectElements(root.RootElement!);

        Assert.Contains(elements, e => e.GetAttribute("part") == "vector");
        Assert.Equal(3, elements.Count(e => e.GetAttribute("part") == "data-point"));
        Assert.True(CountSolidLineStrokes(pipeline.Frame, color) > 0, "line stroke path should reach the live frame DisplayList");
        Assert.True(CountSolidFillPaths(pipeline.Frame, color.WithAlpha(0.2f)) > 0, "area fill path should reach the live frame DisplayList");
    }

    [Fact]
    public void BarChart_LiveUiTree_ContainsVectorBarFills()
    {
        var color = Color.FromRgb(37, 99, 235);
        var chart = new BarChart
        {
            Title = "Revenue",
            Width = 400,
            Height = 240,
            CornerRadius = 0,
            Categories = new[] { "A", "B", "C" },
            Series = new[]
            {
                new ChartSeries("Sales", new double[] { 10, 30, 20 }) { Color = color },
            },
        };

        var (_, pipeline) = Mount(chart);

        Assert.True(CountSolidFillRects(pipeline.Frame, color) >= 3, "bar fills should reach the live frame DisplayList");
    }

    [Fact]
    public void PieChart_LiveUiTree_ContainsVectorSliceFills()
    {
        var first = Color.FromRgb(37, 99, 235);
        var second = Color.FromRgb(22, 163, 74);
        var chart = new PieChart
        {
            Title = "Share",
            Width = 320,
            Height = 240,
            Slices = new[]
            {
                new PieSlice("A", 60, first),
                new PieSlice("B", 40, second),
            },
        };

        var (_, pipeline) = Mount(chart);

        Assert.True(CountSolidFillPaths(pipeline.Frame, first) > 0, "first pie slice fill should reach the live frame DisplayList");
        Assert.True(CountSolidFillPaths(pipeline.Frame, second) > 0, "second pie slice fill should reach the live frame DisplayList");
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(5f, 0f)]
    [InlineData(5f, 0.62f)]
    public void PieChart_Hover_MovesTheSliceWithoutLeavingACopyBehind(float hoverOffset, float innerRadiusRatio)
    {
        var first = Color.FromRgb(34, 197, 94);
        var second = Color.FromRgb(156, 163, 175);
        var chart = new PieChart
        {
            Width = 320,
            Height = 240,
            HoverOffset = hoverOffset,
            InnerRadiusRatio = innerRadiusRatio,
            Slices = new[] { new PieSlice("Proxy", 60, first), new PieSlice("Direct", 40, second) },
        };
        var bounds = new Rect(0, 0, chart.Width, chart.Height);
        var slice = chart.ComputeSlices(chart.ComputePlotArea(bounds))[0];
        float mid = slice.StartRadians + slice.SweepRadians * 0.5f;
        Point At(float radius) => new(slice.Center.X + MathF.Cos(mid) * radius, slice.Center.Y + MathF.Sin(mid) * radius);
        var hovered = chart.HitTest(At((slice.InnerRadius + slice.OuterRadius) * 0.5f), bounds);
        Assert.Equal(0, hovered!.PointIndex);

        using var idle = RenderChart(chart, null);
        using var hover = RenderChart(chart, hovered);
        if (hoverOffset > 0)
        {
            // 扇区沿半径方向移开后，原位置靠近圆心的一段必须露出背景，而不是留着没移动的那一份。
            var vacated = At(slice.InnerRadius + 2f);
            Assert.Equal(first, PixelAt(idle, vacated));
            Assert.Equal(Color.White, PixelAt(hover, vacated));
        }
        // 移动后的扇区保持原色（不透明），并带白色描边；另一个扇区不受影响。
        Assert.Equal(first, PixelAt(hover, At((slice.InnerRadius + slice.OuterRadius) * 0.5f + hoverOffset)));
        Assert.Equal(1, CountStrokes(chart.RenderDisplayList(hovered: hovered)));
        Assert.Equal(1, CountSolidFillPaths(chart.RenderDisplayList(hovered: hovered), second));
    }

    [Fact]
    public void PieChart_LiveHover_RepaintsTheDataLayerAndRestoresItOnLeave()
    {
        var first = Color.FromRgb(34, 197, 94);
        var chart = new PieChart
        {
            Width = 320,
            Height = 240,
            HoverOffset = 5f,
            Slices = new[] { new PieSlice("Proxy", 60, first), new PieSlice("Direct", 40) },
        };
        var (root, pipeline) = Mount(chart);
        Assert.Equal(1, CountSolidFillPaths(pipeline.Frame, first));
        int strokes = CountStrokes(pipeline.Frame);
        CssVisibility RingVisibility() => CollectElements(root.RootElement).Single(e => e.GetAttribute("part") == "pie-ring").ComputedStyle!.Visibility;
        Assert.Equal(CssVisibility.Visible, RingVisibility());

        var plot = CollectElements(root.RootElement).Single(e => e.GetAttribute("part") == "plot").GetBoundingClientRect();
        var slice = chart.ComputeSlices(chart.ComputePlotArea(new Rect(0, 0, 320, 240)))[0];
        float mid = slice.StartRadians + slice.SweepRadians * 0.5f;
        MovePointer(root, new Point(plot.X + slice.Center.X + MathF.Cos(mid) * 40f, plot.Y + slice.Center.Y + MathF.Sin(mid) * 40f));
        Assert.Equal(1, CountSolidFillPaths(pipeline.Frame, first));
        Assert.Equal(strokes + 1, CountStrokes(pipeline.Frame));
        Assert.Equal(CssVisibility.Hidden, RingVisibility());

        MovePointer(root, new Point(plot.X + 1f, plot.Y + 1f));
        Assert.Equal(1, CountSolidFillPaths(pipeline.Frame, first));
        Assert.Equal(strokes, CountStrokes(pipeline.Frame));
        Assert.Equal(CssVisibility.Visible, RingVisibility());
    }

    [Theory]
    [InlineData(BarChartMode.Grouped, 0f)]
    [InlineData(BarChartMode.Grouped, 2f)]
    [InlineData(BarChartMode.Stacked, 0f)]
    [InlineData(BarChartMode.Stacked, 2f)]
    public void BarChart_ZeroValues_DrawNothingButKeepTheirDataPoints(BarChartMode mode, float cornerRadius)
    {
        var upper = Color.FromRgb(156, 163, 175);
        BarChart Chart(double empty) => new()
        {
            Width = 400,
            Height = 240,
            Mode = mode,
            CornerRadius = cornerRadius,
            Categories = new[] { "18:00", "22:00", "00:00" },
            Series = new[]
            {
                new ChartSeries("Proxy", new[] { empty, 15.0, 12.0 }, Color.FromRgb(34, 197, 94)),
                new ChartSeries("Direct", new[] { empty, empty, 1.5 }, upper),
            },
        };
        var chart = Chart(0.0);
        var bounds = new Rect(0, 0, chart.Width, chart.Height);
        var bars = chart.ComputeBars(chart.ComputePlotArea(bounds), chart.ComputeYRange());
        Assert.Equal(6, bars.Count);
        Assert.All(bars.Where(b => b.Value == 0), b => Assert.Equal(0f, b.Rect.Height));

        // 0 与缺失值（NaN）画出的像素相同，悬停 0 值也不画高亮框。
        using var zero = RenderChart(chart, null);
        using var missing = RenderChart(Chart(double.NaN), null);
        var bar = bars.First(b => b.Value == 0);
        using var highlighted = RenderChart(chart, new ChartHitTestResult(bar.SeriesIndex, bar.CategoryIndex, "", "", 0, default, bar.Color));
        for (int y = 0; y < zero.Height; y++)
        {
            Assert.True(zero.GetRow(y).SequenceEqual(missing.GetRow(y)), $"row {y}");
            Assert.True(zero.GetRow(y).SequenceEqual(highlighted.GetRow(y)), $"highlighted row {y}");
        }

        // 堆叠时 0 值不能抢走下层柱子顶边的命中；数据点仍可用键盘访问。
        var lower = bars.Single(b => b.SeriesIndex == 0 && b.CategoryIndex == 1);
        Assert.Equal(15.0, chart.HitTest(new Point(lower.Rect.X + 1f, lower.Rect.Top), bounds)!.Value);
        var (root, _) = Mount(chart);
        Assert.Equal(6, CollectElements(root.RootElement).Count(e => e.GetAttribute("part") == "data-point"));
        Assert.Equal(mode == BarChartMode.Stacked ? 3 : 6, CollectElements(root.RootElement).Count(e => e.GetAttribute("part") == "value-label"));
    }

    [Theory]
    [InlineData(BarChartMode.Grouped)]
    [InlineData(BarChartMode.Stacked)]
    public void BarChart_TinyValues_StayOnTheirSideOfTheBaseline(BarChartMode mode)
    {
        var chart = new BarChart
        {
            Width = 400,
            Height = 240,
            Mode = mode,
            YMin = -100,
            YMax = 100,
            Series = new[] { new ChartSeries("S", new[] { 0.001, -0.001, 50, -50 }) },
        };
        var plot = chart.ComputePlotArea(new Rect(0, 0, chart.Width, chart.Height));
        var range = chart.ComputeYRange();
        float baseline = ChartScale.MapY(0, range.Min, range.Max, plot);
        var bars = chart.ComputeBars(plot, range);

        Assert.Equal(1f, bars[0].Rect.Height, 3);
        Assert.Equal(1f, bars[1].Rect.Height, 3);
        Assert.Equal(baseline, bars[0].Rect.Bottom, 3);
        Assert.Equal(baseline, bars[1].Rect.Top, 3);
        Assert.Equal(baseline, bars[2].Rect.Bottom, 3);
        Assert.Equal(baseline, bars[3].Rect.Top, 3);
    }

    static Bitmap RenderChart(ChartBase chart, ChartHitTestResult? hovered)
    {
        var bitmap = new Bitmap(new PixelSize((int)chart.Width, (int)chart.Height), PixelFormat.Rgba8888);
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(bitmap.Size, 1);
        target.Render(chart.RenderDisplayList(hovered: hovered), new RenderOptions(Color.White));
        unsafe
        {
            target.ReadPixels(new PixelRect(0, 0, bitmap.Width, bitmap.Height),
                new Span<byte>((void*)bitmap.Address, bitmap.RowBytes * bitmap.Height), PixelFormat.Rgba8888);
        }
        return bitmap;
    }

    static Color PixelAt(Bitmap bitmap, Point point)
    {
        var pixel = bitmap.GetRow((int)point.Y).Slice((int)point.X * 4, 4);
        return Color.FromRgba(pixel[0], pixel[1], pixel[2], pixel[3]);
    }

    static int CountStrokes(DisplayList list, int depth = 0)
    {
        if (depth > 64) return 0;
        int count = 0;
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == DrawOp.StrokePath) count++;
            else if (reader.Op == DrawOp.DrawDisplayList)
                count += CountStrokes(reader.GetResource<DisplayList>(reader.Read<DrawDisplayListCmd>().DisplayListRef), depth + 1);
        }
        return count;
    }

    static void MovePointer(UIRoot root, Point position)
    {
        root.Input.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Move, PointerType.Mouse, 1, position,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero));
        RunSettled(root);
    }

    static void ClickPointer(UIRoot root, Point position)
    {
        root.Input.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Down, PointerType.Mouse, 1, position,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));
        root.Input.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Up, PointerType.Mouse, 1, position,
            PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        RunSettled(root);
    }

    [Fact]
    public void ResponsiveCharts_NarrowContainer_DataAndOverlaySurfacesMatchPlotHostWidth()
    {
        // Regression test for Issue #11: responsive charts with Width=420 inside a narrower container (300px)
        // must shrink DrawingSurface data & overlay layers to match plotHost so hover hit-testing aligns.
        var line = new LineChart
        {
            Title = "MAU",
            Width = 420,
            Height = 220,
            Responsive = true,
            XLabels = new[] { "Jan", "Feb", "Mar", "Apr", "May", "Jun" },
            Series = new[]
            {
                new ChartSeries("Mobile", new double[] { 9, 12, 15, 20, 24, 28 }),
            },
        };

        var wrapper = new Div { Style = "width:300px;", Children = { line } };
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(320, 400), 1f);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new ChartTestHost { Render = () => wrapper });
        for (int i = 0; i < 10; i++)
        {
            root.RunFrame();
            if (!root.NeedsFrame) break;
        }

        var elements = CollectElements(root.RootElement!);
        var plot = elements.First(e => e.GetAttribute("part") == "plot");
        var vector = elements.First(e => e.GetAttribute("part") == "vector");
        var overlay = elements.First(e => e.GetAttribute("part") == "overlay");

        var plotRect = plot.GetBoundingClientRect();
        var vectorRect = vector.GetBoundingClientRect();
        var overlayRect = overlay.GetBoundingClientRect();

        Assert.InRange(plotRect.Width, 295f, 305f);
        Assert.InRange(MathF.Abs(vectorRect.Width - plotRect.Width), 0f, 1f);
        Assert.InRange(MathF.Abs(overlayRect.Width - plotRect.Width), 0f, 1f);
        Assert.InRange(MathF.Abs(vectorRect.Height - plotRect.Height), 0f, 1f);

        // Hit-test the rightmost point ("Jun", value 28 near top-right of plot) using plotRect bounds
        var junHit = line.HitTest(new Point(plotRect.Width - 16f, 28f), new Rect(0, 0, plotRect.Width, plotRect.Height));
        Assert.NotNull(junHit);
        Assert.Equal("Jun", junHit!.Label);
        Assert.True(junHit.Anchor.X <= plotRect.Width, $"Jun anchor X ({junHit.Anchor.X}) must fit inside responsive width ({plotRect.Width})");
    }

    [Theory]
    [InlineData(480f, 620f)] // default Width: fill the parent
    [InlineData(420f, 420f)] // any other Width stays a cap
    [InlineData(900f, 620f)]
    public void ResponsiveCharts_FillTheParentUnlessWidthCapsThem(float width, float expected)
    {
        var chart = new LineChart { Width = width, Series = [new ChartSeries("S", [1, 2, 3])] };
        var adapter = new SampleVectorAdapter { Width = width };
        foreach (var (node, part) in new (Component, string)[] { (chart, "aw-chart"), (adapter, "aw-chart-adapter") })
        {
            var root = MountIn(new Div { Style = "width:620px;", Children = { node } });
            var element = CollectElements(root.RootElement).Single(e => e.Classes.Contains(part));
            Assert.Equal(expected, element.GetBoundingClientRect().Width, 1);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FitHeight_KeepsTitleAndLegendInsideHeight(bool responsive)
    {
        BarChart Chart(bool fitHeight) => new()
        {
            Title = "Traffic",
            Width = 400,
            Height = 220,
            Responsive = responsive,
            FitHeight = fitHeight,
            Categories = ["A", "B"],
            Series = [new ChartSeries("Proxy", [10, 20])],
        };
        Rect Part(UIRoot root, string part) => CollectElements(root.RootElement).First(e => e.GetAttribute("part") == part).GetBoundingClientRect();
        Rect Chrome(UIRoot root) => CollectElements(root.RootElement).Single(e => e.Classes.Contains("aw-chart")).GetBoundingClientRect();

        // 默认：Height 只是绘图区的高度，标题和图例另算。
        var (outside, _) = Mount(Chart(fitHeight: false));
        Assert.Equal(220f, Part(outside, "plot").Height, 1);
        Assert.True(Chrome(outside).Height > 240f);

        var chart = Chart(fitHeight: true);
        var (inside, _) = Mount(chart);
        var plot = Part(inside, "plot");
        Assert.Equal(220f, Chrome(inside).Height, 1);
        Assert.Equal(Chrome(inside).Bottom, plot.Bottom, 1);
        Assert.True(plot.Height is > 100f and < 200f, plot.ToString());
        Assert.Equal(plot, Part(inside, "vector"));
        Assert.Equal(plot, Part(inside, "overlay"));

        // 刻度与命中测试使用实际的绘图区高度。
        Assert.True(Part(inside, "x-tick").Bottom <= plot.Bottom + 1f);
        var bar = chart.ComputeBars(chart.ComputePlotArea(new Rect(0, 0, plot.Width, plot.Height)), chart.ComputeYRange())[1].Rect;
        MovePointer(inside, new Point(plot.X + bar.X + 2f, plot.Y + bar.Y + 2f));
        Assert.Contains(CollectElements(inside.RootElement), e => e.GetAttribute("part") == "tooltip");
    }

    [Fact]
    public void Custom_formatters_and_item_clicked_work_on_bar_and_pie_charts()
    {
        ChartHitTestResult? clickedBar = null;
        var barChart = new BarChart
        {
            Width = 400,
            Height = 220,
            Responsive = false,
            Padding = new ChartPadding(64f, 20f, 16f, 32f),
            Categories = ["A", "B"],
            Series = [new ChartSeries("Traffic", [10, 20])],
            YAxisLabelFormatter = v => $"{v:0} MiB",
            TooltipFormatter = hit => $"{hit.Label} => {hit.Value:0} MiB",
            ItemClicked = hit => clickedBar = hit,
        };

        var (barRoot, _) = Mount(barChart);
        var yTicks = CollectElements(barRoot.RootElement)
            .Where(e => e.GetAttribute("part") == "y-tick")
            .Select(e => e.TextContent)
            .ToList();
        Assert.NotEmpty(yTicks);
        Assert.All(yTicks, t => Assert.EndsWith(" MiB", t));

        var plot = CollectElements(barRoot.RootElement).First(e => e.GetAttribute("part") == "plot");
        var plotRect = plot.GetBoundingClientRect();
        var secondBar = barChart.ComputeBars(barChart.ComputePlotArea(new Rect(0, 0, plotRect.Width, plotRect.Height)), barChart.ComputeYRange())[1].Rect;
        var clickPt = new Point(plotRect.X + secondBar.X + secondBar.Width * 0.5f, plotRect.Y + secondBar.Y + secondBar.Height * 0.5f);

        MovePointer(barRoot, clickPt);
        var tooltip = CollectElements(barRoot.RootElement).First(e => e.GetAttribute("part") == "tooltip");
        Assert.Equal("B => 20 MiB", tooltip.TextContent);

        ClickPointer(barRoot, clickPt);

        Assert.NotNull(clickedBar);
        Assert.Equal("B", clickedBar!.Label);
        Assert.Equal(20d, clickedBar.Value);

        // PieChart 同样通过 ChartBase 支持 ItemClicked 与 TooltipFormatter
        ChartHitTestResult? clickedSlice = null;
        var pieChart = new PieChart
        {
            Width = 320,
            Height = 240,
            Responsive = false,
            Slices = [new PieSlice("HTTP", 70), new PieSlice("DNS", 30)],
            TooltipFormatter = hit => $"Slice:{hit.Label}",
            ItemClicked = hit => clickedSlice = hit,
        };
        var (pieRoot, _) = Mount(pieChart);
        var piePlot = CollectElements(pieRoot.RootElement).First(e => e.GetAttribute("part") == "plot");
        var pieRect = piePlot.GetBoundingClientRect();
        var slicePt = new Point(pieRect.X + pieRect.Width * 0.5f + 24f, pieRect.Y + pieRect.Height * 0.5f);
        ClickPointer(pieRoot, slicePt);

        Assert.NotNull(clickedSlice);
        Assert.Equal("HTTP", clickedSlice!.Label);
    }

    [Theory]
    [InlineData("bar")]
    [InlineData("line")]
    public void DenseXAxisLabels_AreThinnedToFitTheWidth(string kind)
    {
        string[] hours = Enumerable.Range(0, 24).Select(h => $"{h:00}:00").ToArray();
        string[] Labels(string[] labels, float width)
        {
            var series = new[] { new ChartSeries("S", labels.Select((_, i) => (double)i + 1).ToArray()) };
            ChartBase chart = kind == "bar"
                ? new BarChart { Width = width, Categories = labels, Series = series, ShowValueLabels = false }
                : new LineChart { Width = width, XLabels = labels, Series = series };
            var (root, _) = Mount(chart);
            var ticks = CollectElements(root.RootElement).Where(e => e.GetAttribute("part") == "x-tick")
                .OrderBy(e => e.GetBoundingClientRect().X).ToArray();
            // 测试引擎每个字符宽 1em，这里按 10px 字号的常见字宽（约 6px）检查间距。
            for (int i = 1; i < ticks.Length; i++)
                Assert.True(ticks[i].GetBoundingClientRect().X - ticks[i - 1].GetBoundingClientRect().X >= ticks[i - 1].TextContent.Length * 6f, "labels overlap");
            return ticks.Select(t => t.TextContent).ToArray();
        }

        // 放得下时全部保留；放不下时等间隔抽取，并保留第一个。
        Assert.Equal(["Q1", "Q2", "Q3"], Labels(["Q1", "Q2", "Q3"], 400));
        string[] thinned = Labels(hours, 400);
        Assert.InRange(thinned.Length, 4, 12);
        int step = Array.IndexOf(hours, thinned[1]);
        Assert.Equal(hours.Where((_, i) => i % step == 0), thinned);
        Assert.True(Labels(hours, 600).Length > thinned.Length);
        // 应用自己留空的标签不参与计算，手动抽稀的结果保持不变。
        Assert.Equal(["03:00", "11:00", "19:00"], Labels(hours.Select((h, i) => i % 8 == 3 ? h : "").ToArray(), 400));
    }

    static UIRoot MountIn(Node node)
    {
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(1000, 480), 1f);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new ChartTestHost { Render = () => node });
        RunSettled(root);
        return root;
    }

    [Fact]
    public void LineChart_KeyboardNavigation_FocusesPointsShowsTooltipAndEscapeClears()
    {
        var chart = new LineChart
        {
            Title = "Revenue",
            Width = 400,
            Height = 240,
            Series = new[]
            {
                new ChartSeries("Sales", new double[] { 10, 30, 20 }),
            },
        };

        var (root, _) = Mount(chart);
        var plot = CollectElements(root.RootElement!).Single(e => e.GetAttribute("part") == "plot");
        Assert.Equal(Role.List, plot.Role);
        Assert.Equal(0, plot.TabIndex);
        Assert.False(string.IsNullOrWhiteSpace(plot.AriaLabel));
        Assert.Contains("3 data points", plot.AriaLabel);
        Assert.True(plot.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard, PreventScroll = true }));
        RunSettled(root);
        plot = CollectElements(root.RootElement!).Single(e => e.GetAttribute("part") == "plot");
        Assert.Contains("outline:2px", plot.InlineStyle ?? "", StringComparison.Ordinal);

        Press(root, PhysicalKey.ArrowRight);
        var focused = root.FocusManager.FocusedElement;
        Assert.NotNull(focused);
        Assert.Equal("data-point", focused!.GetAttribute("part"));
        Assert.Equal("0", focused.GetAttribute("data-point-index"));
        Assert.Equal(-1, focused.TabIndex);
        Assert.Contains("Sales", focused.AriaLabel);
        var firstTooltip = CollectElements(root.RootElement!).Single(e => e.GetAttribute("part") == "tooltip");
        Assert.Equal("polite", firstTooltip.GetAttribute("aria-live"));
        var firstTooltipX = firstTooltip.GetBoundingClientRect().X;

        Press(root, PhysicalKey.ArrowRight);
        focused = root.FocusManager.FocusedElement;
        Assert.NotNull(focused);
        Assert.Equal("data-point", focused!.GetAttribute("part"));
        Assert.Equal("1", focused.GetAttribute("data-point-index"));
        var secondTooltip = CollectElements(root.RootElement!).Single(e => e.GetAttribute("part") == "tooltip");
        Assert.NotEqual(firstTooltipX, secondTooltip.GetBoundingClientRect().X);

        Press(root, PhysicalKey.ArrowLeft);
        focused = root.FocusManager.FocusedElement;
        Assert.NotNull(focused);
        Assert.Equal("0", focused!.GetAttribute("data-point-index"));

        Press(root, PhysicalKey.Escape);
        Assert.DoesNotContain(CollectElements(root.RootElement!), e => e.GetAttribute("part") == "tooltip");
        Assert.Equal("plot", root.FocusManager.FocusedElement?.GetAttribute("part"));
    }

    static (UIRoot Root, RenderPipeline Pipeline) Mount(ChartBase chart)
    {
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(640, 480), 1f);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new ChartTestHost { Render = () => chart });
        RunSettled(root);
        return (root, pipeline);
    }

    static void RunSettled(UIRoot root)
    {
        for (int i = 0; i < 20; i++)
        {
            root.RunFrame();
            if (!root.NeedsFrame) break;
        }
    }

    static void Press(UIRoot root, PhysicalKey key)
    {
        root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, key, KeyModifiers.None, false, 0, TimeSpan.Zero));
        root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Up, key, KeyModifiers.None, false, 0, TimeSpan.Zero));
        RunSettled(root);
    }

    static int CountSolidLineStrokes(DisplayList list, Color color, int depth = 0)
    {
        if (depth > 64) return 0;
        int count = 0;
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == DrawOp.DrawCurve)
            {
                var curve = reader.Read<DrawCurveCmd>();
                if ((curve.Parts & CurveFlags.Stroke) != 0 && curve.Line.IsSolid && curve.Line.Color == color) count++;
            }
            else if (reader.Op is DrawOp.StrokePath or DrawOp.DrawPolyline)
            {
                var paint = reader.Op == DrawOp.DrawPolyline ? reader.Read<DrawPolylineCmd>().Paint : reader.Read<StrokePathCmd>().Paint;
                if (paint.IsSolid && paint.Color.Equals(color)) count++;
            }
            else if (reader.Op == DrawOp.DrawDisplayList)
            {
                count += CountSolidLineStrokes(
                    reader.GetResource<DisplayList>(reader.Read<DrawDisplayListCmd>().DisplayListRef), color, depth + 1);
            }
        }
        return count;
    }

    static int CountSolidFillRects(DisplayList list, Color color, int depth = 0)
    {
        if (depth > 64) return 0;
        int count = 0;
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == DrawOp.FillRects)
            {
                var paint = reader.Read<FillBatchCmd>().Paint;
                if (paint.IsSolid && paint.Color.Equals(color)) count += reader.GetRects().Length;
            }
            else if (reader.Op == DrawOp.FillRect)
            {
                var command = reader.Read<FillRectCmd>();
                if (command.Paint.IsSolid && command.Paint.Color.Equals(color)) count++;
            }
            else if (reader.Op == DrawOp.DrawDisplayList)
            {
                count += CountSolidFillRects(
                    reader.GetResource<DisplayList>(reader.Read<DrawDisplayListCmd>().DisplayListRef), color, depth + 1);
            }
        }
        return count;
    }

    static int CountSolidFillPaths(DisplayList list, Color color, int depth = 0)
    {
        if (depth > 64) return 0;
        int count = 0;
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == DrawOp.DrawCurve)
            {
                var curve = reader.Read<DrawCurveCmd>();
                if ((curve.Parts & CurveFlags.Fill) != 0 && curve.Fill.IsSolid && curve.Fill.Color == color) count++;
            }
            else if (reader.Op == DrawOp.FillPath)
            {
                var command = reader.Read<FillPathCmd>();
                if (command.Paint.IsSolid && command.Paint.Color.Equals(color)) count++;
            }
            else if (reader.Op == DrawOp.DrawDisplayList)
            {
                count += CountSolidFillPaths(
                    reader.GetResource<DisplayList>(reader.Read<DrawDisplayListCmd>().DisplayListRef), color, depth + 1);
            }
        }
        return count;
    }

    static List<Element> CollectElements(Element root)
    {
        var result = new List<Element>();
        var stack = new Stack<Element>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            result.Add(e);
            for (int i = e.Children.Count - 1; i >= 0; i--)
                stack.Push(e.Children[i]);
        }
        return result;
    }
}
