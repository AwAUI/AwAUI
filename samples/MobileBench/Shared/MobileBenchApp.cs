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
    public double PipelineFps { get; init; }
    public int Commands { get; init; }
}

internal sealed partial class MobileBenchRunner : IDisposable
{
    const int WarmupFrames = 20;
    const int MeasureFrames = 80;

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
    int _phaseIndex; // 0: wait first frame, 1: counter, 2: feed scroll, 3: grid anim, 4: done
    int _phaseFrame;
    bool _firstFrameRecorded;
    double _firstFrameColdMs;
    HostFrameStatistics _firstFrameStats;
    long _allocBeforeFrame;
    long _measureStartTimestamp;
    readonly List<double> _totalSamples = new(MeasureFrames);
    readonly List<double> _buildSamples = new(MeasureFrames);
    readonly List<double> _styleSamples = new(MeasureFrames);
    readonly List<double> _layoutSamples = new(MeasureFrames);
    readonly List<double> _paintSamples = new(MeasureFrames);
    readonly List<double> _rasterSamples = new(MeasureFrames);
    readonly List<double> _allocSamplesKb = new(MeasureFrames);
    int _lastCommands;
    bool _disposed;

    public MobileBenchRunner(
        PlatformBackend platform,
        RenderBackend backend,
        SystemFontProvider fontProvider,
        string platformLabel,
        string requestedBackend,
        Action<string> log,
        Action<string>? onCompleteJson = null)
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
        _log($"[AWAUI_MOBILE_BENCH] START platform={_platformLabel} requested={_requestedBackend} actual={_host.BackendName} fonts={_systemFontCount} viewport={_host.Window.ClientSize.Width:F0}x{_host.Window.ClientSize.Height:F0}@{_host.Window.RenderScale:F2}x");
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
            EnterPhase(1);
            return;
        }

        if (_phaseIndex is < 1 or > 3) return;

        long allocNow = GC.GetAllocatedBytesForCurrentThread();
        double allocKb = Math.Max(0, allocNow - _allocBeforeFrame) / 1024.0;

        if (_phaseFrame >= WarmupFrames)
        {
            if (_phaseFrame == WarmupFrames)
                _measureStartTimestamp = Stopwatch.GetTimestamp();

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
        if (_phaseFrame >= WarmupFrames + MeasureFrames)
        {
            FinishCurrentPhase();
            EnterPhase(_phaseIndex + 1);
            return;
        }

        _allocBeforeFrame = GC.GetAllocatedBytesForCurrentThread();
        DriveCurrentPhaseTick();
    }

    void EnterPhase(int nextPhase)
    {
        _phaseIndex = nextPhase;
        _phaseFrame = 0;
        _totalSamples.Clear();
        _buildSamples.Clear();
        _styleSamples.Clear();
        _layoutSamples.Clear();
        _paintSamples.Clear();
        _rasterSamples.Clear();
        _allocSamplesKb.Clear();

        if (_root is null || _host is null) return;

        if (nextPhase <= 3)
        {
            _root.SetScenario(nextPhase, 0);
            _allocBeforeFrame = GC.GetAllocatedBytesForCurrentThread();
            _host.RequestFrame();
        }
        else
        {
            EmitFinalSummary();
            _root.ShowSummary(_platformLabel, _host.BackendName, _systemFontCount, _firstFrameColdMs, _results);
            _host.RequestFrame();
        }
    }

    void DriveCurrentPhaseTick()
    {
        if (_root is null || _host is null) return;
        if (_phaseIndex == 2)
        {
            // 列表滚动场景：直接驱动滚动容器平滑滚动，不重建 200 张卡片组件
            var scroller = FindById(_host.Root.RootElement, "bench-feed");
            if (scroller is not null)
            {
                double maxY = Math.Max(1, scroller.ScrollController.MaxOffset.Y);
                double nextY = (_phaseFrame * 24.0) % maxY;
                scroller.ScrollController.JumpTo(0, nextY);
                _host.RequestFrame();
                return;
            }
        }
        _root.SetScenario(_phaseIndex, _phaseFrame);
    }

    void FinishCurrentPhase()
    {
        double elapsedSec = Math.Max(0.0001, (Stopwatch.GetTimestamp() - _measureStartTimestamp) / (double)Stopwatch.Frequency);
        double totalP50 = Percentile(_totalSamples, 0.50);
        double totalP95 = Percentile(_totalSamples, 0.95);
        double totalP99 = Percentile(_totalSamples, 0.99);

        string name = _phaseIndex switch
        {
            1 => "counter_incremental",
            2 => "feed_scroll_200",
            3 => "grid_anim_60",
            _ => "unknown",
        };

        var res = new MobileBenchResult
        {
            Scenario = name,
            Frames = _totalSamples.Count,
            TotalP50Ms = totalP50,
            TotalP95Ms = totalP95,
            TotalP99Ms = totalP99,
            BuildP50Ms = Percentile(_buildSamples, 0.50),
            StyleP50Ms = Percentile(_styleSamples, 0.50),
            LayoutP50Ms = Percentile(_layoutSamples, 0.50),
            PaintP50Ms = Percentile(_paintSamples, 0.50),
            RasterP50Ms = Percentile(_rasterSamples, 0.50),
            AllocP50Kb = Percentile(_allocSamplesKb, 0.50),
            WallFps = _totalSamples.Count / elapsedSec,
            PipelineFps = totalP50 > 0.001 ? 1000.0 / totalP50 : 0,
            Commands = _lastCommands,
        };
        _results.Add(res);

        _log(FormattableString.Invariant(
            $"[AWAUI_MOBILE_BENCH] SCENARIO={res.Scenario} frames={res.Frames} p50={res.TotalP50Ms:F2}ms p95={res.TotalP95Ms:F2}ms p99={res.TotalP99Ms:F2}ms build={res.BuildP50Ms:F2} style={res.StyleP50Ms:F2} layout={res.LayoutP50Ms:F2} paint={res.PaintP50Ms:F2} raster={res.RasterP50Ms:F2} alloc_p50={res.AllocP50Kb:F1}KB wall_fps={res.WallFps:F1} pipe_fps={res.PipelineFps:F1} cmds={res.Commands}"));
    }

    void EmitFinalSummary()
    {
        if (_host is null) return;
        var sb = new StringBuilder();
        sb.Append('{');
        sb.Append(FormattableString.Invariant($"\"platform\":\"{_platformLabel}\","));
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
                $"{{\"name\":\"{r.Scenario}\",\"frames\":{r.Frames},\"p50Ms\":{r.TotalP50Ms:F2},\"p95Ms\":{r.TotalP95Ms:F2},\"p99Ms\":{r.TotalP99Ms:F2},\"buildMs\":{r.BuildP50Ms:F2},\"styleMs\":{r.StyleP50Ms:F2},\"layoutMs\":{r.LayoutP50Ms:F2},\"paintMs\":{r.PaintP50Ms:F2},\"rasterMs\":{r.RasterP50Ms:F2},\"allocKb\":{r.AllocP50Kb:F1},\"wallFps\":{r.WallFps:F1},\"pipelineFps\":{r.PipelineFps:F1},\"commands\":{r.Commands}}}"));
        }
        sb.Append("]}");
        string json = sb.ToString();
        _log("[AWAUI_MOBILE_BENCH] DONE " + json);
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

    static double Percentile(List<double> values, double p)
    {
        if (values.Count == 0) return 0;
        var sorted = new double[values.Count];
        values.CopyTo(sorted);
        Array.Sort(sorted);
        int index = (int)Math.Clamp(Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[index];
    }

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
        bool _done;
        string _platformLabel = "";
        string _backendName = "";
        int _fontCount;
        double _coldMs;
        IReadOnlyList<MobileBenchResult> _summary = Array.Empty<MobileBenchResult>();

        public void SetScenario(int scenario, int tick)
        {
            _done = false;
            _scenario = scenario;
            _tick = tick;
            Invalidate();
        }

        public void ShowSummary(string platformLabel, string backendName, int fontCount, double coldMs, IReadOnlyList<MobileBenchResult> results)
        {
            _done = true;
            _platformLabel = platformLabel;
            _backendName = backendName;
            _fontCount = fontCount;
            _coldMs = coldMs;
            _summary = results;
            Invalidate();
        }

        protected override Node Build()
        {
            if (_done) return BuildSummary();
            return _scenario switch
            {
                1 => BuildCounter(),
                2 => BuildFeed(),
                3 => BuildGrid(),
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

        Node BuildGrid()
        {
            var tiles = new NodeList(60);
            for (int i = 0; i < 60; i++)
            {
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
                            new UiText(FormattableString.Invariant($"Tick {_tick} | 60 animated cards")) { Class = "subtitle" },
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
                    new UiText(FormattableString.Invariant($"Backend: {_backendName} | Fonts: {_fontCount} | Cold 1st: {_coldMs:F1} ms")) { Class = "subtitle" },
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
                            $"P50: {r.TotalP50Ms:F2}ms | P95: {r.TotalP95Ms:F2}ms | Wall: {r.WallFps:F1}fps | Pipe: {r.PipelineFps:F0}fps"))
                        { Class = "summary-metrics" },
                        new UiText(FormattableString.Invariant(
                            $"B:{r.BuildP50Ms:F2} S:{r.StyleP50Ms:F2} L:{r.LayoutP50Ms:F2} P:{r.PaintP50Ms:F2} R:{r.RasterP50Ms:F2} ms | Alloc:{r.AllocP50Kb:F1}KB"))
                        { Class = "subtitle" },
                    },
                });
            }

            return new Div { Class = "bench-root", Children = rows };
        }
    }
}
