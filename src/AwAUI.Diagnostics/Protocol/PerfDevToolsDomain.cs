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
/// <para><b>方法</b>（都需要 enable）：<c>startRecording({ categories? })</c> 开始录制（清空录制缓冲）；<c>stopRecording() → { blobId }</c>
/// 停止录制并返回采样数组的 JSON（<c>application/json</c>，形状为 <c>Perf.frame</c> 的数组）；<c>getRealtime({ enabled })</c>
/// 开关实时推送；<c>getMetrics({ maxFrames? })</c> 返回实时滑动窗口 FPS、CPU%、平均 / P95 / 最大帧耗时、掉帧累计及最近帧历史；
/// <c>clearHistory()</c> 清空最近帧历史与累计统计。</para>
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
        public bool Recording;
        public long RecordedCount;
        public PerfFrameSample[]? Completed;
        public long CompletedCount;
        public bool Realtime;
        public DevToolsSession? RecordingOwner;
        public DevToolsSession? RealtimeOwner;
        public long TotalFrames;
        public long TotalDroppedFrames;

        public void ClearHistory()
        {
            RecentBuffer.Clear();
            TotalFrames = 0;
            TotalDroppedFrames = 0;
        }
    }

    protected override void RegisterMethods(DevToolsMethodTable methods)
    {
        InspectionProtocol.Add(methods, "startRecording", StartRecording, requiresEnable: true);
        InspectionProtocol.Add(methods, "stopRecording", StopRecording, requiresEnable: true);
        InspectionProtocol.Add(methods, "getRecording", GetRecording, requiresEnable: true);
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
        var state = domain.GetState(target);
        lock (domain._gate)
        {
            if (state.Recording && state.RecordingOwner != ctx.Session)
                throw DevToolsProtocolException.InvalidParams("Another session owns this recording.");
            state.RecordingBuffer.Clear();
            state.RecordedCount = 0;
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
        long observed = 0;
        lock (domain._gate)
        {
            if (domain._states.TryGetValue(target, out var state))
            {
                if (state.Recording && state.RecordingOwner != ctx.Session)
                    throw DevToolsProtocolException.InvalidParams("Another session owns this recording.");
                samples = state.Recording ? state.RecordingBuffer.ToArray() : Array.Empty<PerfFrameSample>();
                if (state.Recording)
                {
                    state.Completed = samples;
                    observed = state.CompletedCount = state.RecordedCount;
                }
                state.Recording = false;
                state.RecordingOwner = null;
                state.RecordingBuffer.Clear();
            }
            else samples = Array.Empty<PerfFrameSample>();
        }
        // 没有采样时也返回合法的 JSON 数组（"[]"），而不是零长度 blob。
        var result = RecordingJson(samples, observed);
        if (ctx.Params["inlineFrames"] is JsonBoolean inline && inline.GetBoolean()) return result;
        return new JsonObject
        {
            ["blobId"] = ctx.AttachBlob(result["frames"]!.ToUtf8Bytes(), "application/json"),
            ["frameCount"] = samples.Length,
            ["summary"] = result["summary"],
            ["observed"] = observed,
            ["truncated"] = observed > samples.Length,
        };
    }

    static JsonValue? GetRecording(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Perf;
        InspectionProtocol.RequireStillEnabled(ctx, domain);
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequirePerf(ctx);
        PerfFrameSample[] samples;
        long observed;
        lock (domain._gate)
        {
            if (!domain._states.TryGetValue(target, out var state) || state.Completed is null)
                throw DevToolsProtocolException.InvalidParams("No completed recording for this window.");
            samples = state.Completed;
            observed = state.CompletedCount;
        }
        return RecordingJson(samples, observed);
    }

    static JsonObject RecordingJson(PerfFrameSample[] samples, long observed)
    {
        var array = new JsonArray();
        foreach (var s in samples) array.Add(PerfJson(s, s.Fps));
        var summary = PerfMetricsCalculator.Compute(samples);
        return new JsonObject
        {
            ["frames"] = array,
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
    /// 宿主每帧（UI 线程）调用：把最近一帧的采样加入最近帧窗口与录制缓冲；目标的实时推送开启时发出 <c>Perf.frame</c>。
    /// Perf 域没有启用、目标不属于本 Agent 或采样为 null 时什么也不做。
    /// </summary>
    public void NotifyFrame(DevToolsTarget target, PerfFrameSample? sample)
    {
        if (sample is null || !IsEnabled || target.Agent != Agent) return;
        bool realtime;
        double? fps;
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
            }
            realtime = state.Realtime;
            fps = realtime ? PerfMetricsCalculator.ComputeSlidingFps(state.RecentBuffer) : null;
        }
        if (realtime) Emit("frame", PerfJson(sample, fps), target.Id);
    }

    internal override void SessionDisabledFor(DevToolsSession session)
    {
        lock (_gate)
        {
            foreach (var kv in _states)
            {
                var s = kv.Value;
                if (s.RealtimeOwner == session) { s.Realtime = false; s.RealtimeOwner = null; }
                if (s.RecordingOwner == session) { s.Recording = false; s.RecordingOwner = null; }
                if (!s.Realtime && !s.Recording) s.RecordingBuffer.Clear();
            }
        }
    }

    protected override void OnDisabled()
    {
        lock (_gate)
        {
            foreach (var kv in _states)
            {
                var s = kv.Value;
                s.RecordingBuffer.Clear();
                s.ClearHistory();
            }
        }
    }

    internal void ForgetTarget(DevToolsTarget target)
    {
        lock (_gate) _states.Remove(target);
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
