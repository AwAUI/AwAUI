using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Threading;
using static AwAUI.Framebuffer.FramebufferNative;

namespace AwAUI.Framebuffer;

/// <summary>无 X11 / Wayland 的 Linux fbdev 平台，面向单屏全屏嵌入式设备。</summary>
/// <remarks>
/// 本后端不接管或切换 VT。若显示器同时由 fbcon 使用，启动器应在运行期间将活动 VT 托管为
/// KD_GRAPHICS 并在退出后恢复原模式，或在系统侧关闭控制台光标并将日志重定向到其他终端，
/// 避免文本控制台覆盖应用画面。
/// </remarks>
public sealed class FramebufferPlatform : PlatformBackend
{
    readonly FramebufferDispatcher _dispatcher = new();
    readonly List<FramebufferWindow> _windows = new();
    volatile bool _exit;

    public override string Name => "Linux Framebuffer";
    public override IDispatcher Dispatcher => _dispatcher;
    public static bool IsAvailable => OperatingSystem.IsLinux();

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        if (!IsAvailable) throw new PlatformNotSupportedException("The framebuffer backend requires Linux.");
        if (_windows.Count != 0) throw new NotSupportedException("The framebuffer backend supports one fullscreen window.");
        var window = new FramebufferWindow(this, options ?? new WindowOptions());
        _windows.Add(window);
        return window;
    }

    internal void Remove(FramebufferWindow window) => _windows.Remove(window);
    internal void Wake() => _dispatcher.Wake();

    public override void Run()
    {
        _exit = false;
        long interval = Stopwatch.Frequency / 60;
        long nextFrame = 0;
        _dispatcher.BeginRun();
        try
        {
            while (!_exit && (!ExitOnLastWindowClose || _windows.Count != 0))
            {
                _dispatcher.Drain();
                if (_exit) break;
                if (_windows.Count == 0)
                {
                    if (ExitOnLastWindowClose) break;
                    _dispatcher.Poll(500);
                    continue;
                }

                FramebufferWindow window = _windows[0];
                long now = Stopwatch.GetTimestamp();
                if (window.FrameRequested && now >= nextFrame)
                {
                    nextFrame = NextFrameDeadline(nextFrame, now, interval);
                    window.DeliverFrame(FramebufferClock.MonotonicTime());
                }

                // 同步渲染已消耗的时间从本帧预算中扣除。向上取整，避免最后不足 1ms 时忙等。
                int timeout = window.FrameRequested
                    ? (int)Math.Max(0, Math.Ceiling((nextFrame - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency))
                    : 500;
                if (!_exit) window.PollInput(_dispatcher, timeout);
            }
        }
        finally { _dispatcher.EndRun(); }
    }

    // 与 X11 一致，轻微迟到时保持原节拍，空闲或落后一整帧时从本帧开始重新计时。
    internal static long NextFrameDeadline(long due, long now, long interval) =>
        (due == 0 || now - due >= interval ? now : due) + interval;

    public override void Exit()
    {
        _exit = true;
        _dispatcher.Wake();
    }
}

internal sealed unsafe class FramebufferDispatcher : IDispatcher
{
    readonly Queue<Action> _queue = new();
    readonly object _gate = new();
    readonly int _threadId = Environment.CurrentManagedThreadId;
    int _wakeFd = -1;

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;

    public void Post(Action action)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        lock (_gate)
        {
            _queue.Enqueue(action);
            if (_queue.Count == 1) Signal();
        }
    }

    // 描述符仅在 Run 时存在。关闭和跨线程写入共用同一把锁，避免误写已复用的 fd。
    public void BeginRun()
    {
        if (!OperatingSystem.IsLinux()) return;
        lock (_gate) _wakeFd = eventfd(0, O_NONBLOCK | O_CLOEXEC);
    }

    public void EndRun()
    {
        lock (_gate)
        {
            if (_wakeFd >= 0) close(_wakeFd);
            _wakeFd = -1;
        }
    }

    public void Wake()
    {
        lock (_gate) Signal();
    }

    void Signal()
    {
        if (_wakeFd >= 0) _ = eventfd_write(_wakeFd, 1);
    }

    public (short Touch, short Mouse) Poll(int timeout, int touchFd = -1, int mouseFd = -1)
    {
        lock (_gate)
        {
            if (_queue.Count != 0) timeout = 0; // Drain 达到批次上限
        }
        // eventfd 不可用时保留短轮询，避免长时间阻塞后台投递。
        if (_wakeFd < 0)
        {
            timeout = Math.Min(timeout, 16);
            if (touchFd < 0 && mouseFd < 0)
            {
                if (timeout > 0) Thread.Sleep(timeout);
                return default;
            }
        }
        var fds = stackalloc PollFd[3];
        fds[0] = new() { Fd = _wakeFd, Events = POLLIN };
        fds[1] = new() { Fd = touchFd, Events = POLLIN };
        fds[2] = new() { Fd = mouseFd, Events = POLLIN };
        int ready = poll(fds, 3, timeout);
        if (ready <= 0)
        {
            if (ready < 0 && Marshal.GetLastPInvokeError() != 4) Thread.Sleep(5); // EINTR 立即重试，其他错误短退避
            return default;
        }
        if ((fds[0].Revents & POLLIN) != 0) _ = eventfd_read(_wakeFd, out _);
        return (fds[1].Revents, fds[2].Revents);
    }

    public void Drain()
    {
        for (int count = 0; count < 4096; count++)
        {
            Action? action;
            lock (_gate)
            {
                if (_queue.Count == 0) return;
                action = _queue.Dequeue();
            }
            action();
        }
    }
}

internal sealed class FramebufferWindow : WindowImpl
{
    readonly FramebufferPlatform _platform;
    readonly FramebufferSurface _surface;
    FramebufferInputDevice? _touch;
    FramebufferInputDevice? _mouse;
    readonly Action<RawPointerEvent> _dispatch;
    long _nextTouchProbe;
    long _nextMouseProbe;
    CursorShape _shape = CursorShape.Arrow;
    bool _mouseVisible;
    readonly Size _clientSize;
    volatile bool _closed;
    bool _visible;
    int _frameRequested;
    string _title;

    public FramebufferWindow(FramebufferPlatform platform, WindowOptions options)
    {
        _platform = platform;
        _title = options.Title;
        string path = Environment.GetEnvironmentVariable("AWAUI_FRAMEBUFFER_DEVICE") ?? "/dev/fb0";
        bool waitForVsync = string.Equals(Environment.GetEnvironmentVariable("AWAUI_FRAMEBUFFER_WAIT_VSYNC"),
            "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Environment.GetEnvironmentVariable("AWAUI_FRAMEBUFFER_WAIT_VSYNC"),
            "true", StringComparison.OrdinalIgnoreCase);
        _surface = new FramebufferSurface(path, waitForVsync);
        _clientSize = new Size(_surface.Size.Width, _surface.Size.Height);
        _dispatch = DispatchPointer;
        try
        {
            ProbeInputs();
        }
        catch
        {
            _touch?.Dispose();
            _mouse?.Dispose();
            _surface.Dispose();
            throw;
        }
    }

    public override NativeSurface Surface => _surface;
    public override Size ClientSize => _clientSize;
    public override double RenderScale => 1;
    public override bool IsVisible => _visible;
    public override bool IsActive => true;
    public override WindowState WindowState => WindowState.FullScreen;
    public override WindowCapabilities Capabilities => WindowCapabilities.HideWithoutDestroy;
    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Overlay;
    public override ScrollEdgeEffect PreferredScrollEdgeEffect => ScrollEdgeEffect.Overpan;
    internal bool FrameRequested => _visible && Volatile.Read(ref _frameRequested) != 0;

    public override void Show()
    {
        if (_closed) return;
        _visible = true;
        UpdatePointer();
        _surface.SetVisible(true);
        RequestFrame();
    }

    public override void Hide()
    {
        if (_closed || !_visible) return;
        _visible = false;
        _surface.SetVisible(false);
        UpdatePointer();
        // 隐藏后抬起和断开事件不再派发，先结束框架持有的手势和指针捕获。
        _touch?.Touch?.Cancel(CancelPointer);
        if (_mouse?.Mouse is { Buttons: not PointerButtons.None } mouse) mouse.Cancel(CancelPointer);

        void CancelPointer(RawPointerEvent e) => Events?.OnPointer(e);
    }

    public override void SetCursor(CursorShape cursor)
    {
        _shape = cursor;
        UpdatePointer();
    }

    public override void SetTitle(string title) => _title = title ?? string.Empty;

    public override void RequestFrame()
    {
        if (_closed) return;
        if (Interlocked.Exchange(ref _frameRequested, 1) == 0 && !_platform.Dispatcher.CheckAccess())
            _platform.Wake();
    }

    internal void DeliverFrame(TimeSpan timestamp)
    {
        if (_closed || !_visible || Interlocked.Exchange(ref _frameRequested, 0) == 0) return;
        Events?.OnFrame(timestamp);
    }

    void ProbeInputs()
    {
        long now = Environment.TickCount64;
        if (_touch is null && now >= _nextTouchProbe)
        {
            _nextTouchProbe = now + 1500;
            _touch = FramebufferInputDevice.TryOpen(_surface.Size, mouse: false);
        }
        if (_mouse is null && now >= _nextMouseProbe)
        {
            _nextMouseProbe = now + 1500;
            _mouse = FramebufferInputDevice.TryOpen(_surface.Size, mouse: true);
            _mouseVisible = _mouse != null;
            UpdatePointer();
        }
    }

    void DispatchPointer(RawPointerEvent e)
    {
        if (_closed || !_visible) return;
        _mouseVisible = e.Device == PointerType.Mouse && e.Type != RawPointerEventType.Leave;
        Events?.OnPointer(e);
    }

    void UpdatePointer()
    {
        if (_visible && _mouseVisible && _mouse?.Mouse is { } decoder)
            _surface.SetPointer(decoder.Position, _shape, decoder.Buttons != PointerButtons.None);
        else
            _surface.SetPointer(default, CursorShape.None, false);
    }

    internal void PollInput(FramebufferDispatcher dispatcher, int timeout)
    {
        if (_closed) return;
        ProbeInputs();
        var (touchEvents, mouseEvents) = dispatcher.Poll(timeout, _touch?.Descriptor ?? -1, _mouse?.Descriptor ?? -1);
        if (touchEvents == 0 && mouseEvents == 0) return;
        if (_touch is { } touch && !touch.Process(touchEvents, _dispatch))
        {
            _touch = null;
            _nextTouchProbe = Environment.TickCount64 + 500;
            touch.Disconnect(_dispatch);
        }
        if (!_closed && _mouse is { } mouse && !mouse.Process(mouseEvents, _dispatch))
        {
            _mouse = null;
            _nextMouseProbe = Environment.TickCount64 + 500;
            mouse.Disconnect(_dispatch);
        }
        // 高频鼠标一次读取可能包含多个报告，统一更新一次可见页。
        UpdatePointer();
    }

    public override void Close()
    {
        if (_closed) return;
        if (Events?.OnCloseRequested() == false) return;
        _closed = true;
        _visible = false;
        _platform.Remove(this);
        try
        {
            UpdatePointer();
            Events?.OnClosed();
        }
        finally
        {
            _touch?.Dispose();
            _mouse?.Dispose();
            _surface.Dispose();
        }
    }
}
