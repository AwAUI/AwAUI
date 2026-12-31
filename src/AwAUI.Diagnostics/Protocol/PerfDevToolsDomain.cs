using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;

namespace AwAUI.Diagnostics.Protocol;

/// <summary>
/// Perf 域（design/20 <c>Render / Perf</c>）：帧性能录制、实时推送与滑动窗口汇总。数据源是宿主每帧经
/// <see cref="NotifyFrame"/> 传入的 <see cref="PerfFrameSample"/>（由目标的 <see cref="DevToolsTarget.Perf"/> 生成）。
/// </summary>
/// <remarks>
/// <para><b>方法</b>（都需要 enable）：<c>startRecording({ categories?, screenshots?, screenshotScale?, screenshotIntervalMs?, maxScreenshots? })</c> 开始录制（清空录制缓冲）；<c>stopRecording() → { blobId }</c>
/// 停止录制并返回采样数组的 JSON（<c>application/json</c>，形状为 <c>Perf.frame</c> 的数组）；<c>getRealtime({ enabled })</c>
/// 开关实时推送；<c>getMetrics({ maxFrames? })</c> 返回实时滑动窗口 FPS、CPU%、平均 / P95 / 最大帧耗时、掉帧累计及最近帧历史；
/// <c>clearHistory()</c> 清空最近帧历史与累计统计。</para>
/// <para><c>getFramePacing()</c> / <c>setFramePacing({ targetFps?, timeScale?, paused? })</c> 控制帧率、动画倍率与暂停；
/// <c>stepFrame({ count? })</c> 步进。停用或断开后恢复原速。录制截图须显式打开，以免回读和编码影响性能采样；
/// <c>getFrameScreenshot({ id })</c> 按录制返回的截图元数据获取 PNG blob。</para>
/// <para><b>事件</b>（发给启用了 Perf 的会话，带 <c>target</c>）：<c>Perf.frame { frameId, timestamp, totalMs, fps, cpuUsagePercent, phases, dirty, dropped, longTasks? }</c>，
/// 每帧至多一条。UI 根没有调用 <see cref="NotifyFrame"/> 时不产生事件（Perf 域停用时也没有额外开销）。</para>
/// <para><b>缓冲</b>：每个目标维护独立的录制环形缓冲（上限 <see cref="RingCapacity"/>）与最近帧滑动窗口缓冲（上限 <see cref="RecentCapacity"/>）。
/// <c>categories</c> 当前接受但不改变采样内容（帧采样总是包含全部可得阶段）。设置者停用 Perf 或断开时，该目标的录制与实时推送停止。</para>
/// </remarks>
public sealed class PerfDevToolsDomain : DevToolsDomain
{
    /// <summary>每个目标录制缓冲保留的采样数上限。</summary>
    public const int RingCapacity = 2048;

    /// <summary>每个目标最近帧滑动窗口保留的采样数上限。</summary>
    public const int RecentCapacity = 120;

    /// <summary>默认录制截图数上限（按环形窗口保留最新帧，防止长录制耗尽内存）。</summary>
    public const int DefaultMaxScreenshots = 120;

    /// <summary>录制截图数硬上限。</summary>
    public const int MaxAllowedScreenshots = 300;

    const int MaxScreenshotBytes = 64 * 1024 * 1024;

    readonly object _gate = new();
    readonly Dictionary<DevToolsTarget, TargetState> _states = new();

    internal PerfDevToolsDomain() : base("Perf", DiagnosticCategory.Frame, DiagnosticCategory.Paint) { }

    sealed class RingBuffer : IReadOnlyList<PerfFrameSample>
    {
        readonly PerfFrameSample[] _buffer;
        int _head;
        int _count;

        public RingBuffer(int capacity) => _buffer = new PerfFrameSample[capacity];

        public int Count => _count;

        public PerfFrameSample this[int index] => _buffer[(_head + index) % _buffer.Length];

        public IEnumerator<PerfFrameSample> GetEnumerator()
        {
            for (int i = 0; i < _count; i++) yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public void Add(PerfFrameSample sample)
        {
            if (_count < _buffer.Length)
            {
                _buffer[(_head + _count) % _buffer.Length] = sample;
                _count++;
            }
            else
            {
                _buffer[_head] = sample;
                _head = (_head + 1) % _buffer.Length;
            }
        }

        public void Clear()
        {
            Array.Clear(_buffer, 0, _buffer.Length);
            _head = 0;
            _count = 0;
        }

        public PerfFrameSample[] ToArray()
        {
            if (_count == 0) return Array.Empty<PerfFrameSample>();
            var result = new PerfFrameSample[_count];
            for (int i = 0; i < _count; i++) result[i] = _buffer[(_head + i) % _buffer.Length];
            return result;
        }

        public PerfFrameSample[] TakeLast(int maxCount)
        {
            if (_count == 0 || maxCount <= 0) return Array.Empty<PerfFrameSample>();
            int take = Math.Min(_count, maxCount);
            int skip = _count - take;
            var result = new PerfFrameSample[take];
            for (int i = 0; i < take; i++) result[i] = _buffer[(_head + skip + i) % _buffer.Length];
            return result;
        }
    }

    sealed class TargetState
    {
        public readonly RingBuffer RecordingBuffer = new(RingCapacity);
        public readonly RingBuffer RecentBuffer = new(RecentCapacity);
        public readonly List<PerfFrameScreenshot> RecordingScreenshots = new();
        public bool Recording;
        public long RecordedCount;
        public bool CaptureScreenshots;
        public float ScreenshotScale;
        public long ScreenshotIntervalMs;
        public long LastScreenshotTimestamp;
        public int MaxScreenshots = DefaultMaxScreenshots;
        public int ScreenshotBytes;
        public long NextScreenshotId;
        public PerfFrameSample[]? Completed;
        public long CompletedCount;
        public PerfFrameScreenshot[]? CompletedScreenshots;
        public bool Realtime;
        public DevToolsSession? RecordingOwner;
        public DevToolsSession? RealtimeOwner;
        public DevToolsSession? PacingOwner;
        public long TotalFrames;
        public long TotalDroppedFrames;

        public void ClearHistory()
        {
            RecentBuffer.Clear();
            TotalFrames = 0;
            TotalDroppedFrames = 0;
        }

        public void ClearScreenshots()
        {
            RecordingScreenshots.Clear();
            ScreenshotBytes = 0;
            CompletedScreenshots = null;
            LastScreenshotTimestamp = 0;
        }
    }

    protected override void RegisterMethods(DevToolsMethodTable methods)
    {
        InspectionProtocol.Add(methods, "startRecording", StartRecording, requiresEnable: true);
        InspectionProtocol.Add(methods, "stopRecording", StopRecording, requiresEnable: true);
        InspectionProtocol.Add(methods, "getRecording", GetRecording, requiresEnable: true);
        InspectionProtocol.Add(methods, "getFrameScreenshot", GetFrameScreenshot, requiresEnable: true);
        InspectionProtocol.Add(methods, "getFramePacing", GetFramePacing, requiresEnable: true);
        InspectionProtocol.Add(methods, "setFramePacing", SetFramePacing, requiresEnable: true);
        InspectionProtocol.Add(methods, "stepFrame", StepFrame, requiresEnable: true);
        InspectionProtocol.Add(methods, "getRealtime", GetRealtime, requiresEnable: true);
        InspectionProtocol.Add(methods, "getMetrics", GetMetrics, requiresEnable: true);
        InspectionProtocol.Add(methods, "clearHistory", ClearHistory, requiresEnable: true);
    }

    static JsonValue? StartRecording(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        // 投递期间会话可能已停用该域或断开：停用时的撤销已经执行过，迟到的处理器不能再留下录制状态。
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequirePerf(ctx);
        // categories 目前不改变采样内容（帧采样总是完整记录），但校验其形状
        if (ctx.Params["categories"] is { IsNull: false }) _ = ctx.GetStringArray("categories");

        bool screenshots = ctx.GetBoolean("screenshots", false);
        float screenshotScale = 0f;
        if (ctx.Params["screenshotScale"] is { IsNull: false })
        {
            double s = ctx.GetFiniteDouble("screenshotScale");
            if (s < 0.05 || s > 2.0)
                throw DevToolsProtocolException.InvalidParams(
                    "Parameter 'screenshotScale' must be in [0.05, 2.0].", new JsonObject { ["parameter"] = "screenshotScale" });
            screenshotScale = (float)s;
        }
        long screenshotIntervalMs = 0;
        if (ctx.Params["screenshotIntervalMs"] is { IsNull: false })
        {
            screenshotIntervalMs = ctx.GetInt64("screenshotIntervalMs");
            if (screenshotIntervalMs < 0 || screenshotIntervalMs > 60_000)
                throw DevToolsProtocolException.InvalidParams(
                    "Parameter 'screenshotIntervalMs' must be in [0, 60000].", new JsonObject { ["parameter"] = "screenshotIntervalMs" });
        }
        int maxScreenshots = DefaultMaxScreenshots;
        if (ctx.Params["maxScreenshots"] is { IsNull: false })
        {
            long req = ctx.GetInt64("maxScreenshots");
            if (req < 1 || req > MaxAllowedScreenshots)
                throw DevToolsProtocolException.InvalidParams(
                    $"Parameter 'maxScreenshots' must be in [1, {MaxAllowedScreenshots}].", new JsonObject { ["parameter"] = "maxScreenshots" });
            maxScreenshots = (int)req;
        }

        var state = domain.GetState(target);
        lock (domain._gate)
        {
            if (state.Recording && state.RecordingOwner != ctx.Session)
                throw DevToolsProtocolException.InvalidParams("Another session owns this recording.");
            state.RecordingBuffer.Clear();
            state.RecordingScreenshots.Clear();
            state.ScreenshotBytes = 0;
            state.RecordedCount = 0;
            state.CaptureScreenshots = screenshots;
            state.ScreenshotScale = screenshotScale;
            state.ScreenshotIntervalMs = screenshotIntervalMs;
            state.LastScreenshotTimestamp = 0;
            state.MaxScreenshots = maxScreenshots;
            state.Recording = true;
            state.RecordingOwner = ctx.Session;
        }
        return null;
    }

    static JsonValue? StopRecording(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequirePerf(ctx);
        PerfFrameSample[] samples;
        PerfFrameScreenshot[] screenshots;
        long observed = 0;
        lock (domain._gate)
        {
            if (domain._states.TryGetValue(target, out var state))
            {
                if (state.Recording && state.RecordingOwner != ctx.Session)
                    throw DevToolsProtocolException.InvalidParams("Another session owns this recording.");
                samples = state.Recording ? state.RecordingBuffer.ToArray() : Array.Empty<PerfFrameSample>();
                screenshots = state.Recording && state.RecordingScreenshots.Count > 0
                    ? state.RecordingScreenshots.ToArray()
                    : Array.Empty<PerfFrameScreenshot>();
                if (state.Recording)
                {
                    state.Completed = samples;
                    observed = state.CompletedCount = state.RecordedCount;
                    state.CompletedScreenshots = screenshots;
                }
                state.Recording = false;
                state.CaptureScreenshots = false;
                state.RecordingOwner = null;
                state.RecordingBuffer.Clear();
                state.RecordingScreenshots.Clear();
            }
            else
            {
                samples = Array.Empty<PerfFrameSample>();
                screenshots = Array.Empty<PerfFrameScreenshot>();
            }
        }
        // 没有采样时也返回合法的 JSON 数组（"[]"），而不是零长度 blob。
        var result = RecordingJson(samples, observed, screenshots);
        if (ctx.Params["inlineFrames"] is JsonBoolean inline && inline.GetBoolean()) return result;
        return new JsonObject
        {
            ["blobId"] = ctx.AttachBlob(result["frames"]!.ToUtf8Bytes(), "application/json"),
            ["frameCount"] = samples.Length,
            ["summary"] = result["summary"],
            ["observed"] = observed,
            ["truncated"] = observed > samples.Length,
            ["screenshots"] = result["screenshots"],
        };
    }

    static JsonValue? GetRecording(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequirePerf(ctx);
        PerfFrameSample[] samples;
        PerfFrameScreenshot[] screenshots;
        long observed;
        lock (domain._gate)
        {
            if (!domain._states.TryGetValue(target, out var state) || state.Completed is null)
                throw DevToolsProtocolException.InvalidParams("No completed recording for this window.");
            samples = state.Completed;
            observed = state.CompletedCount;
            screenshots = state.CompletedScreenshots ?? Array.Empty<PerfFrameScreenshot>();
        }
        return RecordingJson(samples, observed, screenshots);
    }

    static JsonValue? GetFrameScreenshot(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequirePerf(ctx);
        long? id = ctx.GetOptionalInt64("id");
        long? frameId = ctx.GetOptionalInt64("frameId");
        if (id is null && frameId is null)
            throw DevToolsProtocolException.InvalidParams("Parameter 'id' or 'frameId' is required.");

        PerfFrameScreenshot? found = null;
        lock (domain._gate)
        {
            if (domain._states.TryGetValue(target, out var state))
            {
                if (state.CompletedScreenshots is { } done)
                {
                    for (int i = 0; i < done.Length; i++)
                        if ((id is { } reqId && done[i].Id == reqId) || (id is null && frameId is { } reqFrame && done[i].FrameId == reqFrame))
                        {
                            found = done[i];
                            break;
                        }
                }
                if (found is null)
                {
                    for (int i = 0; i < state.RecordingScreenshots.Count; i++)
                    {
                        var item = state.RecordingScreenshots[i];
                        if ((id is { } reqId && item.Id == reqId) || (id is null && frameId is { } reqFrame && item.FrameId == reqFrame))
                        {
                            found = item;
                            break;
                        }
                    }
                }
            }
        }
        if (found is null)
            throw DevToolsProtocolException.InvalidParams("Frame screenshot not found.");

        return new JsonObject
        {
            ["id"] = found.Id,
            ["frameId"] = found.FrameId,
            ["timestamp"] = found.Timestamp,
            ["width"] = found.Width,
            ["height"] = found.Height,
            ["bytes"] = found.PngBytes.Length,
            ["blobId"] = ctx.AttachBlob(found.PngBytes, "image/png"),
        };
    }

    static JsonValue? GetFramePacing(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var perf = InspectionProtocol.RequirePerf(ctx);
        return PacingJson(perf.GetFramePacing());
    }

    static JsonValue? SetFramePacing(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var target = InspectionProtocol.RequireTarget(ctx);
        var perf = InspectionProtocol.RequirePerf(ctx);

        bool targetFpsSpecified = ctx.Params.ContainsKey("targetFps");
        double? targetFps = null;
        if (targetFpsSpecified && ctx.Params["targetFps"] is { IsNull: false })
        {
            double fps = ctx.GetFiniteDouble("targetFps");
            if (fps < 0.1 || fps > 240.0)
                throw DevToolsProtocolException.InvalidParams(
                    "Parameter 'targetFps' must be in [0.1, 240] or null.", new JsonObject { ["parameter"] = "targetFps" });
            targetFps = fps;
        }

        double? timeScale = null;
        if (ctx.Params["timeScale"] is { IsNull: false })
        {
            double scale = ctx.GetFiniteDouble("timeScale");
            if (scale < 0.01 || scale > 2.0)
                throw DevToolsProtocolException.InvalidParams(
                    "Parameter 'timeScale' must be in [0.01, 2.0].", new JsonObject { ["parameter"] = "timeScale" });
            timeScale = scale;
        }

        bool? paused = null;
        if (ctx.Params["paused"] is { IsNull: false })
            paused = ctx.GetBoolean("paused", false);

        if (!perf.TrySetFramePacing(targetFpsSpecified, targetFps, timeScale, paused, out var current))
            throw new DevToolsProtocolException(DevToolsErrorCodes.NotSupported, "Frame slow-motion pacing is not supported by this target.");

        var state = domain.GetState(target);
        lock (domain._gate)
        {
            bool active = current.Paused || current.TargetFps is not null || Math.Abs(current.TimeScale - 1.0) > 1e-6;
            state.PacingOwner = active ? ctx.Session : null;
        }
        return PacingJson(current);
    }

    static JsonValue? StepFrame(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var perf = InspectionProtocol.RequirePerf(ctx);
        int count = 1;
        if (ctx.Params["count"] is { IsNull: false })
        {
            long req = ctx.GetInt64("count");
            if (req < 1 || req > 60)
                throw DevToolsProtocolException.InvalidParams(
                    "Parameter 'count' must be in [1, 60].", new JsonObject { ["parameter"] = "count" });
            count = (int)req;
        }
        var pacing = perf.GetFramePacing();
        if (pacing.Supported && !pacing.Paused && pacing.TargetFps is null)
            throw DevToolsProtocolException.InvalidParams("Pause rendering or set a target FPS before stepping.");
        var frameId = perf.StepFrame(count);
        if (frameId is null)
            throw new DevToolsProtocolException(DevToolsErrorCodes.NotSupported, "Frame stepping is not supported by this target.");
        return new JsonObject
        {
            ["stepped"] = count,
            ["frameId"] = frameId.Value,
            ["pacing"] = PacingJson(perf.GetFramePacing()),
        };
    }

    static JsonObject RecordingJson(PerfFrameSample[] samples, long observed, PerfFrameScreenshot[] screenshots)
    {
        var array = new JsonArray();
        foreach (var s in samples) array.Add(PerfJson(s, s.Fps));
        var shots = new JsonArray();
        foreach (var shot in screenshots)
        {
            shots.Add(new JsonObject
            {
                ["id"] = shot.Id,
                ["frameId"] = shot.FrameId,
                ["timestamp"] = shot.Timestamp,
                ["width"] = shot.Width,
                ["height"] = shot.Height,
                ["bytes"] = shot.PngBytes.Length,
            });
        }
        var summary = PerfMetricsCalculator.Compute(samples);
        return new JsonObject
        {
            ["frames"] = array,
            ["screenshots"] = shots,
            ["observed"] = observed,
            ["truncated"] = observed > samples.Length,
            ["frameCount"] = samples.Length,
            ["summary"] = new JsonObject
            {
                ["fps"] = InspectionProtocol.NullableDouble(summary.Fps),
                ["avgFrameMs"] = InspectionProtocol.NullableDouble(summary.AvgFrameMs),
                ["p95FrameMs"] = InspectionProtocol.NullableDouble(summary.P95FrameMs),
                ["maxFrameMs"] = InspectionProtocol.NullableDouble(summary.MaxFrameMs),
                ["droppedFrames"] = summary.WindowDroppedFrames,
            },
        };
    }

    static JsonObject PacingJson(PerfFramePacing pacing) => new()
    {
        ["targetFps"] = InspectionProtocol.NullableDouble(pacing.TargetFps),
        ["timeScale"] = pacing.TimeScale,
        ["paused"] = pacing.Paused,
        ["supported"] = pacing.Supported,
    };

    static JsonValue? GetRealtime(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequirePerf(ctx);
        bool enabled = ctx.GetBoolean("enabled", false);
        var state = domain.GetState(target);
        lock (domain._gate)
        {
            state.Realtime = enabled;
            state.RealtimeOwner = enabled ? ctx.Session : null;
            // 关闭实时推送只停止推送；录制仍在进行时不能清空它的缓冲。
            if (!enabled && !state.Recording) state.RecordingBuffer.Clear();
        }
        return null;
    }

    static JsonValue? GetMetrics(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var target = InspectionProtocol.RequireTarget(ctx);
        var perf = InspectionProtocol.RequirePerf(ctx);
        int maxFrames = RecentCapacity;
        if (ctx.Params["maxFrames"] is { IsNull: false })
        {
            long requested = ctx.GetInt64("maxFrames");
            if (requested < 0 || requested > RingCapacity)
                throw DevToolsProtocolException.InvalidParams(
                    $"Parameter 'maxFrames' must be in [0, {RingCapacity}].", new JsonObject { ["parameter"] = "maxFrames" });
            maxFrames = (int)requested;
        }

        PerfFrameSample[] allRecent;
        PerfFrameSample[] returnedFrames;
        bool recording;
        bool realtime;
        long totalFrames;
        long recordedDropped;
        lock (domain._gate)
        {
            if (domain._states.TryGetValue(target, out var state))
            {
                allRecent = state.RecentBuffer.ToArray();
                returnedFrames = maxFrames == allRecent.Length ? allRecent : state.RecentBuffer.TakeLast(maxFrames);
                recording = state.Recording && state.RecordingOwner == ctx.Session;
                realtime = state.Realtime;
                totalFrames = state.TotalFrames;
                recordedDropped = state.TotalDroppedFrames;
            }
            else
            {
                allRecent = Array.Empty<PerfFrameSample>();
                returnedFrames = Array.Empty<PerfFrameSample>();
                recording = false;
                realtime = false;
                totalFrames = 0;
                recordedDropped = 0;
            }
        }

        var summary = PerfMetricsCalculator.Compute(allRecent);
        var last = allRecent.Length > 0 ? allRecent[allRecent.Length - 1] : null;
        double? cpu = perf.SampleCpuUsagePercent() ?? last?.CpuUsagePercent;
        long droppedTotal = perf.GetTotalDroppedFrames() is { } hostDropped ? Math.Max(hostDropped, recordedDropped) : recordedDropped;

        var framesJson = new JsonArray();
        foreach (var s in returnedFrames) framesJson.Add(PerfJson(s, s.Fps));

        return new JsonObject
        {
            ["recording"] = recording,
            ["realtime"] = realtime,
            ["fps"] = InspectionProtocol.NullableDouble(summary.Fps),
            ["avgFrameMs"] = InspectionProtocol.NullableDouble(summary.AvgFrameMs),
            ["p95FrameMs"] = InspectionProtocol.NullableDouble(summary.P95FrameMs),
            ["maxFrameMs"] = InspectionProtocol.NullableDouble(summary.MaxFrameMs),
            ["droppedFrames"] = droppedTotal,
            ["windowDroppedFrames"] = summary.WindowDroppedFrames,
            ["totalFrames"] = totalFrames,
            ["cpuUsagePercent"] = InspectionProtocol.NullableDouble(cpu),
            ["processorCount"] = Math.Max(1, Environment.ProcessorCount),
            ["pacing"] = PacingJson(perf.GetFramePacing()),
            ["lastFrame"] = last is not null ? PerfJson(last, last.Fps ?? summary.Fps) : JsonValue.Null,
            ["recentFrames"] = framesJson,
        };
    }

    static JsonValue? ClearHistory(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequirePerf(ctx);
        lock (domain._gate)
        {
            if (domain._states.TryGetValue(target, out var state))
            {
                state.ClearHistory();
                state.ClearScreenshots();
                state.Completed = null;
                state.CompletedCount = 0;
            }
        }
        return null;
    }

    TargetState GetState(DevToolsTarget target)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(target, out var state)) _states[target] = state = new TargetState();
            return state;
        }
    }

    /// <summary>
    /// 宿主每帧（UI 线程）调用：把最近一帧的采样加入最近帧窗口与录制缓冲；录制启用截图时同步捕获缩略图；
    /// 目标的实时推送开启时发出 <c>Perf.frame</c>。Perf 域没有启用、目标不属于本 Agent 或采样为 null 时什么也不做。
    /// </summary>
    public void NotifyFrame(DevToolsTarget target, PerfFrameSample? sample)
    {
        if (sample is null || !IsEnabled || target.Agent != Agent) return;
        bool realtime;
        double? fps;
        bool captureShot = false;
        float shotScale = 0f;
        lock (_gate)
        {
            if (!_states.TryGetValue(target, out var state))
            {
                if (!IsEnabled) return;
                _states[target] = state = new TargetState();
            }
            state.RecentBuffer.Add(sample);
            state.TotalFrames++;
            if (sample.Dropped) state.TotalDroppedFrames++;
            if (state.Recording)
            {
                state.RecordingBuffer.Add(sample);
                state.RecordedCount++;
                if (state.CaptureScreenshots
                    && (state.ScreenshotIntervalMs <= 0
                        || state.RecordingScreenshots.Count == 0
                        || sample.Timestamp - state.LastScreenshotTimestamp >= state.ScreenshotIntervalMs))
                {
                    captureShot = true;
                    shotScale = state.ScreenshotScale;
                }
            }
            realtime = state.Realtime;
            fps = realtime ? PerfMetricsCalculator.ComputeSlidingFps(state.RecentBuffer) : null;
        }
        if (captureShot && target.Perf is { } perf)
        {
            byte[]? png;
            int width, height;
            try { png = perf.CaptureFrameScreenshot(shotScale, out width, out height); }
            catch (Exception)
            {
                // 后端可能不支持离屏回读。截图失败不能中断应用呈现、帧计时或实时推送。
                png = null;
                width = height = 0;
            }
            if (png is { Length: > 0 and <= MaxScreenshotBytes })
            {
                lock (_gate)
                {
                    if (_states.TryGetValue(target, out var state) && state.Recording && state.CaptureScreenshots)
                    {
                        var shot = new PerfFrameScreenshot
                        {
                            Id = ++state.NextScreenshotId,
                            FrameId = sample.FrameId,
                            Timestamp = sample.Timestamp,
                            Width = width,
                            Height = height,
                            PngBytes = png,
                        };
                        while (state.RecordingScreenshots.Count >= state.MaxScreenshots || state.ScreenshotBytes + png.Length > MaxScreenshotBytes)
                        {
                            state.ScreenshotBytes -= state.RecordingScreenshots[0].PngBytes.Length;
                            state.RecordingScreenshots.RemoveAt(0);
                        }
                        state.ScreenshotBytes += png.Length;
                        state.RecordingScreenshots.Add(shot);
                        state.LastScreenshotTimestamp = sample.Timestamp;
                    }
                }
            }
        }
        if (realtime) Emit("frame", PerfJson(sample, fps), target.Id);
    }

    internal override void SessionDisabledFor(DevToolsSession session)
    {
        List<DevToolsTarget>? resetPacingTargets = null;
        lock (_gate)
        {
            foreach (var kv in _states)
            {
                var s = kv.Value;
                if (s.RealtimeOwner == session) { s.Realtime = false; s.RealtimeOwner = null; }
                if (s.RecordingOwner == session)
                {
                    s.Recording = false;
                    s.CaptureScreenshots = false;
                    s.RecordingOwner = null;
                    s.RecordingScreenshots.Clear();
                }
                if (s.PacingOwner == session)
                {
                    s.PacingOwner = null;
                    (resetPacingTargets ??= new List<DevToolsTarget>()).Add(kv.Key);
                }
                if (!s.Realtime && !s.Recording) s.RecordingBuffer.Clear();
            }
        }
        ResetPacingTargets(resetPacingTargets);
    }

    protected override void OnDisabled()
    {
        List<DevToolsTarget>? resetPacingTargets = null;
        lock (_gate)
        {
            foreach (var kv in _states)
            {
                var s = kv.Value;
                s.Recording = false;
                s.CaptureScreenshots = false;
                s.RecordingOwner = null;
                s.RecordingBuffer.Clear();
                s.ClearScreenshots();
                s.ClearHistory();
                if (s.PacingOwner is not null)
                {
                    s.PacingOwner = null;
                    (resetPacingTargets ??= new List<DevToolsTarget>()).Add(kv.Key);
                }
            }
        }
        ResetPacingTargets(resetPacingTargets);
    }

    void ResetPacingTargets(List<DevToolsTarget>? targets)
    {
        if (targets is null) return;
        foreach (var target in targets) ResetPacing(target);
    }

    void ResetPacing(DevToolsTarget target)
    {
        if (target.Perf is not { } perf) return;
        target.RunOnUIThread(() =>
        {
            // 旧连接的清理可能晚于新连接的设置到达 UI 线程。
            lock (_gate)
                if (_states.TryGetValue(target, out var state) && state.PacingOwner is not null) return;
            perf.TrySetFramePacing(true, null, 1.0, false, out _);
        });
    }

    internal void ForgetTarget(DevToolsTarget target)
    {
        lock (_gate)
            if (!_states.Remove(target, out var state) || state.PacingOwner is null) return;
        ResetPacing(target);
    }

    static JsonObject PerfJson(PerfFrameSample s, double? computedFps) => new()
    {
        ["frameId"] = s.FrameId,
        ["timestamp"] = s.Timestamp,
        ["totalMs"] = InspectionProtocol.NullableDouble(s.ComputeTotalMs()),
        ["fps"] = InspectionProtocol.NullableDouble(computedFps ?? s.Fps),
        ["cpuUsagePercent"] = InspectionProtocol.NullableDouble(s.CpuUsagePercent),
        ["phases"] = new JsonObject
        {
            ["input"] = InspectionProtocol.NullableDouble(s.InputMs),
            ["animate"] = InspectionProtocol.NullableDouble(s.AnimateMs),
            ["build"] = InspectionProtocol.NullableDouble(s.BuildMs),
            ["style"] = InspectionProtocol.NullableDouble(s.StyleMs),
            ["layout"] = InspectionProtocol.NullableDouble(s.LayoutMs),
            ["paint"] = InspectionProtocol.NullableDouble(s.PaintMs),
            ["commit"] = InspectionProtocol.NullableDouble(s.CommitMs),
            ["composite"] = InspectionProtocol.NullableDouble(s.CompositeMs),
            ["raster"] = InspectionProtocol.NullableDouble(s.RasterMs),
            ["present"] = InspectionProtocol.NullableDouble(s.PresentMs),
        },
        ["dirty"] = new JsonObject
        {
            ["components"] = s.Components,
            ["styled"] = s.Styled,
            ["laidOut"] = s.LaidOut,
            ["painted"] = s.Painted,
        },
        ["dropped"] = s.Dropped,
        ["longTasks"] = LongTasksJson(s.LongTasks),
    };

    static JsonValue LongTasksJson(IReadOnlyList<PerfLongTask>? tasks)
    {
        if (tasks is not { Count: > 0 }) return JsonValue.Null;
        var a = new JsonArray();
        foreach (var t in tasks) a.Add(new JsonObject { ["name"] = t.Name, ["ms"] = t.Ms });
        return a;
    }
}
