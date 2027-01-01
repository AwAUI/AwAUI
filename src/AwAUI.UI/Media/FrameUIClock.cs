using System;
using System.Collections.Generic;

namespace AwAUI.UI;

/// <summary>
/// 根的默认时钟：时间与定时器沿用系统时钟，<see cref="ScheduleFrame"/> 由 <see cref="UIHost"/> 在每个垂直同步帧开始时触发。
/// 线程池定时器再投递回 UI 线程的做法与刷新不同步：到期时刻在两次刷新之间漂移，有的帧推进两次、有的帧一次也没有，并且被限制在约 60 次 / 秒。
/// </summary>
internal sealed class FrameUIClock(UIRoot root, UIClock system) : UIClock
{
    static readonly TimeSpan MaxContinuousVSyncGap = TimeSpan.FromMilliseconds(50);
    static readonly TimeSpan MaxVSyncDrift = TimeSpan.FromMilliseconds(50);

    readonly UIRoot _root = root;
    readonly UIClock _system = system;
    List<Entry> _pending = new();
    List<Entry> _running = new();
    bool _hasFrameNow;
    TimeSpan _frameNow;
    bool _hasLastVSync;
    TimeSpan _lastVSync;
    TimeSpan _lastReportedNow;

    public override TimeSpan Now
    {
        get
        {
            TimeSpan raw = _hasFrameNow ? _frameNow : _system.Now;
            if (raw < _lastReportedNow) raw = _lastReportedNow;
            else _lastReportedNow = raw;
            return raw;
        }
    }

    /// <summary>
    /// 在平台 VSync 驱动的一帧开始时锚定本帧时间：连续节拍（≤50ms）按平台 VSync 间隔推进，
    /// 消除主线程 RunLoop 唤醒抖动在 120Hz 滚动/动画中造成的步长不均（Judder），同时保持与系统时钟同原点且单调不减。
    /// </summary>
    internal void BeginVSyncFrame(TimeSpan platformTimestamp)
    {
        TimeSpan sysNow = _system.Now;
        if (platformTimestamp > TimeSpan.Zero && _hasLastVSync)
        {
            TimeSpan dt = platformTimestamp - _lastVSync;
            if (dt > TimeSpan.Zero && dt <= MaxContinuousVSyncGap)
            {
                TimeSpan candidate = _frameNow + dt;
                TimeSpan drift = candidate - sysNow;
                if (drift < TimeSpan.Zero) drift = -drift;
                if (drift <= MaxVSyncDrift)
                {
                    _frameNow = candidate < _lastReportedNow ? _lastReportedNow : candidate;
                    _lastReportedNow = _frameNow;
                    _lastVSync = platformTimestamp;
                    _hasFrameNow = true;
                    return;
                }
            }
        }
        _frameNow = sysNow < _lastReportedNow ? _lastReportedNow : sysNow;
        _lastReportedNow = _frameNow;
        _lastVSync = platformTimestamp;
        _hasLastVSync = platformTimestamp > TimeSpan.Zero;
        _hasFrameNow = true;
    }

    /// <summary>帧结束：恢复为实时读取系统单调时钟。</summary>
    internal void EndVSyncFrame() => _hasFrameNow = false;

    public override IDisposable Schedule(TimeSpan delay, Action callback) => _system.Schedule(delay, callback);

    public override IDisposable ScheduleFrame(Action callback)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        // 没有宿主就没有帧来触发回调
        if (_root.Host is not { } host) return base.ScheduleFrame(callback);
        var entry = new Entry(callback);
        _pending.Add(entry);
        host.RequestFrame();
        return entry;
    }

    public bool HasPending
    {
        get
        {
            foreach (var e in _pending)
                if (e.Callback is not null) return true;
            return false;
        }
    }

    /// <summary>执行此前登记的回调；执行期间新登记的留到下一帧。</summary>
    public void RunFrameCallbacks()
    {
        if (_pending.Count == 0) return;
        (_pending, _running) = (_running, _pending);
        int next = 0;
        try
        {
            while (next < _running.Count)
            {
                var entry = _running[next++];
                var callback = entry.Callback;
                entry.Callback = null;
                callback?.Invoke();
            }
        }
        finally
        {
            // 某个回调抛出时，其余回调留到下一帧
            for (int i = next; i < _running.Count; i++) _pending.Add(_running[i]);
            _running.Clear();
        }
    }

    sealed class Entry(Action callback) : IDisposable
    {
        public Action? Callback = callback;

        public void Dispose() => Callback = null;
    }
}
