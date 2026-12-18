using System;
using System.Runtime.InteropServices;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

/// <summary>
/// 将可选的 GLib 默认上下文并入 Wayland 的阻塞等待。仅嵌入需要 GLib 的组件时创建。
/// GPollFD 在 Linux 上与 pollfd 布局相同。前两个描述符留给 Wayland 和调度器。
/// </summary>
internal sealed unsafe class WaylandGlibPoll : IDisposable
{
    const string GLib = "libglib-2.0.so.0";
    const int Reserved = 2;
    readonly IntPtr _context = g_main_context_default();
    PollFd[] _fds = new PollFd[16];
    int _count;
    int _priority;
    int _timeout;

    // prepare 与 check 之间必须持有上下文。早退、EINTR 或 Wayland 出错时 using 也会释放它。
    public WaylandGlibPoll? Prepare()
    {
        if (g_main_context_acquire(_context) == 0) return null;
        try
        {
            g_main_context_prepare(_context, out _priority);
            while (true)
            {
                fixed (PollFd* fds = _fds)
                    _count = g_main_context_query(_context, _priority, out _timeout, fds + Reserved, _fds.Length - Reserved);
                if (_count <= _fds.Length - Reserved) return this;
                _fds = new PollFd[Math.Max(_fds.Length * 2, _count + Reserved)];
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int Wait(PollFd* wayland, int timeout)
    {
        if (_timeout >= 0 && (timeout < 0 || _timeout < timeout)) timeout = _timeout;
        fixed (PollFd* fds = _fds)
        {
            fds[0] = wayland[0];
            fds[1] = wayland[1];
            int result = poll(fds, (ulong)(_count + Reserved), timeout);
            wayland[0] = fds[0];
            wayland[1] = fds[1];
            return result;
        }
    }

    public void Dispatch()
    {
        fixed (PollFd* fds = _fds)
            if (g_main_context_check(_context, _priority, fds + Reserved, _count) == 0) return;
        g_main_context_dispatch(_context);
    }

    public void Dispose() => g_main_context_release(_context);

    [DllImport(GLib)] static extern IntPtr g_main_context_default();
    [DllImport(GLib)] static extern int g_main_context_acquire(IntPtr context);
    [DllImport(GLib)] static extern void g_main_context_release(IntPtr context);
    [DllImport(GLib)] static extern int g_main_context_prepare(IntPtr context, out int priority);
    [DllImport(GLib)] static extern int g_main_context_query(IntPtr context, int priority, out int timeout, PollFd* fds, int count);
    [DllImport(GLib)] static extern int g_main_context_check(IntPtr context, int priority, PollFd* fds, int count);
    [DllImport(GLib)] static extern void g_main_context_dispatch(IntPtr context);
}
