using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Framebuffer;

/// <summary>无 X11 / Wayland 的 Linux fbdev 平台，面向单屏全屏嵌入式设备。</summary>
public sealed class FramebufferPlatform : PlatformBackend
{
    readonly FramebufferDispatcher _dispatcher = new();
    readonly List<FramebufferWindow> _windows = new();
    bool _exit;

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
    internal void Wake() { }

    public override void Run()
    {
        _exit = false;
        long nextFrame = 0;
        while (!_exit && (!ExitOnLastWindowClose || _windows.Count != 0))
        {
            _dispatcher.Drain();
            if (_windows.Count == 0) break;
            FramebufferWindow window = _windows[0];
            long now = Stopwatch.GetTimestamp();
            if (window.FrameRequested && now >= nextFrame)
            {
                window.DeliverFrame(FramebufferClock.MonotonicTime());
                nextFrame = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 60;
            }

            int timeout = window.FrameRequested
                ? Math.Clamp((int)((nextFrame - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency), 0, 16)
                : 16;
            if (!_exit) window.PollInput(timeout);
        }
    }

    public override void Exit()
    {
        _exit = true;
        _dispatcher.Wake();
    }
}

internal sealed class FramebufferDispatcher : IDispatcher
{
    readonly Queue<Action> _queue = new();
    readonly object _gate = new();
    readonly int _threadId = Environment.CurrentManagedThreadId;

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;

    public void Post(Action action)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        lock (_gate) _queue.Enqueue(action);
    }

    public void Wake() { }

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
    long _nextMouseProbe;
    CursorShape _shape = CursorShape.Arrow;
    bool _mouseVisible;
    readonly Size _clientSize;
    bool _closed;
    bool _visible;
    bool _frameRequested;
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
            _touch = FramebufferInputDevice.TryOpen(_surface.Size, mouse: false);
            ProbeMouse();
        }
        catch
        {
            _touch?.Dispose();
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
    internal bool FrameRequested => _visible && _frameRequested;

    public override void Show()
    {
        if (_closed) return;
        _visible = true;
        UpdatePointer();
        RequestFrame();
    }

    public override void Hide()
    {
        if (_closed) return;
        _visible = false;
        UpdatePointer();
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
        _frameRequested = true;
        _platform.Wake();
    }

    internal void DeliverFrame(TimeSpan timestamp)
    {
        if (_closed || !_visible || !_frameRequested) return;
        _frameRequested = false;
        Events?.OnFrame(timestamp);
    }

    void ProbeMouse()
    {
        _nextMouseProbe = Environment.TickCount64 + 1500;
        _mouse = FramebufferInputDevice.TryOpen(_surface.Size, mouse: true);
        _mouseVisible = _mouse != null;
        UpdatePointer();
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

    internal unsafe void PollInput(int timeout)
    {
        if (_closed) return;
        if (_mouse is null && Environment.TickCount64 >= _nextMouseProbe) ProbeMouse();
        var fds = stackalloc FramebufferNative.PollFd[2];
        int count = 0;
        if (_touch is { } touch)
            fds[count++] = new() { Fd = touch.Descriptor, Events = FramebufferNative.POLLIN };
        if (_mouse is { } mouse)
            fds[count++] = new() { Fd = mouse.Descriptor, Events = FramebufferNative.POLLIN };
        if (count == 0)
        {
            if (timeout > 0) Thread.Sleep(timeout);
            return;
        }
        int ready = FramebufferNative.poll(fds, (nuint)count, timeout);
        if (ready <= 0)
        {
            if (ready < 0) Thread.Sleep(5);
            return;
        }
        if (_touch != null && !_touch.Process(fds[0].Revents, _dispatch))
        {
            _touch.Dispose();
            _touch = null;
        }
        if (!_closed && _mouse != null && !_mouse.Process(fds[count - 1].Revents, _dispatch))
        {
            var removed = _mouse;
            _mouse = null;
            removed.Dispose();
            removed.Mouse?.Disconnect(_dispatch);
            _nextMouseProbe = Environment.TickCount64 + 500;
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
