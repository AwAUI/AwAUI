using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.UI;
using UiText = AwAUI.UI.Text;
using static AwAUI.Samples.MobileBench.FramePacing;

namespace AwAUI.Samples.MobileBench;

internal sealed class MobileBenchResult
{
    public string Scenario { get; init; } = "";
    public int Frames { get; init; }
    public double TotalP50Ms { get; init; }
    public double TotalP95Ms { get; init; }
    public double TotalP99Ms { get; init; }
    public double BuildP50Ms { get; init; }
    public double StyleP50Ms { get; init; }
    public double LayoutP50Ms { get; init; }
    public double PaintP50Ms { get; init; }
    public double RasterP50Ms { get; init; }
    public double AllocP50Kb { get; init; }
    public double WallFps { get; init; }
    public double RenderedFps { get; init; }
    public int Rendered { get; init; }
    public long TargetDrops { get; init; }
    public int OverBudget { get; init; }
    public long MissedTicks { get; init; }
    public int InvalidIntervals { get; init; }
    public long StartTickNs { get; init; }
    public long EndTickNs { get; init; }
    public double IntervalP50Ms { get; init; }
    public double IntervalP95Ms { get; init; }
    public double IntervalP99Ms { get; init; }
    public double IntervalP999Ms { get; init; }
    public double IntervalMaxMs { get; init; }
    public double DriveP95Ms { get; init; }
    public double WorkP99Ms { get; init; }
    public double WorkP999Ms { get; init; }
    public double WorkMaxMs { get; init; }
    public double[]? WorkSamplesMs { get; init; }
    public double ScrollDistance { get; init; }
    public int Gen0Collections { get; init; }
    public double PipelineFps { get; init; }
    public int Commands { get; init; }
}

internal sealed partial class MobileBenchRunner : IDisposable
{
    const int FastScrollPhase = 4;
    readonly int? _onlyPhase;
    readonly bool _includeSamples;
    readonly int _warmupFrames;
    const int LastPhase = 6;
    readonly int _measureFrames;
    readonly int _targetHz;
    readonly FramePacing _pacing;

    readonly PlatformBackend _platform;
    readonly RenderBackend _backend;
    readonly TextEngine _textEngine;
    readonly string _platformLabel;
    readonly string _requestedBackend;
    readonly int _systemFontCount;
    readonly Action<string> _log;
    readonly Action<string>? _onCompleteJson;
    readonly Stopwatch _coldWatch = Stopwatch.StartNew();
    readonly List<MobileBenchResult> _results = new();

    UIHost? _host;
    BenchRootComponent? _root;
    int _phaseIndex;
    int _phaseFrame;
    bool _firstFrameRecorded;
    double _firstFrameColdMs;
    HostFrameStatistics _firstFrameStats;
    long _allocBeforeFrame;
    long _measureStartTimestamp;
    long _dropsAtStart;
    int _gen0AtStart;
    double _driveMs;
    Element? _feed;
    double _lastOffset;
    double _scrollDistance;
    readonly List<double> _totalSamples, _buildSamples, _styleSamples, _layoutSamples, _paintSamples,
        _rasterSamples, _allocSamplesKb, _driveSamples, _workSamples;
    int _lastCommands;
    bool _disposed;

    public MobileBenchRunner(
        PlatformBackend platform,
        RenderBackend backend,
        SystemFontProvider fontProvider,
        string platformLabel,
        string requestedBackend,
        Action<string> log,
        Action<string>? onCompleteJson = null,
        int targetHz = 60,
        int measureFrames = 80,
        bool fastOnly = false,
        bool counterOnly = false,
        bool includeSamples = false)
    {
        _platform = platform;
        _backend = backend;
        _systemFontCount = fontProvider.FontFiles.Count;
        var fonts = new FontCollection { SystemFonts = fontProvider };
        _textEngine = new DefaultTextEngine(fonts);
        _platformLabel = platformLabel;
        _requestedBackend = requestedBackend;
        _log = log;
        _onCompleteJson = onCompleteJson;
        _targetHz = Math.Clamp(targetHz, 24, 480);
        _measureFrames = Math.Clamp(measureFrames, 30, 36000);
        _onlyPhase = fastOnly ? FastScrollPhase : counterOnly ? 1 : null;
        _includeSamples = includeSamples;
        _warmupFrames = _onlyPhase.HasValue ? 120 : 20;
        _pacing = new(_targetHz, _measureFrames);
        _totalSamples = new(_measureFrames);
        _buildSamples = new(_measureFrames);
        _styleSamples = new(_measureFrames);
        _layoutSamples = new(_measureFrames);
        _paintSamples = new(_measureFrames);
        _rasterSamples = new(_measureFrames);
        _allocSamplesKb = new(_measureFrames);
        _driveSamples = new(_measureFrames);
        _workSamples = new(_measureFrames);
    }

    public UIHost Start()
    {
        _root = new BenchRootComponent();
        var options = new WindowOptions { Title = "AwAUI MobileBench" };
        var sheet = StyleSheet.Parse(BenchStyles);
        _host = AwApp.CreateHost(_platform, options, _backend, _textEngine, _root, sheet);
        _host.ClearColor = new Color(15, 23, 42, 255);
        _host.FrameCompleted += OnFrameCompleted;
        _allocBeforeFrame = GC.GetAllocatedBytesForCurrentThread();
        _host.RequestFrame();
        _log($"[AWAUI_MOBILE_BENCH] START platform={_platformLabel} requested={_requestedBackend} actual={_host.BackendName} target_hz={_targetHz} frames={_measureFrames} fonts={_systemFontCount} viewport={_host.Window.ClientSize.Width:F0}x{_host.Window.ClientSize.Height:F0}@{_host.Window.RenderScale:F2}x");
        return _host;
    }

    void OnFrameCompleted(UIHost host)
    {
        if (_disposed || _root is null) return;
        var stats = host.LastFrame;

        // 阶段 0：等待首个真正呈现的帧（Android SurfaceView 首次创建前可能跳过渲染）
        if (!_firstFrameRecorded)
        {
            if (!stats.Rendered)
            {
                host.RequestFrame();
                return;
            }
            _firstFrameRecorded = true;
            _firstFrameColdMs = _coldWatch.Elapsed.TotalMilliseconds;
            _firstFrameStats = stats;
            _log(FormattableString.Invariant(
                $"[AWAUI_MOBILE_BENCH] FIRST_FRAME cold_ms={_firstFrameColdMs:F2} backend={host.BackendName} viewport={host.Window.ClientSize.Width:F0}x{host.Window.ClientSize.Height:F0}@{host.Window.RenderScale:F2}x build={stats.BuildMs:F2} style={stats.Pipeline.StyleMs:F2} layout={stats.Pipeline.LayoutMs:F2} paint={stats.Pipeline.PaintMs:F2} raster={stats.RasterMs:F2} total={stats.TotalMs:F2} cmds={stats.Pipeline.CommandCount}"));
            EnterPhase(_onlyPhase ?? 1);
            return;
        }

        if (_phaseIndex is < 1 or > LastPhase) return;

        long allocNow = GC.GetAllocatedBytesForCurrentThread();
        double allocKb = Math.Max(0, allocNow - _allocBeforeFrame) / 1024.0;

        if (_phaseFrame == _warmupFrames - 1)
        {
            _pacing.Begin(stats.Timestamp);
            _measureStartTimestamp = Stopwatch.GetTimestamp();
            _dropsAtStart = host.DroppedFrames;
            _gen0AtStart = GC.CollectionCount(0);
            _lastOffset = _feed?.ScrollController.OffsetY ?? 0;
        }
        else if (_phaseFrame >= _warmupFrames)
        {
            // 驱动下一帧的触摸/状态更新发生在 RunFrame 之外，单独计时，避免把输入成本藏掉。
            double workMs = stats.TotalMs + _driveMs;
            _pacing.Add(stats.Timestamp, workMs, stats.Rendered);
            _driveSamples.Add(_driveMs);
            _workSamples.Add(workMs);
            if (_feed is not null)
            {
                double offset = _feed.ScrollController.OffsetY;
                _scrollDistance += Math.Abs(offset - _lastOffset);
                _lastOffset = offset;
            }
            _totalSamples.Add(stats.TotalMs);
            _buildSamples.Add(stats.BuildMs);
            _styleSamples.Add(stats.Pipeline.StyleMs);
            _layoutSamples.Add(stats.Pipeline.LayoutMs);
            _paintSamples.Add(stats.Pipeline.PaintMs);
            _rasterSamples.Add(stats.RasterMs);
            _allocSamplesKb.Add(allocKb);
            _lastCommands = stats.Pipeline.CommandCount;
        }

        _phaseFrame++;
        if (_phaseFrame >= _warmupFrames + _measureFrames)
        {
            FinishCurrentPhase();
            if (_phaseIndex == 5) SendTouch(host, RawPointerEventType.Cancel, _phaseFrame * 2);
            EnterPhase(_onlyPhase.HasValue ? LastPhase + 1 : _phaseIndex + 1);
            return;
        }

        _allocBeforeFrame = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        DriveCurrentPhaseTick();
        _driveMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    void EnterPhase(int nextPhase)
    {
        _phaseIndex = nextPhase;
        _phaseFrame = 0;
        _feed = null;
        _scrollDistance = 0;
        _driveSamples.Clear();
        _workSamples.Clear();
        _totalSamples.Clear();
        _buildSamples.Clear();
        _styleSamples.Clear();
        _layoutSamples.Clear();
        _paintSamples.Clear();
        _rasterSamples.Clear();
        _allocSamplesKb.Clear();

        if (_root is null || _host is null) return;

        if (nextPhase <= LastPhase)
        {
            _root.SetScenario(nextPhase, 0);
            _allocBeforeFrame = GC.GetAllocatedBytesForCurrentThread();
            _host.RequestFrame();
        }
        else
        {
            EmitFinalSummary();
            _root.ShowSummary(_platformLabel, _host.BackendName, _firstFrameColdMs, _targetHz, _results);
            _host.RequestFrame();
        }
    }

    void DriveCurrentPhaseTick()
    {
        if (_root is null || _host is null) return;
        if (_phaseIndex is 2 or FastScrollPhase or 5)
        {
            _feed ??= FindById(_host.Root.RootElement, "bench-feed")
                ?? throw new InvalidOperationException("Missing feed scroll container.");
            var controller = _feed.ScrollController;
            double maxY = controller.MaxOffset.Y;
            if (maxY <= 0) throw new InvalidOperationException("Feed does not overflow.");
            if (_phaseIndex == 5)
            {
                if (_phaseFrame == 1)
                {
                    controller.JumpTo(0, maxY / 2);
                    SendTouch(_host, RawPointerEventType.Down, 0);
                }
                SendTouch(_host, RawPointerEventType.Move, _phaseFrame * 2 - 1);
                SendTouch(_host, RawPointerEventType.Move, _phaseFrame * 2);
            }
            else
            {
                double y = (_phaseFrame * (_phaseIndex == 2 ? 24.0 : 120.0)) % (2 * maxY);
                controller.JumpTo(0, y <= maxY ? y : 2 * maxY - y);
            }
            _host.RequestFrame();
            return;
        }
        _root.SetScenario(_phaseIndex, _phaseFrame);
    }

    // 每帧两个合成触点采样，往返拖动。走窗口命中测试、手势仲裁和滚动，不模拟平台 JNI/UIKit 的采样成本。
    void SendTouch(UIHost host, RawPointerEventType type, int sample)
    {
        var rect = _feed!.BoundingRect;
        float phase = Math.Abs(sample % 64 - 32) / 32f;
        var point = new Point(rect.Center.X, rect.Y + rect.Height * (0.2f + 0.6f * phase));
        ((IWindowEvents)host).OnPointer(new RawPointerEvent(type, PointerType.Touch, 1, point,
            type == RawPointerEventType.Move ? PointerButtons.None : PointerButtons.Left,
            type == RawPointerEventType.Cancel ? PointerButtons.None : PointerButtons.Left,
            KeyModifiers.None, TimeSpan.FromSeconds((sample + 1) / (2.0 * _targetHz))));
    }

    void FinishCurrentPhase()
    {
        double elapsedSec = Math.Max(0.0001, (Stopwatch.GetTimestamp() - _measureStartTimestamp) / (double)Stopwatch.Frequency);
        int gen0 = GC.CollectionCount(0) - _gen0AtStart;
        var total = Statistics(_totalSamples);
        var intervals = _pacing.IntervalStats();
        // 只在场景结束后复制已有样本，保留排序前的时间顺序，便于跨轮合并长尾。
        var workSamples = _includeSamples ? _workSamples.ToArray() : null;
        var work = Statistics(_workSamples);

        string name = _phaseIndex switch
        {
            1 => "counter_incremental",
            2 => "feed_scroll_200",
            3 => "grid_anim_60",
            FastScrollPhase => "feed_fast_200",
            5 => "feed_touch_200",
            6 => "grid_bound_60",
            _ => "unknown",
        };

        var res = new MobileBenchResult
        {
            Scenario = name,
            Frames = _totalSamples.Count,
            TotalP50Ms = total.P50,
            TotalP95Ms = total.P95,
            TotalP99Ms = total.P99,
            BuildP50Ms = Statistics(_buildSamples).P50,
            StyleP50Ms = Statistics(_styleSamples).P50,
            LayoutP50Ms = Statistics(_layoutSamples).P50,
            PaintP50Ms = Statistics(_paintSamples).P50,
            RasterP50Ms = Statistics(_rasterSamples).P50,
            AllocP50Kb = Statistics(_allocSamplesKb).P50,
            WallFps = _totalSamples.Count / elapsedSec,
            RenderedFps = _pacing.Rendered / elapsedSec,
            Rendered = _pacing.Rendered,
            TargetDrops = _host!.DroppedFrames - _dropsAtStart,
            OverBudget = _pacing.OverBudget,
            MissedTicks = _pacing.MissedTicks,
            InvalidIntervals = _pacing.InvalidIntervals,
            StartTickNs = _pacing.Start.Ticks * 100,
            EndTickNs = _pacing.End.Ticks * 100,
            IntervalP50Ms = intervals.P50,
            IntervalP95Ms = intervals.P95,
            IntervalP99Ms = intervals.P99,
            IntervalP999Ms = intervals.P999,
            IntervalMaxMs = intervals.Max,
            DriveP95Ms = Statistics(_driveSamples).P95,
            WorkP99Ms = work.P99,
            WorkP999Ms = work.P999,
            WorkMaxMs = work.Max,
            WorkSamplesMs = workSamples,
            ScrollDistance = _scrollDistance,
            Gen0Collections = gen0,
            PipelineFps = total.P50 > 0.001 ? 1000.0 / total.P50 : 0,
            Commands = _lastCommands,
        };
        _results.Add(res);

        _log(FormattableString.Invariant(
            $"[AWAUI_MOBILE_BENCH] SCENARIO={res.Scenario} frames={res.Frames} p50={res.TotalP50Ms:F2}ms p95={res.TotalP95Ms:F2}ms p99={res.TotalP99Ms:F2}ms build={res.BuildP50Ms:F2} style={res.StyleP50Ms:F2} layout={res.LayoutP50Ms:F2} paint={res.PaintP50Ms:F2} raster={res.RasterP50Ms:F2} alloc_p50={res.AllocP50Kb:F1}KB wall_fps={res.WallFps:F1} pipe_fps={res.PipelineFps:F1} cmds={res.Commands} rendered={res.Rendered} target_drops={res.TargetDrops} missed_ticks={res.MissedTicks} over_budget={res.OverBudget} p99_interval={res.IntervalP99Ms:F2}ms scroll_px={res.ScrollDistance:F0}"));
    }

    void EmitFinalSummary()
    {
        if (_host is null) return;
        var sb = new StringBuilder();
        sb.Append('{');
        sb.Append(FormattableString.Invariant($"\"platform\":\"{Escape(_platformLabel)}\",\"targetHz\":{_targetHz},\"warmupFrames\":{_warmupFrames},"));
        sb.Append(FormattableString.Invariant($"\"requestedBackend\":\"{_requestedBackend}\","));
        sb.Append(FormattableString.Invariant($"\"actualBackend\":\"{Escape(_host.BackendName)}\","));
        sb.Append(FormattableString.Invariant($"\"systemFonts\":{_systemFontCount},"));
        sb.Append(FormattableString.Invariant($"\"viewportWidth\":{_host.Window.ClientSize.Width:F1},"));
        sb.Append(FormattableString.Invariant($"\"viewportHeight\":{_host.Window.ClientSize.Height:F1},"));
        sb.Append(FormattableString.Invariant($"\"renderScale\":{_host.Window.RenderScale:F3},"));
        sb.Append(FormattableString.Invariant($"\"coldFirstFrameMs\":{_firstFrameColdMs:F2},"));
        sb.Append(FormattableString.Invariant($"\"firstFrameTotalMs\":{_firstFrameStats.TotalMs:F2},"));
        sb.Append(FormattableString.Invariant($"\"gcTotalMemoryMb\":{GC.GetTotalMemory(false) / (1024.0 * 1024.0):F2},"));
        sb.Append("\"scenarios\":[");
        for (int i = 0; i < _results.Count; i++)
        {
            if (i > 0) sb.Append(',');
            var r = _results[i];
            sb.Append(FormattableString.Invariant(
                $"{{\"name\":\"{r.Scenario}\",\"frames\":{r.Frames},\"p50Ms\":{r.TotalP50Ms:F2},\"p95Ms\":{r.TotalP95Ms:F2},\"p99Ms\":{r.TotalP99Ms:F2},\"buildMs\":{r.BuildP50Ms:F2},\"styleMs\":{r.StyleP50Ms:F2},\"layoutMs\":{r.LayoutP50Ms:F2},\"paintMs\":{r.PaintP50Ms:F2},\"rasterMs\":{r.RasterP50Ms:F2},\"allocKb\":{r.AllocP50Kb:F1},\"wallFps\":{r.WallFps:F1},\"pipelineFps\":{r.PipelineFps:F1},\"commands\":{r.Commands},"));
            sb.Append(FormattableString.Invariant(
                $"\"rendered\":{r.Rendered},\"renderedFps\":{r.RenderedFps:F2},\"targetDrops\":{r.TargetDrops},\"overBudget\":{r.OverBudget},\"missedTicks\":{r.MissedTicks},\"invalidIntervals\":{r.InvalidIntervals},"));
            sb.Append(FormattableString.Invariant(
                $"\"startTickNs\":{r.StartTickNs},\"endTickNs\":{r.EndTickNs},\"intervalP50Ms\":{r.IntervalP50Ms:F3},\"intervalP95Ms\":{r.IntervalP95Ms:F3},\"intervalP99Ms\":{r.IntervalP99Ms:F3},\"intervalMaxMs\":{r.IntervalMaxMs:F3},"));
            sb.Append(FormattableString.Invariant(
                $"\"intervalP999Ms\":{r.IntervalP999Ms:F3},\"workP999Ms\":{r.WorkP999Ms:F3},\"workMaxMs\":{r.WorkMaxMs:F3},"));
            if (r.WorkSamplesMs is { } samples)
            {
                sb.Append("\"workSamplesUs\":[");
                for (int j = 0; j < samples.Length; j++)
                {
                    if (j > 0) sb.Append(',');
                    sb.Append((long)Math.Round(samples[j] * 1000));
                }
                sb.Append("],");
            }
            sb.Append(FormattableString.Invariant(
                $"\"driveP95Ms\":{r.DriveP95Ms:F3},\"workP99Ms\":{r.WorkP99Ms:F3},\"scrollPx\":{r.ScrollDistance:F1},\"gen0\":{r.Gen0Collections}}}"));
        }
        sb.Append("]}");
        string json = sb.ToString();
        _log(_includeSamples ? "[AWAUI_MOBILE_BENCH] DONE (samples in JSON)" : "[AWAUI_MOBILE_BENCH] DONE " + json);
        _onCompleteJson?.Invoke(json);
    }

    static Element? FindById(Element root, string id)
    {
        if (string.Equals(root.Id, id, StringComparison.Ordinal)) return root;
        var children = root.Children;
        for (int i = 0; i < children.Count; i++)
        {
            var found = FindById(children[i], id);
            if (found is not null) return found;
        }
        return null;
    }

    static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_host is not null)
        {
            _host.FrameCompleted -= OnFrameCompleted;
            _host.Dispose();
            _host = null;
        }
        _backend.Dispose();
    }

    const string BenchStyles = """
        .bench-root {
            width: 100%;
            height: 100%;
            background-color: #0f172a;
            color: #f8fafc;
            padding: 48px 16px 24px 16px;
            display: flex;
            flex-direction: column;
            gap: 12px;
        }
        .header {
            background-color: #1e293b;
            border: 1px solid #334155;
            border-radius: 14px;
            padding: 14px 16px;
            display: flex;
            flex-direction: column;
            gap: 4px;
        }
        .title { font-size: 20px; font-weight: 700; color: #38bdf8; }
        .subtitle { font-size: 13px; color: #94a3b8; }
        .counter-card {
            background-color: #1e293b;
            border: 1px solid #334155;
            border-radius: 16px;
            padding: 20px;
            display: flex;
            flex-direction: column;
            gap: 12px;
        }
        .counter-value { font-size: 42px; font-weight: 700; color: #f8fafc; }
        .bar-track { width: 100%; height: 12px; background-color: #334155; border-radius: 6px; overflow: hidden; }
        .bar-fill { height: 100%; background-color: #38bdf8; border-radius: 6px; }
        .feed { flex: 1; overflow-y: auto; display: flex; flex-direction: column; gap: 8px; }
        .feed-item {
            background-color: #1e293b;
            border: 1px solid #334155;
            border-radius: 12px;
            padding: 12px;
            display: flex;
            flex-direction: row;
            justify-content: space-between;
            align-items: center;
        }
        .feed-col { display: flex; flex-direction: column; gap: 4px; }
        .feed-title { font-size: 15px; font-weight: 600; color: #f1f5f9; }
        .feed-sub { font-size: 12px; color: #94a3b8; }
        .badge {
            background-color: #0ea5e9;
            color: #0f172a;
            font-size: 12px;
            font-weight: 700;
            padding: 4px 10px;
            border-radius: 999px;
        }
        .grid { display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px; }
        .tile {
            width: 30%;
            border-radius: 10px;
            padding: 10px;
            border: 1px solid #334155;
            display: flex;
            flex-direction: column;
            gap: 4px;
        }
        .tile-num { font-size: 14px; font-weight: 700; color: #f8fafc; }
        .tile-bar { height: 6px; background-color: #38bdf8; border-radius: 3px; }
        .summary { overflow-y: auto; }
        .summary-row {
            background-color: #1e293b;
            border: 1px solid #334155;
            border-radius: 10px;
            padding: 10px 12px;
            display: flex;
            flex-direction: column;
            gap: 4px;
        }
        .summary-name { font-size: 14px; font-weight: 700; color: #38bdf8; }
        .summary-metrics { font-size: 12px; color: #e2e8f0; }
        """;

    sealed partial class BenchRootComponent : Component
    {
        int _scenario;
        int _tick;
        readonly State<int> _gridTick = new(0);
        bool _done;
        string _platformLabel = "";
        string _backendName = "";
        int _targetHz;
        double _coldMs;
        IReadOnlyList<MobileBenchResult> _summary = Array.Empty<MobileBenchResult>();

        public void SetScenario(int scenario, int tick)
        {
            if (scenario == 6)
            {
                _gridTick.Value = tick;
                if (_scenario == scenario) return;
            }
            _done = false;
            _scenario = scenario;
            _tick = tick;
            Invalidate();
        }

        public void ShowSummary(string platformLabel, string backendName, double coldMs, int targetHz, IReadOnlyList<MobileBenchResult> results)
        {
            _done = true;
            _platformLabel = platformLabel;
            _backendName = backendName;
            _coldMs = coldMs;
            _targetHz = targetHz;
            _summary = results;
            Invalidate();
        }

        protected override Node Build()
        {
            if (_done) return BuildSummary();
            return _scenario switch
            {
                1 => BuildCounter(),
                2 or 4 or 5 => BuildFeed(),
                3 or 6 => BuildGrid(),
                _ => new Div
                {
                    Class = "bench-root",
                    Children =
                    {
                        new Div
                        {
                            Class = "header",
                            Children =
                            {
                                new UiText("AwAUI MobileBench") { Class = "title" },
                                new UiText("Initializing...") { Class = "subtitle" },
                            },
                        },
                    },
                },
            };
        }

        Node BuildCounter()
        {
            int pct = (_tick * 3) % 101;
            return new Div
            {
                Class = "bench-root",
                Children =
                {
                    new Div
                    {
                        Class = "header",
                        Children =
                        {
                            new UiText("AwAUI MobileBench - Counter") { Class = "title" },
                            new UiText(FormattableString.Invariant($"Tick {_tick} | Incremental UI update")) { Class = "subtitle" },
                        },
                    },
                    new Div
                    {
                        Class = "counter-card",
                        Children =
                        {
                            new UiText(FormattableString.Invariant($"{_tick}")) { Class = "counter-value" },
                            new Div
                            {
                                Class = "bar-track",
                                Children = { new Div { Class = "bar-fill", Style = FormattableString.Invariant($"width: {pct}%") } },
                            },
                            new UiText("Chinese / ASCII / Emoji test: 中文性能基准测试 🚀") { Class = "subtitle" },
                        },
                    },
                },
            };
        }

        Node BuildFeed()
        {
            var items = new NodeList(200);
            for (int i = 0; i < 200; i++)
            {
                items.Add(new Div
                {
                    Class = "feed-item",
                    Children =
                    {
                        new Div
                        {
                            Class = "feed-col",
                            Children =
                            {
                                new UiText(FormattableString.Invariant($"Feed Card #{i + 1}")) { Class = "feed-title" },
                                new UiText(FormattableString.Invariant($"Smooth mobile list item {i + 1} · 中文内容")) { Class = "feed-sub" },
                            },
                        },
                        new UiText(FormattableString.Invariant($"{(i % 9) + 1}m")) { Class = "badge" },
                    },
                });
            }

            return new Div
            {
                Class = "bench-root",
                Children =
                {
                    new Div
                    {
                        Class = "header",
                        Children =
                        {
                            new UiText("AwAUI MobileBench - 200-Card Feed") { Class = "title" },
                            new UiText("Scrolling 200 styled cards") { Class = "subtitle" },
                        },
                    },
                    new Div { Id = "bench-feed", Class = "feed", Children = items },
                },
            };
        }

        // 和 grid_anim_60 一样的文字、颜色、宽度与节点数，但每帧不再重建 180 个节点、拼接 120 条内联样式。
        static readonly string[] TileColors = ["background-color: #1e3a5f", "background-color: #1e293b", "background-color: #312e81"];
        static readonly string[] TileWidths = CreateTileWidths();

        static string[] CreateTileWidths()
        {
            var widths = new string[100];
            for (int i = 0; i < widths.Length; i++)
                widths[i] = FormattableString.Invariant($"width: {Math.Max(8, i)}%");
            return widths;
        }

        Node BoundTile(int index)
        {
            int Value() => (_gridTick.Value * 7 + index * 13) % 100;
            var number = UiText.BindFormatted(Value, FormattableString.Invariant($"'#{index + 1}: '0'%'"), CultureInfo.InvariantCulture);
            number.Class = "tile-num";
            return new Div
            {
                Class = "tile",
                BindStyle = () => TileColors[(index + _gridTick.Value) % 3],
                Children =
                {
                    number,
                    new Div { Class = "tile-bar", BindStyle = () => TileWidths[Value()] },
                },
            };
        }

        Node BuildGrid()
        {
            bool bound = _scenario == 6;
            var tiles = new NodeList(60);
            for (int i = 0; i < 60; i++)
            {
                if (bound)
                {
                    tiles.Add(BoundTile(i));
                    continue;
                }
                int v = (_tick * 7 + i * 13) % 100;
                string bg = (i + _tick) % 3 == 0 ? "#1e3a5f" : (i + _tick) % 3 == 1 ? "#1e293b" : "#312e81";
                tiles.Add(new Div
                {
                    Class = "tile",
                    Style = FormattableString.Invariant($"background-color: {bg}"),
                    Children =
                    {
                        new UiText(FormattableString.Invariant($"#{i + 1}: {v}%")) { Class = "tile-num" },
                        new Div { Class = "tile-bar", Style = FormattableString.Invariant($"width: {Math.Max(8, v)}%") },
                    },
                });
            }

            var subtitle = bound
                ? UiText.BindFormatted(() => _gridTick.Value, "'Tick '0' | 60 animated cards'", CultureInfo.InvariantCulture)
                : new UiText(FormattableString.Invariant($"Tick {_tick} | 60 animated cards"));
            subtitle.Class = "subtitle";
            return new Div
            {
                Class = "bench-root",
                Children =
                {
                    new Div
                    {
                        Class = "header",
                        Children =
                        {
                            new UiText("AwAUI MobileBench - 60-Tile Grid") { Class = "title" },
                            subtitle,
                        },
                    },
                    new Div { Class = "grid", Children = tiles },
                },
            };
        }

        Node BuildSummary()
        {
            var rows = new NodeList(_summary.Count + 1);
            rows.Add(new Div
            {
                Class = "header",
                Children =
                {
                    new UiText(FormattableString.Invariant($"AwAUI MobileBench ({_platformLabel})")) { Class = "title" },
                    new UiText(FormattableString.Invariant($"{_backendName} | Target: {_targetHz} Hz | Cold: {_coldMs:F1} ms")) { Class = "subtitle" },
                },
            });

            for (int i = 0; i < _summary.Count; i++)
            {
                var r = _summary[i];
                rows.Add(new Div
                {
                    Class = "summary-row",
                    Children =
                    {
                        new UiText(r.Scenario) { Class = "summary-name" },
                        new UiText(FormattableString.Invariant(
                            $"{r.RenderedFps:F1} fps | P99: {r.WorkP99Ms:F2} ms | Missed ticks: {r.MissedTicks}"))
                        { Class = "summary-metrics" },
                        new UiText(FormattableString.Invariant(
                            $"B:{r.BuildP50Ms:F2} S:{r.StyleP50Ms:F2} L:{r.LayoutP50Ms:F2} P:{r.PaintP50Ms:F2} R:{r.RasterP50Ms:F2} ms | Alloc:{r.AllocP50Kb:F1}KB"))
                        { Class = "subtitle" },
                    },
                });
            }

            return new Div { Class = "bench-root summary", Children = rows };
        }
    }
}
