using System;
using AwAUI.WebView.Linux.Interop;
using AwAUI.X11;

namespace AwAUI.WebView.Linux;

/// <summary>
/// 将 GLib 默认主上下文接入 <see cref="X11Platform"/> 的单次 <c>poll</c> 等待循环（#258）。
/// 与 <c>WaylandGlibPoll</c> 一致，仅依赖 <see cref="WebKitGtkNative"/> 动态解析的 GLib 符号，
/// 避免 12ms 固定轮询带来的空闲唤醒与交互延迟。
/// </summary>
internal sealed unsafe class X11GlibPollSource : X11PollSource
{
    readonly IntPtr _context;
    X11PollDescriptor[] _fds = new X11PollDescriptor[16];
    int _priority;

    public X11GlibPollSource(IntPtr context)
    {
        if (context == IntPtr.Zero) throw new ArgumentException("GLib main context handle cannot be zero.", nameof(context));
        _context = context;
    }

    public override bool Prepare(out X11PollDescriptor[] fds, out int count, out int timeoutMs)
    {
        fds = _fds;
        count = 0;
        timeoutMs = -1;
        if (!WebKitGtkNative.SupportsGlibMainContextPoll) return false;
        if (WebKitGtkNative.g_main_context_acquire(_context) == 0) return false;

        try
        {
            int priority = 0;
            int readyNow = WebKitGtkNative.g_main_context_prepare(_context, &priority);
            _priority = priority;

            while (true)
            {
                int queried;
                int queryTimeout = -1;
                fixed (X11PollDescriptor* p = _fds)
                    queried = WebKitGtkNative.g_main_context_query(_context, priority, &queryTimeout, p, _fds.Length);
                if (queried <= _fds.Length)
                {
                    fds = _fds;
                    count = queried;
                    timeoutMs = readyNow != 0 ? 0 : queryTimeout;
                    return true;
                }
                _fds = new X11PollDescriptor[Math.Max(_fds.Length * 2, queried)];
            }
        }
        catch
        {
            WebKitGtkNative.g_main_context_release(_context);
            throw;
        }
    }

    public override void Complete(ReadOnlySpan<X11PollDescriptor> polledFds, bool polled)
    {
        try
        {
            if (polled)
            {
                bool shouldDispatch;
                fixed (X11PollDescriptor* p = polledFds)
                    shouldDispatch = WebKitGtkNative.g_main_context_check(_context, _priority, p, polledFds.Length) != 0;
                if (shouldDispatch)
                    WebKitGtkNative.g_main_context_dispatch(_context);
            }
        }
        finally
        {
            WebKitGtkNative.g_main_context_release(_context);
        }
    }
}
