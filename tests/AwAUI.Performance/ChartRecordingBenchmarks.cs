using AwAUI.Charts;
using AwAUI.Graphics;
using AwAUI.Render;
using BenchmarkDotNet.Attributes;

namespace AwAUI.Performance;

/// <summary>Component recording with a reusable frame slot. Both the baseline and candidate use the same public chart API.</summary>
public class ChartRecordingBenchmarks
{
    static readonly Rect Bounds = new(0, 0, 1200, 480);
    readonly DrawingContext _dc = new();
    DrawingContext.FrameBuffer _slot;
    readonly RingBufferSeries _ring = new("Sensor", 4096);
    readonly ChartPoint[] _data = new ChartPoint[1024];
    readonly ScatterPoint[] _moving = new ScatterPoint[16384];
    readonly ScatterChart _liveScatter = new();
    readonly BarChart _liveBars = new() { CornerRadius = 0, YMin = 0, YMax = 50 };
    readonly BarChart _liveRounded = new() { CornerRadius = 2, YMin = 0, YMax = 50 };
    readonly ScatterChart _scatter = new();
    readonly ScatterChart _alternating = new();
    readonly LineChart _line = new();
    readonly LineChart _markers = new();
    readonly LineChart _area = new() { Smooth = true };
    readonly LineChart _animatedArea = new() { Smooth = true, YMin = 0, YMax = 50 };
    readonly ChartPoint[] _liveWideData = new ChartPoint[128];
    readonly BarChart _liveWide = new() { CornerRadius = 2, YMin = 0, YMax = 50 };
    readonly BarChart _sparseBars = new() { CornerRadius = 2 };
    readonly BarChart _wideBars = new() { CornerRadius = 2 };
    readonly StreamingLineChart _stream = new();
    readonly BarChart _bars = new() { CornerRadius = 0 };
    readonly BarChart _rounded = new();
    readonly BarChart _changingStack = new() { CornerRadius = 0, Mode = BarChartMode.Stacked, YMin = 0, YMax = 100 };
    readonly BarChart _stacked = new() { CornerRadius = 0, Mode = BarChartMode.Stacked };
    int _tick;

    [GlobalSetup]
    public void Setup()
    {
        var blue = Color.FromRgb(32, 88, 140);
        var same = new ScatterPoint[4096];
        var mixed = new ScatterPoint[same.Length];
        for (int i = 0; i < same.Length; i++)
        {
            same[i] = new ScatterPoint(i % 256, i * 13 % 47, 2.5f);
            mixed[i] = new ScatterPoint(i % 256, i * 13 % 47, 2.5f, color: i % 2 == 1 ? Color.Black : null);
        }
        _scatter.Series = [new ScatterSeries("S", same, blue)];
        _alternating.Series = [new ScatterSeries("S", mixed, blue)];
        for (int i = 0; i < _data.Length; i++) _data[i] = new ChartPoint(i, Value(i));
        var plain = new ChartSeries("L", _data, blue) { ShowMarkers = false };
        _liveScatter.Series = [new ScatterSeries("moving", _moving, blue)];
        _liveBars.Series = _liveRounded.Series = [plain];
        _line.Series = [plain];
        _markers.Series = [new ChartSeries("L", _data, blue)];
        _area.Series = [new ChartSeries("L", _data, blue) { ShowMarkers = false, ShowArea = true }];
        _animatedArea.Series = [new ChartSeries("Wave", _data, blue) { ShowMarkers = false, ShowArea = true }];
        _liveWide.Series = [new ChartSeries("Live bars", _liveWideData, blue.WithAlpha(.7f))];
        _sparseBars.Series = [new ChartSeries("Bars", _data[..48], blue.WithAlpha(.7f))];
        _wideBars.Series = [new ChartSeries("Bars", _data[..128], blue.WithAlpha(.7f))];
        _bars.Series = [plain];
        _rounded.Series = [plain];
        _stacked.Series = [plain, new ChartSeries("L2", _data, Color.Black)];
        _changingStack.Series = [plain, new ChartSeries("Fixed", _data[..], Color.Black)];
        _stream.Series = [_ring];
        _ring.Color = blue;
        for (int i = 0; i < 4200; i++) _ring.Add(i, Value(i % _data.Length));
    }

    static double Value(int i) => Math.Sin(i * 0.03) * 20 + 24;

    DisplayList Record(ChartBase chart)
    {
        _dc.ResetForFrame(ref _slot);
        chart.Render(_dc, Bounds);
        return _dc.FinishReusing(ref _slot);
    }

    DisplayList MoveScatter(bool mixed)
    {
        int offset = ++_tick;
        for (int i = 0; i < _moving.Length; i++)
            _moving[i] = new ScatterPoint(i % 512, (i * 13 + offset) % 127, 2.5f,
                color: mixed && i % 2 == 1 ? Color.Black : null);
        return Record(_liveScatter);
    }

    [Benchmark] public DisplayList AnimatedScatter() => MoveScatter(false);
    [Benchmark] public DisplayList AnimatedMixedScatter() => MoveScatter(true);
    [Benchmark] public DisplayList AnimatedBars() => RecordWave(_liveBars);
    [Benchmark] public DisplayList AnimatedRoundedBars() => RecordWave(_liveRounded);
    [Benchmark] public DisplayList Scatter() => Record(_scatter);
    [Benchmark] public DisplayList AlternatingScatter() => Record(_alternating);
    [Benchmark] public DisplayList Bars() => Record(_bars);
    [Benchmark] public DisplayList RoundedBars() => Record(_rounded);
    [Benchmark]
    public DisplayList AnimatedTranslucentBars()
    {
        double phase = ++_tick * .04;
        for (int i = 0; i < _liveWideData.Length; i++)
            _liveWideData[i] = new ChartPoint(i, 24 + Math.Sin(i * .03 + phase) * 20);
        return Record(_liveWide);
    }

    [Benchmark] public DisplayList SparseTranslucentBars() => Record(_sparseBars);
    [Benchmark] public DisplayList TranslucentBars() => Record(_wideBars);
    [Benchmark] public DisplayList StaticRing() => Record(_stream);

    [Benchmark]
    public DisplayList EditedStack()
    {
        int i = ++_tick % 900 + 30;
        _data[i] = new ChartPoint(i, Value(_tick + i));
        return Record(_changingStack);
    }

    [Benchmark]
    public DisplayList AnimatedStack() => RecordWave(_changingStack);

    [Benchmark] public DisplayList StackedBars() => Record(_stacked);
    [Benchmark] public DisplayList StraightLine() => Record(_line);
    [Benchmark] public DisplayList CachedMarkers() => Record(_markers);
    [Benchmark] public DisplayList CachedArea() => Record(_area);

    [Benchmark]
    public DisplayList UpdatedMarkers()
    {
        _data[300] = new ChartPoint(300, Value(++_tick));
        return Record(_markers);
    }

    [Benchmark]
    public DisplayList NeighborhoodArea()
    {
        double phase = ++_tick * .12;
        for (int i = 294; i < 306; i++) _data[i] = new ChartPoint(i, 24 + Math.Sin(i * .03 + phase) * 3);
        return Record(_animatedArea);
    }

    [Benchmark]
    public DisplayList MovingEditArea()
    {
        int i = ++_tick % 900 + 30;
        double amplitude = ((_tick - 1) / 900 & 1) == 0 ? 18 : 20;
        _data[i] = new ChartPoint(i, 24 + Math.Sin(i * .03) * amplitude);
        return Record(_animatedArea);
    }

    [Benchmark]
    public DisplayList AnimatedArea() => RecordWave(_animatedArea);

    DisplayList RecordWave(ChartBase chart)
    {
        double phase = ++_tick * .04;
        for (int i = 0; i < _data.Length; i++) _data[i] = new ChartPoint(i, 24 + Math.Sin(i * .03 + phase) * 20);
        return Record(chart);
    }

    [Benchmark]
    public DisplayList UpdatedArea()
    {
        _data[300] = new ChartPoint(300, Value(++_tick));
        return Record(_area);
    }

    [Benchmark]
    public DisplayList Streaming()
    {
        _ring.Add(4200 + _tick, Value(++_tick));
        return Record(_stream);
    }

    [GlobalCleanup]
    public void Cleanup() => _dc.Dispose();
}

/// <summary>Record a chart and software-render it into a reused 1200 x 480 bitmap each iteration.</summary>
public class ChartFrameBenchmarks
{
    readonly ChartRecordingBenchmarks _charts = new();
    readonly SoftwareRenderBackend _backend = new();
    [Params(1, 0)] public int RasterThreads { get; set; }
    BitmapRenderTarget _target = null!;

    [GlobalSetup]
    public void Setup()
    {
        _charts.Setup();
        _backend.RasterThreads = RasterThreads;
        _target = (BitmapRenderTarget)_backend.CreateOffscreenTarget(new PixelSize(1200, 480), 1);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _target.Dispose();
        _backend.Dispose();
        _charts.Cleanup();
    }

    void Render(DisplayList list) => _target.Render(list, new RenderOptions(Color.White));

    internal byte[] ReadPixels() => _target.Bitmap.ToRgbaUnpremultiplied();

    [Benchmark] public void StraightLine() => Render(_charts.StraightLine());
    [Benchmark] public void SparseTranslucentBars() => Render(_charts.SparseTranslucentBars());
    [Benchmark] public void StaticRing() => Render(_charts.StaticRing());
    [Benchmark] public void Streaming() => Render(_charts.Streaming());
    [Benchmark] public void StackedBars() => Render(_charts.StackedBars());
    [Benchmark] public void EditedStack() => Render(_charts.EditedStack());
    [Benchmark] public void AnimatedStack() => Render(_charts.AnimatedStack());
    [Benchmark] public void AnimatedScatter() => Render(_charts.AnimatedScatter());
    [Benchmark] public void AnimatedMixedScatter() => Render(_charts.AnimatedMixedScatter());
    [Benchmark] public void AnimatedBars() => Render(_charts.AnimatedBars());
    [Benchmark] public void AnimatedRoundedBars() => Render(_charts.AnimatedRoundedBars());
    [Benchmark] public void Scatter() => Render(_charts.Scatter());
    [Benchmark] public void AlternatingScatter() => Render(_charts.AlternatingScatter());
    [Benchmark] public void Bars() => Render(_charts.Bars());
    [Benchmark] public void RoundedBars() => Render(_charts.RoundedBars());
    [Benchmark] public void CachedMarkers() => Render(_charts.CachedMarkers());
    [Benchmark] public void UpdatedMarkers() => Render(_charts.UpdatedMarkers());
    [Benchmark] public void UpdatedArea() => Render(_charts.UpdatedArea());
    [Benchmark] public void AnimatedArea() => Render(_charts.AnimatedArea());
    [Benchmark] public void NeighborhoodArea() => Render(_charts.NeighborhoodArea());
    [Benchmark] public void MovingEditArea() => Render(_charts.MovingEditArea());
    [Benchmark] public void CachedArea() => Render(_charts.CachedArea());
    // Explicit full damage bypasses the retained bitmap without changing chart data.
    void ReplayFull(DisplayList list) =>
        _target.Render(list, new RenderOptions(Color.White, new PixelRect(0, 0, 1200, 480)));

    // Optional forced-damage control; keep it outside the original 26-case suite.
    public void FullBars() => ReplayFull(_charts.Bars());
    [Benchmark] public void FullMarkers() => ReplayFull(_charts.CachedMarkers());
    [Benchmark] public void FullTranslucentBars() => ReplayFull(_charts.TranslucentBars());
    [Benchmark] public void AnimatedTranslucentBars() => Render(_charts.AnimatedTranslucentBars());
    [Benchmark] public void TranslucentBars() => Render(_charts.TranslucentBars());
}
