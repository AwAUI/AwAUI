using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.UI;

/// <summary>临界/欠阻尼弹簧物理参数（design/39 D85）。</summary>
public readonly record struct SpringConfig(float Stiffness, float Damping, float Mass = 1f)
{
    public static SpringConfig Snappy => new(380f, 32f);
    public static SpringConfig Smooth => new(220f, 26f);
    public static SpringConfig Bouncy => new(300f, 18f);
    public static SpringConfig Stiff => new(500f, 38f);
    public static SpringConfig Gentle => new(140f, 20f);
}

/// <summary>内部物理动画目标接收端（不暴露公共接口，遵循 design/11 与 DependencyRulesTests）。</summary>
internal interface IMotionSink
{
    bool IsMotionAlive { get; }
    void OnMotionValue(float value);
    void OnMotionCompleted(bool cancelled);
}

internal enum MotionTrackKind : byte
{
    Spring = 1,
    Decay = 2,
    Tween = 3,
}

/// <summary>单条活跃物理动画轨道（连续值类型结构体，零堆分配顺序扫描）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MotionTrack
{
    public int TrackId;
    public MotionTrackKind Kind;
    public byte Flags;       // bit 0: HasMin, bit 1: HasMax
    public float Value;
    public float Velocity;
    public float Target;
    public float Param1;     // Spring: Stiffness | Decay: Deceleration | Tween: StartValue
    public float Param2;     // Spring: Damping   | Decay: Min          | Tween: Duration
    public float Param3;     // Spring: Mass      | Decay: Max          | Tween: Elapsed
    public float PosEps;
    public float VelEps;
    public IMotionSink Sink;
    public Action? OnComplete;
}

/// <summary>
/// 帧管线内置的 VSync 连续数组物理动画引擎（design/39 D85）。
/// 归属单个 <see cref="UIRoot"/>，在 <c>RenderPipeline.BeginAnimationFrame</c> 统一单遍步进，
/// 飞行期间零托管堆分配、收敛即 O(1) swap-remove、静止时零空转。
/// </summary>
internal sealed class MotionEngine
{
    const byte FlagHasMin = 1 << 0;
    const byte FlagHasMax = 1 << 1;

    readonly UIRoot _root;
    MotionTrack[] _tracks = new MotionTrack[16];
    int _activeCount;
    int _nextTrackId = 1;
    double _lastTickTime = double.NaN;
    bool _ticking;

    public MotionEngine(UIRoot root) => _root = root;

    public bool HasActiveTracks => _activeCount > 0;

    public int ActiveCount => _activeCount;

    public int StartSpring(IMotionSink sink, float from, float velocity, float to, in SpringConfig config, Action? onComplete)
    {
        StopBySink(sink);
        if (_root.PrefersReducedMotion || !float.IsFinite(to) || !float.IsFinite(from))
        {
            sink.OnMotionValue(to);
            sink.OnMotionCompleted(cancelled: false);
            onComplete?.Invoke();
            return 0;
        }
        float span = MathF.Abs(to - from);
        float posEps = MathF.Max(0.002f, span * 0.0005f);
        float velEps = MathF.Max(0.01f, span * 0.005f);
        if (span < posEps && MathF.Abs(velocity) < velEps)
        {
            sink.OnMotionValue(to);
            sink.OnMotionCompleted(cancelled: false);
            onComplete?.Invoke();
            return 0;
        }
        int id = _nextTrackId++;
        if (_nextTrackId <= 0) _nextTrackId = 1;
        ref var t = ref AllocateSlot();
        t.TrackId = id;
        t.Kind = MotionTrackKind.Spring;
        t.Flags = 0;
        t.Value = from;
        t.Velocity = velocity;
        t.Target = to;
        t.Param1 = MathF.Max(1f, config.Stiffness);
        t.Param2 = MathF.Max(0.1f, config.Damping);
        t.Param3 = MathF.Max(0.01f, config.Mass);
        t.PosEps = posEps;
        t.VelEps = velEps;
        t.Sink = sink;
        t.OnComplete = onComplete;
        if (!_ticking) _lastTickTime = CurrentTimeSeconds();
        _root.RequestFrame();
        return id;
    }

    public int StartDecay(IMotionSink sink, float from, float velocity, float deceleration, float? min, float? max, Action? onComplete)
    {
        StopBySink(sink);
        if (_root.PrefersReducedMotion || MathF.Abs(velocity) < 1f)
        {
            float clamped = ClampOpt(from, min, max);
            sink.OnMotionValue(clamped);
            sink.OnMotionCompleted(cancelled: false);
            onComplete?.Invoke();
            return 0;
        }
        int id = _nextTrackId++;
        if (_nextTrackId <= 0) _nextTrackId = 1;
        ref var t = ref AllocateSlot();
        t.TrackId = id;
        t.Kind = MotionTrackKind.Decay;
        t.Flags = (byte)((min.HasValue ? FlagHasMin : 0) | (max.HasValue ? FlagHasMax : 0));
        t.Value = from;
        t.Velocity = velocity;
        t.Target = from;
        t.Param1 = Math.Clamp(deceleration, 0.8f, 0.9999f);
        t.Param2 = min ?? 0f;
        t.Param3 = max ?? 0f;
        t.PosEps = 0.05f;
        t.VelEps = 2f;
        t.Sink = sink;
        t.OnComplete = onComplete;
        if (!_ticking) _lastTickTime = CurrentTimeSeconds();
        _root.RequestFrame();
        return id;
    }

    public int StartTween(IMotionSink sink, float from, float to, float durationSeconds, Action? onComplete)
    {
        StopBySink(sink);
        if (_root.PrefersReducedMotion || durationSeconds <= 0.0001f || MathF.Abs(to - from) < 1e-6f)
        {
            sink.OnMotionValue(to);
            sink.OnMotionCompleted(cancelled: false);
            onComplete?.Invoke();
            return 0;
        }
        int id = _nextTrackId++;
        if (_nextTrackId <= 0) _nextTrackId = 1;
        ref var t = ref AllocateSlot();
        t.TrackId = id;
        t.Kind = MotionTrackKind.Tween;
        t.Flags = 0;
        t.Value = from;
        t.Velocity = 0f;
        t.Target = to;
        t.Param1 = from;
        t.Param2 = durationSeconds;
        t.Param3 = 0f;
        t.PosEps = 0f;
        t.VelEps = 0f;
        t.Sink = sink;
        t.OnComplete = onComplete;
        if (!_ticking) _lastTickTime = CurrentTimeSeconds();
        _root.RequestFrame();
        return id;
    }

    public void StopBySink(IMotionSink sink)
    {
        for (int i = _activeCount - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_tracks[i].Sink, sink))
            {
                RemoveAtSwap(i);
            }
        }
    }

    public bool IsAnimating(IMotionSink sink, out float velocity)
    {
        for (int i = 0; i < _activeCount; i++)
        {
            if (ReferenceEquals(_tracks[i].Sink, sink))
            {
                velocity = _tracks[i].Velocity;
                return true;
            }
        }
        velocity = 0f;
        return false;
    }

    /// <summary>单帧 VSync 推进全部活跃物理轨道（L1 Cache 顺序扫描，0 托管堆分配）。</summary>
    public void Tick(double nowSeconds)
    {
        if (_activeCount == 0)
        {
            _lastTickTime = double.NaN;
            return;
        }
        float dt;
        if (double.IsNaN(_lastTickTime))
        {
            dt = 1f / 60f;
        }
        else
        {
            double delta = nowSeconds - _lastTickTime;
            if (delta <= 0)
            {
                // 同帧重入或时钟未推进：若无时钟（Instant/Test）则按 1/60s 推进，否则等待时钟前进
                if (_root.Clock is null) dt = 1f / 60f;
                else return;
            }
            else
            {
                dt = (float)Math.Clamp(delta, 0.001, 0.05);
            }
        }
        _lastTickTime = nowSeconds;
        bool reduced = _root.PrefersReducedMotion;

        _ticking = true;
        try
        {
            int i = 0;
            while (i < _activeCount)
            {
                ref var t = ref _tracks[i];
                var sink = t.Sink;
                if (sink is null || !sink.IsMotionAlive)
                {
                    RemoveAtSwap(i);
                    continue;
                }

                bool done = false;
                if (reduced)
                {
                    t.Value = t.Kind == MotionTrackKind.Decay ? ClampOpt(t.Value, (t.Flags & FlagHasMin) != 0 ? t.Param2 : null, (t.Flags & FlagHasMax) != 0 ? t.Param3 : null) : t.Target;
                    t.Velocity = 0f;
                    done = true;
                }
                else
                {
                    switch (t.Kind)
                    {
                        case MotionTrackKind.Spring:
                        {
                            // 子步长半隐式欧拉（最多 2ms 子步），高刚度弹簧亦绝对稳定无发散
                            float remaining = dt;
                            float k = t.Param1;
                            float c = t.Param2;
                            float invMass = 1f / t.Param3;
                            float x = t.Value;
                            float v = t.Velocity;
                            float target = t.Target;
                            while (remaining > 0f)
                            {
                                float step = remaining > 0.004f ? 0.004f : remaining;
                                remaining -= step;
                                float acc = (-k * (x - target) - c * v) * invMass;
                                v += acc * step;
                                x += v * step;
                            }
                            t.Value = x;
                            t.Velocity = v;
                            if (MathF.Abs(x - target) < t.PosEps && MathF.Abs(v) < t.VelEps)
                            {
                                t.Value = target;
                                t.Velocity = 0f;
                                done = true;
                            }
                            break;
                        }
                        case MotionTrackKind.Decay:
                        {
                            float decay = MathF.Pow(t.Param1, dt * 1000f);
                            float v = t.Velocity * decay;
                            float x = t.Value + v * dt;
                            if ((t.Flags & FlagHasMin) != 0 && x <= t.Param2)
                            {
                                x = t.Param2;
                                v = 0f;
                                done = true;
                            }
                            else if ((t.Flags & FlagHasMax) != 0 && x >= t.Param3)
                            {
                                x = t.Param3;
                                v = 0f;
                                done = true;
                            }
                            else if (MathF.Abs(v) < t.VelEps)
                            {
                                v = 0f;
                                done = true;
                            }
                            t.Value = x;
                            t.Velocity = v;
                            break;
                        }
                        case MotionTrackKind.Tween:
                        {
                            t.Param3 += dt;
                            float u = Math.Clamp(t.Param3 / t.Param2, 0f, 1f);
                            // Cubic ease-out: 1 - (1 - u)^3
                            float inv = 1f - u;
                            float eased = 1f - inv * inv * inv;
                            t.Value = t.Param1 + (t.Target - t.Param1) * eased;
                            if (u >= 1f)
                            {
                                t.Value = t.Target;
                                done = true;
                            }
                            break;
                        }
                    }
                }

                float finalValue = t.Value;
                var onComplete = done ? t.OnComplete : null;
                if (done)
                {
                    RemoveAtSwap(i);
                }
                else
                {
                    i++;
                }

                sink.OnMotionValue(finalValue);
                if (done)
                {
                    sink.OnMotionCompleted(cancelled: false);
                    onComplete?.Invoke();
                }
            }
        }
        finally
        {
            _ticking = false;
            if (_activeCount == 0) _lastTickTime = double.NaN;
        }
    }

    double CurrentTimeSeconds() => _root.Pipeline is RenderPipeline pipeline
        ? pipeline.CurrentAnimationTime()
        : _root.Clock?.Now.TotalSeconds ?? 0.0;

    static float ClampOpt(float v, float? min, float? max)
    {
        if (min.HasValue && v < min.Value) v = min.Value;
        if (max.HasValue && v > max.Value) v = max.Value;
        return v;
    }

    ref MotionTrack AllocateSlot()
    {
        if (_activeCount == _tracks.Length)
            Array.Resize(ref _tracks, _tracks.Length * 2);
        return ref _tracks[_activeCount++];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void RemoveAtSwap(int index)
    {
        int last = --_activeCount;
        if (index != last) _tracks[index] = _tracks[last];
        _tracks[last] = default;
    }
}

/// <summary>
/// 零分配的值类型高频动画控制器（design/39 D85/D86）：
/// 由 <c>[Motion]</c> 源生成器作为伴生属性（如 <c>OffsetXMotion</c>）产出，也可手动包装 <c>MotionSlot</c>。
/// </summary>
public readonly struct MotionHandle
{
    readonly Component? _component;
    readonly int _slot;
    readonly int _slotCount;

    internal MotionHandle(Component component, int slot, int slotCount)
    {
        _component = component;
        _slot = slot;
        _slotCount = slotCount;
    }

    /// <summary>当前是否正在由 <c>MotionEngine</c> 驱动动画。</summary>
    public bool IsAnimating => _component is not null && _component.__IsMotionAnimating(_slot);

    /// <summary>当前速度（静止时为 0）。</summary>
    public float Velocity => _component is not null ? _component.__GetMotionVelocity(_slot) : 0f;

    /// <summary>无依赖读取当前值。</summary>
    public float Peek() => _component is not null ? _component.__PeekMotionSlot(_slot) : 0f;

    /// <summary>以弹簧物理驱动向目标值收敛（VSync 同步，收敛自动停止）。</summary>
    public void SpringTo(float target, SpringConfig? config = null, Action? onComplete = null) =>
        _component?.__StartMotionSpring(_slot, _slotCount, target, config ?? SpringConfig.Snappy, onComplete);

    /// <summary>以惯性衰减驱动滑动（可指定可选边界钳制）。</summary>
    public void Decay(float initialVelocity, float deceleration = 0.998f, float? min = null, float? max = null, Action? onComplete = null) =>
        _component?.__StartMotionDecay(_slot, _slotCount, initialVelocity, deceleration, min, max, onComplete);

    /// <summary>以缓动曲线在指定时长内过渡到目标值。</summary>
    public void TweenTo(float target, float durationSeconds, Action? onComplete = null) =>
        _component?.__StartMotionTween(_slot, _slotCount, target, durationSeconds, onComplete);

    /// <summary>立即停止当前动画并保留当前位置。</summary>
    public void Stop() => _component?.__StopMotionSlot(_slot);
}
