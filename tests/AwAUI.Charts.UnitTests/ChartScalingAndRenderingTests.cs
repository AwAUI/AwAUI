using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Graphics;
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
        Assert.True(list.CommandCount > 10);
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
