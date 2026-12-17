using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;

namespace AwAUI.Charts.UnitTests;

public sealed partial class Tier3ChartEcosystemTests
{
    sealed partial class HostComponent : Component
    {
        public Func<Node>? Render { get; set; }
        protected override Node Build() => Render?.Invoke() ?? new Div();
    }

    sealed partial class DemoVectorAdapter : VectorChartAdapter
    {
        public Color StrokeColor { get; set; } = Color.FromRgb(14, 165, 233);
        public int CustomRenderCalls { get; private set; }
        public List<ChartInteractionKind> Interactions { get; } = new();

        protected override void RenderVectorChart(DrawingSurfacePaintContext context)
        {
            CustomRenderCalls++;
            var box = context.ContentBox;
            context.DrawingContext.DrawLine(
                new Point(box.Left + 8, box.Bottom - 8),
                new Point(box.Right - 8, box.Top + 8),
                StrokeColor,
                new Stroke(2f));
        }

        protected override ChartHitTestResult? HitTestData(Point localPoint, Size logicalSize)
        {
            if (localPoint.X < 0 || localPoint.X > logicalSize.Width || localPoint.Y < 0 || localPoint.Y > logicalSize.Height)
                return null;
            double x = Math.Round(localPoint.X / Math.Max(1f, logicalSize.Width) * 100.0);
            return new ChartHitTestResult(0, (int)x, "VectorEngine", $"X={x}", x * 2.0, localPoint, StrokeColor, x);
        }

        protected override void OnInteraction(ChartPointerInteraction interaction)
        {
            Interactions.Add(interaction.Kind);
            base.OnInteraction(interaction);
        }
    }

    sealed partial class DemoRasterAdapter : RasterChartAdapter
    {
        public int PixelRenderCalls { get; private set; }
        public byte FillRed { get; set; } = 32;

        protected override bool RenderToPixels(Span<byte> rgbaBuffer, int pixelWidth, int pixelHeight, float scale)
        {
            PixelRenderCalls++;
            for (int i = 0; i < rgbaBuffer.Length; i += 4)
            {
                rgbaBuffer[i] = FillRed;
                rgbaBuffer[i + 1] = 128;
                rgbaBuffer[i + 2] = 220;
                rgbaBuffer[i + 3] = 255;
            }
            return true;
        }

        protected override ChartHitTestResult? HitTestData(Point localPoint, Size logicalSize) =>
            new(0, 0, "RasterEngine", "Peak", 42.0, localPoint, Color.FromRgb(239, 68, 68), 42.0);
    }

    // ------------------------------------------------------------ Axis scales

    [Fact]
    public void AxisScales_Linear_Log_Category_DateTime_RoundtripAndGenerateTicks()
    {
        var linear = new LinearChartAxisScale(0, 100, 50f, 250f);
        Assert.Equal(150f, linear.DataToPixel(50), 3);
        Assert.Equal(50.0, linear.PixelToData(150f), 3);
        Assert.True(linear.GenerateTicks(5).Count >= 3);

        var log = new LogChartAxisScale(1, 1000, 0f, 300f);
        Assert.Equal(100f, log.DataToPixel(10), 2);
        Assert.Equal(200f, log.DataToPixel(100), 2);
        Assert.Equal(100.0, log.PixelToData(200f), 2);
        Assert.True(log.GenerateTicks(4).Count >= 2);

        var cat = new CategoryChartAxisScale(["Q1", "Q2", "Q3", "Q4"], 0f, 400f);
        Assert.Equal(100f, cat.BandWidth, 2);
        Assert.Equal(150f, cat.DataToPixel(1), 2);
        Assert.Equal(2.0, cat.PixelToData(250f), 2);
        Assert.Equal(4, cat.GenerateTicks(10).Count);

        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddHours(6);
        var dt = new DateTimeChartAxisScale(t0, t1, 0f, 600f);
        double mid = DateTimeChartAxisScale.ToUnixSeconds(t0.AddHours(3));
        Assert.Equal(300f, dt.DataToPixel(mid), 2);
        Assert.Equal(mid, dt.PixelToData(300f), 2);
        Assert.True(dt.GenerateTicks(6).Count >= 3);
    }

    // ------------------------------------------------------------ Decimator & spatial index

    [Fact]
    public void SeriesDecimator_MinMax_PreservesExactSpikesOn100kPoints_And_LttbReducesToThreshold()
    {
        const int n = 100_000;
        var points = new List<ChartPoint>(n);
        for (int i = 0; i < n; i++)
        {
            double y = Math.Sin(i * 0.01) * 10.0;
            if (i == 42_345) y = 999.0;   // sharp positive spike
            if (i == 77_777) y = -888.0;  // sharp negative trough
            points.Add(new ChartPoint(i, y));
        }

        var minMaxOut = new List<ChartPoint>();
        SeriesDecimator.DecimateMinMax(points, pixelBuckets: 400, minMaxOut);
        Assert.InRange(minMaxOut.Count, 400, 800);
        Assert.Contains(minMaxOut, p => p.Y == 999.0);
        Assert.Contains(minMaxOut, p => p.Y == -888.0);
        for (int i = 1; i < minMaxOut.Count; i++)
            Assert.True(minMaxOut[i].X >= minMaxOut[i - 1].X, "MinMax output must stay chronologically ordered");

        var lttbOut = new List<ChartPoint>();
        SeriesDecimator.DecimateLttb(points, threshold: 250, lttbOut);
        Assert.Equal(250, lttbOut.Count);
        Assert.Equal(points[0], lttbOut[0]);
        Assert.Equal(points[n - 1], lttbOut[lttbOut.Count - 1]);

        SeriesDecimator.SliceSortedRange(points, 10_000, 20_000, out int start, out int count);
        Assert.Equal(9_999, start);
        Assert.Equal(10_003, count);
    }

    [Fact]
    public void ChartSpatialIndex_FindsNearestPointAndBinarySearchWorks()
    {
        var index = new ChartSpatialIndex(20f);
        var sorted = new List<ChartPoint>(2000);
        for (int i = 0; i < 2000; i++)
        {
            index.Add(0, i, new Point(i * 0.5f, (i % 50) * 4f));
            sorted.Add(new ChartPoint(i * 2.0, i));
        }

        Assert.True(index.TryFindNearest(new Point(250.1f, 0.2f), 5f, out var hit));
        Assert.Equal(500, hit.PointIndex);
        Assert.False(index.TryFindNearest(new Point(-100f, -100f), 5f, out _));

        Assert.Equal(500, ChartSpatialIndex.FindNearestSortedX(sorted, 1000.3));
    }

    // ------------------------------------------------------------ Dual-layer zero-re-record & Portal tooltip

    [Fact]
    public void LineChart_DualLayer_HoverDoesNotRerecordDataLayer()
    {
        var chart = new LineChart
        {
            Title = "Telemetry",
            Width = 400,
            Height = 240,
            Responsive = false,
            ShowCrosshair = true,
            Series =
            [
                new ChartSeries("CPU", [10, 40, 25, 80, 60]),
            ],
        };

        var (root, _) = Mount(chart);
        int initialDataRenders = chart.DataRenderCount;
        int initialOverlayRenders = chart.OverlayRenderCount;
        Assert.True(initialDataRenders >= 1);
        Assert.True(initialOverlayRenders >= 1);

        var plot = CollectElements(root.RootElement!).Single(e => e.GetAttribute("part") == "plot");
        var rect = plot.GetBoundingClientRect();

        // Sweep pointer across multiple data points
        for (int i = 0; i < 5; i++)
        {
            float px = rect.X + 44f + i * 75f;
            float py = rect.Y + 110f;
            root.Input.DispatchPointer(new RawPointerEvent(
                RawPointerEventType.Move, PointerType.Mouse, 1, new Point(px, py),
                PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(i * 16)));
            RunSettled(root);
        }

        Assert.Equal(initialDataRenders, chart.DataRenderCount);
        Assert.True(chart.OverlayRenderCount > initialOverlayRenders);
    }

    [Fact]
    public void LineChart_PortalTooltip_RendersIntoOverlayPortal()
    {
        var chart = new LineChart
        {
            Title = "PortalTip",
            Width = 360,
            Height = 200,
            Responsive = false,
            UsePortalTooltip = true,
            Series = [new ChartSeries("S1", [10, 50, 30])],
        };

        var (root, _) = Mount(chart);
        var plot = CollectElements(root.RootElement!).Single(e => e.GetAttribute("part") == "plot");
        Assert.True(plot.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard, PreventScroll = true }));
        RunSettled(root);

        root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.ArrowRight, KeyModifiers.None, false, 0, TimeSpan.Zero));
        root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Up, PhysicalKey.ArrowRight, KeyModifiers.None, false, 0, TimeSpan.Zero));
        RunSettled(root);

        // Portal tooltip lives in UIRoot's portal layer rather than clipped inside the plot element
        Assert.DoesNotContain(CollectElements(plot), e => e.GetAttribute("part") == "tooltip");
        Assert.Contains(CollectElements(root.RootElement!), e => e.GetAttribute("part") == "tooltip");
    }

    // ------------------------------------------------------------ Viewport & SyncGroup

    [Fact]
    public void ChartViewportController_ZoomPanClampAndReset()
    {
        var vp = new ChartViewportController
        {
            FullXBounds = new ChartRange(0, 100),
            EnableXZoom = true,
            EnablePan = true,
        };

        vp.ZoomAt(normalizedX: 0.5, normalizedY: 0.5, factorX: 0.5);
        Assert.NotNull(vp.XRange.Value);
        Assert.Equal(25.0, vp.XRange.Value!.Value.Min, 3);
        Assert.Equal(75.0, vp.XRange.Value!.Value.Max, 3);

        // Pan right by 50% of visible span (25 units) -> [50, 100], clamped cleanly
        vp.PanByNormalized(0.5);
        Assert.Equal(50.0, vp.XRange.Value!.Value.Min, 3);
        Assert.Equal(100.0, vp.XRange.Value!.Value.Max, 3);

        // Pan further right clamps to FullXBounds
        vp.PanByNormalized(0.5);
        Assert.Equal(50.0, vp.XRange.Value!.Value.Min, 3);
        Assert.Equal(100.0, vp.XRange.Value!.Value.Max, 3);

        vp.Reset();
        Assert.Null(vp.XRange.Value);
    }

    // ------------------------------------------------------------ Adapters (Path 3A Vector & Path 3B Raster)

    [Fact]
    public void VectorChartAdapter_RendersVectorAndHandlesWheelZoomWithoutRerecordingOnHover()
    {
        var vp = new ChartViewportController { FullXBounds = new ChartRange(0, 100), EnableXZoom = true };
        var adapter = new DemoVectorAdapter
        {
            Title = "OxyPlot-Style Vector Bridge",
            Width = 400,
            Height = 220,
            Responsive = false,
            Viewport = vp,
        };

        var (root, pipeline) = Mount(adapter);
        Assert.Equal(1, adapter.CustomRenderCalls);
        Assert.True(HasDrawOp(pipeline.Frame, DrawOp.DrawLine));

        var plot = CollectElements(root.RootElement!).Single(e => e.GetAttribute("part") == "plot");
        var rect = plot.GetBoundingClientRect();

        // Hover updates overlay only — underlying vector chart is NOT re-recorded
        root.Input.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Move, PointerType.Mouse, 1,
            new Point(rect.X + 120f, rect.Y + 80f),
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(16)));
        RunSettled(root);

        Assert.Equal(1, adapter.CustomRenderCalls);
        Assert.True(adapter.OverlayRenderCount >= 2);
        Assert.Contains(ChartInteractionKind.Hover, adapter.Interactions);

        // Wheel scroll-up (+120) zooms in, updates Viewport and invalidates data layer
        root.Input.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Wheel, PointerType.Mouse, 1,
            new Point(rect.X + 200f, rect.Y + 100f),
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(32),
            wheelDeltaX: 0f, wheelDeltaY: 120f, preciseWheel: true));
        RunSettled(root);

        Assert.NotNull(vp.XRange.Value);
        Assert.True(adapter.CustomRenderCalls >= 2);
    }

    [Fact]
    public void RasterChartAdapter_ReusesBitmapAcrossRepaintsAndDisposesOnUnmount()
    {
        var adapter = new DemoRasterAdapter
        {
            Title = "ScottPlot-Style Raster Bridge",
            Width = 300,
            Height = 160,
            Responsive = false,
        };

        var (root, pipeline) = Mount(adapter);
        Assert.Equal(1, adapter.BitmapAllocationCount);
        Assert.Equal(1, adapter.PixelRenderCalls);
        Assert.True(HasDrawOp(pipeline.Frame, DrawOp.DrawImage));

        // Imperative invalidation at same size reuses existing Bitmap (no new allocation)
        adapter.FillRed = 200;
        adapter.InvalidateChart();
        RunSettled(root);

        Assert.Equal(1, adapter.BitmapAllocationCount);
        Assert.Equal(2, adapter.PixelRenderCalls);

        // Hover updates overlay only without re-rendering pixels
        var plot = CollectElements(root.RootElement!).Single(e => e.GetAttribute("part") == "plot");
        var rect = plot.GetBoundingClientRect();
        root.Input.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Move, PointerType.Mouse, 1,
            new Point(rect.X + 100f, rect.Y + 60f),
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(16)));
        RunSettled(root);

        Assert.Equal(2, adapter.PixelRenderCalls);
        Assert.True(adapter.OverlayRenderCount >= 2);

        // Unmount disposes Bitmap cleanly without throwing
        root.Unmount();
    }

    // ------------------------------------------------------------ New native charts

    [Fact]
    public void Scatter_Candlestick_And_StreamingLineCharts_RenderAndHitTest()
    {
        // ScatterChart
        var scatter = new ScatterChart
        {
            Width = 400,
            Height = 240,
            Series =
            [
                new ScatterSeries("Cluster A", [new ScatterPoint(10, 20, 6f, "P1"), new ScatterPoint(50, 80, 8f, "P2")]),
            ],
        };
        var scatterDl = scatter.RenderDisplayList();
        Assert.True(HasDrawOp(scatterDl, DrawOp.FillEllipse));
        var sArea = scatter.ComputePlotArea(new Rect(0, 0, 400, 240));
        var (sxRange, syRange) = scatter.ComputeRanges();
        var p2Pos = new Point(
            ChartScale.MapX(50, sxRange.Min, sxRange.Max, sArea),
            ChartScale.MapY(80, syRange.Min, syRange.Max, sArea));
        var sHit = scatter.HitTest(p2Pos);
        Assert.NotNull(sHit);
        Assert.Equal("P2", sHit!.Label);

        // CandlestickChart + SyncGroup
        var sync = new ChartSyncGroup();
        var candle = new CandlestickChart
        {
            Width = 400,
            Height = 240,
            SyncGroup = sync,
            Candles =
            [
                new OhlcCandle(1, 100, 112, 95, 108, "D1"),
                new OhlcCandle(2, 108, 115, 102, 104, "D2"),
                new OhlcCandle(3, 104, 120, 103, 118, "D3"),
            ],
        };
        var candleDl = candle.RenderDisplayList();
        Assert.True(HasDrawOp(candleDl, DrawOp.FillRect));
        Assert.True(HasDrawOp(candleDl, DrawOp.DrawLine));
        var cHit = candle.HitTest(new Point(220, 120));
        Assert.NotNull(cHit);
        Assert.Equal("D2", cHit!.Label);

        // StreamingLineChart + RingBufferSeries wraparound
        var ring = new RingBufferSeries("Sensor", capacity: 64, Color.FromRgb(16, 185, 129));
        for (int i = 0; i < 200; i++)
            ring.Add(i, Math.Sin(i * 0.2) * 50.0);
        Assert.Equal(64, ring.Count);
        Assert.Equal(136.0, ring[0].X);
        Assert.Equal(199.0, ring[63].X);

        var streamChart = new StreamingLineChart
        {
            Width = 400,
            Height = 200,
            YMin = -60,
            YMax = 60,
            Series = [ring],
        };
        var streamDl = streamChart.RenderDisplayList();
        Assert.True(HasDrawOp(streamDl, DrawOp.DrawPolyline));
        var stArea = streamChart.ComputePlotArea(new Rect(0, 0, 400, 200));
        var samplePt = ring[32];
        var stYRange = ChartScale.ComputeNiceRange(-60, 60, streamChart.YTickCount);
        var mappedSample = new Point(
            ChartScale.MapX(samplePt.X, ring[0].X, ring[ring.Count - 1].X, stArea),
            ChartScale.MapY(samplePt.Y, stYRange.Min, stYRange.Max, stArea));
        Assert.NotNull(streamChart.HitTest(mappedSample));
    }

    [Fact]
    public void LineChart_100kPoints_CapsKeyboardTargetsAndFindsExactPointViaBinarySearch()
    {
        var pts = new List<ChartPoint>(100_000);
        for (int i = 0; i < 100_000; i++)
            pts.Add(new ChartPoint(i, (i % 100) * 1.0));

        var chart = new LineChart
        {
            Width = 600,
            Height = 240,
            Responsive = false,
            MaxRenderPoints = 800,
            MaxKeyboardDataPoints = 128,
            Series = [new ChartSeries("Big", pts)],
        };

        var (root, _) = Mount(chart);
        int domTargets = CollectElements(root.RootElement!).Count(e => e.GetAttribute("part") == "data-point");
        Assert.InRange(domTargets, 1, 128);

        var area = chart.ComputePlotArea(new Rect(0, 0, 600, 240));
        var (xMin, xMax, yRange) = chart.ComputeRanges();
        var probe = new Point(
            ChartScale.MapX(50_050, xMin, xMax, area),
            ChartScale.MapY(50.0, yRange.Min, yRange.Max, area));
        var hit = chart.HitTest(probe, new Rect(0, 0, 600, 240));
        Assert.NotNull(hit);
        Assert.Equal(50_050, hit!.PointIndex);
    }

    // ------------------------------------------------------------ Helpers

    static (UIRoot Root, RenderPipeline Pipeline) Mount(Node node)
    {
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(640, 480), 1f);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new HostComponent { Render = () => node });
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

    static bool HasDrawOp(DisplayList list, DrawOp target, int depth = 0)
    {
        if (depth > 64) return false;
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == target) return true;
            if (reader.Op == DrawOp.DrawDisplayList)
            {
                var nested = reader.GetResource<DisplayList>(reader.Read<DrawDisplayListCmd>().DisplayListRef);
                if (HasDrawOp(nested, target, depth + 1)) return true;
            }
        }
        return false;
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
