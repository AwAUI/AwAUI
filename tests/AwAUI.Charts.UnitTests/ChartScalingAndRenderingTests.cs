using System;
using System.Collections.Generic;
using System.Linq;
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
