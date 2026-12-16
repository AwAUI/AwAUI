using AwAUI.Graphics;
using BenchmarkDotNet.Attributes;

namespace AwAUI.Performance;

/// <summary>只测绘制命令录制和提交，不含布局、路径光栅化或 GPU 执行。</summary>
public class DrawingContextBenchmarks
{
    readonly DrawingContext _dc = new();
    readonly Rect[] _rects = new Rect[2048];
    readonly Point[] _points = new Point[256];
    readonly Stroke[] _strokes = new Stroke[2048];
    DrawingContext.FrameBuffer _frame;

    [GlobalSetup]
    public void Setup()
    {
        for (int i = 0; i < _rects.Length; i++)
        {
            _rects[i] = new Rect(i % 64 * 10.1f, i / 64 * 9.7f, 6.2f, 7.8f);
            _strokes[i] = new Stroke(1);
            if (i < _points.Length) _points[i] = _rects[i].Center;
        }
    }

    [GlobalCleanup]
    public void Cleanup() => _dc.Dispose();

    void Begin(int count)
    {
        _dc.Reset(count * 56 + 128);
        _dc.Save();
        _dc.ClipRect(new Rect(0, 0, 640, 320));
    }

    [Benchmark]
    public DisplayList TranslatedGrid()
    {
        Begin(_rects.Length);
        _dc.Translate(3.4f, 4.7f);
        foreach (var rect in _rects) _dc.FillRect(rect, Color.Black);
        _dc.Restore();
        return _dc.FinishReusing(ref _frame);
    }

    [Benchmark]
    [Arguments(true)]
    [Arguments(false)]
    public DisplayList Markers(bool visible)
    {
        const int count = 256;
        Begin(count);
        var color = visible ? Color.Black : default;
        for (int i = 0; i < count; i++) _dc.FillCircle(_rects[i].Center, 3, color);
        _dc.Restore();
        return _dc.FinishReusing(ref _frame);
    }

    [Benchmark]
    [Arguments(true)]
    [Arguments(false)]
    public DisplayList StrokeResources(bool shared)
    {
        Begin(_rects.Length);
        for (int i = 0; i < _rects.Length; i++)
            _dc.StrokeRect(_rects[i], Color.Black, _strokes[shared ? 0 : i]);
        _dc.Restore();
        return _dc.FinishReusing(ref _frame);
    }

    // 用同一份基准对照旧版的逐项调用与新版批次，兼容 /p:EngineSrc。
    [Benchmark]
    public DisplayList BatchMarkers()
    {
#if AWAUI_PRIMITIVE_BATCHES
        _dc.ResetForFrame(ref _frame);
        _dc.FillCircles(_points, 3, Color.Black);
#else
        _dc.Reset(16384);
        foreach (var p in _points) _dc.FillCircle(p, 3, Color.Black);
#endif
        return _dc.FinishReusing(ref _frame);
    }

    [Benchmark]
    public DisplayList ContinuousPolyline()
    {
#if AWAUI_PRIMITIVE_BATCHES
        _dc.ResetForFrame(ref _frame);
        _dc.DrawPolyline(_points, Color.Black, _strokes[0]);
#else
        _dc.Reset();
        var path = new PathBuilder().MoveTo(_points[0]);
        for (int i = 1; i < _points.Length; ++i) path.LineTo(_points[i]);
        _dc.StrokePath(path.ToPath(), Color.Black, _strokes[0]);
#endif
        return _dc.FinishReusing(ref _frame);
    }

#if AWAUI_PRIMITIVE_BATCHES
    int _previousLength = 4096;
#endif

    [Benchmark]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public DisplayList Grid(bool batch, bool retained)
    {
#if AWAUI_PRIMITIVE_BATCHES
        if (retained) _dc.ResetForRetained(_previousLength);
        else _dc.ResetForFrame(ref _frame);
        if (batch) _dc.FillRects(_rects, Color.Black);
        else
#else
        _dc.Reset(131072);
#endif
        {
            foreach (var r in _rects) _dc.FillRect(r, Color.Black);
        }
        var list = retained ? _dc.FinishKeepingBuffer() : _dc.FinishReusing(ref _frame);
#if AWAUI_PRIMITIVE_BATCHES
        _previousLength = list.CommandBytes.Length;
#endif
        return list;
    }

    [Benchmark]
    public DisplayList RetainedSurface()
    {
        _dc.ResetForPool();
        _dc.Reset(256);
        for (int i = 0; i < 100; i++)
        {
            _dc.Save();
            _dc.Translate(i, i);
            _dc.ClipRect(_rects[i]);
            _dc.FillRect(_rects[i], Color.Black);
            _dc.Restore();
        }
        return _dc.FinishKeepingBuffer();
    }
}
