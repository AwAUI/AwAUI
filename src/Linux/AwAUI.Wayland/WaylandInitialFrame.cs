using System;

namespace AwAUI.Wayland;

/// <summary>Only a successful post-configure buffer commit permits callback pacing.</summary>
internal sealed class WaylandInitialFrame
{
    bool _queued, _drawing;
    int? _retryAt;
    public bool Configured { get; private set; }
    public bool Presented { get; private set; }

    public void Configure() => Configured = true;

    public bool TryQueue()
    {
        if (!Configured || Presented || _queued || _drawing || _retryAt.HasValue) return false;
        _queued = true;
        return true;
    }

    public bool TryBegin()
    {
        if (!_queued || Presented) return false;
        _queued = false;
        _drawing = true;
        return true;
    }

    public void EndAttempt() => _drawing = false;

    // Retry via the display poll timeout, never by spinning inside Dispatcher.Drain().
    public void Retry(int now) => _retryAt = unchecked(now + 16);

    public int PollTimeout(int now, int timeout)
    {
        if (_retryAt is not int deadline) return timeout;
        int remaining = Math.Max(0, unchecked(deadline - now));
        return timeout < 0 ? remaining : Math.Min(timeout, remaining);
    }

    public bool TakeRetry(int now)
    {
        if (_retryAt is not int deadline || unchecked(deadline - now) > 0) return false;
        _retryAt = null;
        return true;
    }

    public void MarkPresented()
    {
        _retryAt = null;
        if (Configured) Presented = true;
    }

    public void Reset()
    {
        Configured = Presented = _queued = _drawing = false;
        _retryAt = null;
    }
}
