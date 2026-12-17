using AwAUI.Charts;
using AwAUI.Graphics;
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
    readonly ScatterChart _scatter = new();
    readonly ScatterChart _alternating = new();
    readonly LineChart _line = new();
    readonly LineChart _markers = new();
    readonly LineChart _area = new() { Smooth = true };
    readonly StreamingLineChart _stream = new();
    readonly BarChart _bars = new() { CornerRadius = 0 };
    readonly BarChart _rounded = new();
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
        _line.Series = [plain];
        _markers.Series = [new ChartSeries("L", _data, blue)];
        _area.Series = [new ChartSeries("L", _data, blue) { ShowMarkers = false, ShowArea = true }];
        _bars.Series = [plain];
        _rounded.Series = [plain];
        _stacked.Series = [plain, new ChartSeries("L2", _data, Color.Black)];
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

    [Benchmark] public DisplayList Scatter() => Record(_scatter);
    [Benchmark] public DisplayList AlternatingScatter() => Record(_alternating);
    [Benchmark] public DisplayList Bars() => Record(_bars);
    [Benchmark] public DisplayList RoundedBars() => Record(_rounded);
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
