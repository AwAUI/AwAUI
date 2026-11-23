using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;

namespace AwAUI.Diagnostics.Protocol;

/// <summary>
/// Perf 域（design/20 <c>Render / Perf</c>）：帧性能录制与实时推送。数据源是宿主每帧经
/// <see cref="NotifyFrame"/> 传入的 <see cref="PerfFrameSample"/>（由目标的 <see cref="DevToolsTarget.Perf"/> 生成）。
/// </summary>
/// <remarks>
/// <para><b>方法</b>（都需要 enable）：<c>startRecording({ categories? })</c> 开始录制（清空缓冲）；<c>stopRecording() → { blobId }</c>
/// 停止录制并返回采样数组的 JSON（<c>application/json</c>，形状为 <c>Perf.frame</c> 的数组）；<c>getRealtime({ enabled })</c>
/// 开关实时推送。</para>
/// <para><b>事件</b>（发给启用了 Perf 的会话，带 <c>target</c>）：<c>Perf.frame { frameId, timestamp, phases, dirty, dropped, longTasks? }</c>，
/// 每帧至多一条。UI 根没有调用 <see cref="NotifyFrame"/> 时不产生事件（Perf 域停用时也没有额外开销）。</para>
/// <para><b>缓冲</b>：每个目标保留最近 <see cref="RingCapacity"/> 个采样（环形缓冲，满了丢弃最旧的）。<c>categories</c> 当前接受但不
/// 改变采样内容（帧采样总是包含全部可得阶段）。设置者停用 Perf 或断开时，该目标的录制与实时推送停止。</para>
/// </remarks>
public sealed class PerfDevToolsDomain : DevToolsDomain
{
    /// <summary>每个目标保留的采样数上限。</summary>
    public const int RingCapacity = 2048;

    readonly object _gate = new();
    readonly Dictionary<DevToolsTarget, TargetState> _states = new();

    internal PerfDevToolsDomain() : base("Perf", DiagnosticCategory.Frame, DiagnosticCategory.Paint) { }

    sealed class TargetState
    {
        readonly PerfFrameSample[] _buffer = new PerfFrameSample[RingCapacity];
        int _head;
        int _count;
        public bool Recording;
        public bool Realtime;
        public DevToolsSession? RecordingOwner;
        public DevToolsSession? RealtimeOwner;

        public void Add(PerfFrameSample sample)
        {
            if (_count < RingCapacity)
            {
                _buffer[(_head + _count) % RingCapacity] = sample;
                _count++;
            }
            else
            {
                _buffer[_head] = sample;
                _head = (_head + 1) % RingCapacity;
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
            var result = new PerfFrameSample[_count];
            for (int i = 0; i < _count; i++) result[i] = _buffer[(_head + i) % RingCapacity];
            return result;
        }
    }

    protected override void RegisterMethods(DevToolsMethodTable methods)
    {
        InspectionProtocol.Add(methods, "startRecording", StartRecording, requiresEnable: true);
        InspectionProtocol.Add(methods, "stopRecording", StopRecording, requiresEnable: true);
        InspectionProtocol.Add(methods, "getRealtime", GetRealtime, requiresEnable: true);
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
            state.Clear();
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
        lock (domain._gate)
        {
            if (domain._states.TryGetValue(target, out var state))
            {
                state.Recording = false;
                state.RecordingOwner = null;
                samples = state.ToArray();
                state.Clear();
            }
            else samples = Array.Empty<PerfFrameSample>();
        }
        // 没有采样时也返回合法的 JSON 数组（"[]"），而不是零长度 blob。
        var array = new JsonArray();
        foreach (var s in samples) array.Add(PerfJson(s));
        return new JsonObject { ["blobId"] = ctx.AttachBlob(array.ToUtf8Bytes(), "application/json") };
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
            if (!enabled && !state.Recording) state.Clear();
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
    /// 宿主每帧（UI 线程）调用：把最近一帧的采样加入环形缓冲；目标的实时推送开启时发出 <c>Perf.frame</c>。
    /// Perf 域没有启用、目标不属于本 Agent 或采样为 null 时什么也不做。
    /// </summary>
    public void NotifyFrame(DevToolsTarget target, PerfFrameSample? sample)
    {
        if (sample is null || !IsEnabled || target.Agent != Agent) return;
        bool realtime;
        lock (_gate)
        {
            if (!_states.TryGetValue(target, out var state))
            {
                if (!IsEnabled) return;
                _states[target] = state = new TargetState();
            }
            if (!state.Recording && !state.Realtime) return;
            state.Add(sample);
            realtime = state.Realtime;
        }
        if (realtime) Emit("frame", PerfJson(sample), target.Id);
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
                if (!s.Realtime && !s.Recording) s.Clear();
            }
        }
    }

    internal void ForgetTarget(DevToolsTarget target)
    {
        lock (_gate) _states.Remove(target);
    }

    static JsonObject PerfJson(PerfFrameSample s) => new()
    {
        ["frameId"] = s.FrameId,
        ["timestamp"] = s.Timestamp,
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
