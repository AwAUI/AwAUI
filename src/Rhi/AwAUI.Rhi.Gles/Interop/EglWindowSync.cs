using System;
using System.Runtime.InteropServices;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Gles.Interop;

/// <summary>
/// Android 同步窗口的可选 EGL_KHR_fence_sync。句柄属于 EGLDisplay 而不是 Surface，
/// 窗口重建后仍须用原来的 API 回收。它只表示命令完成，不是合成器的呈现 fence。
/// </summary>
internal sealed class EglWindowSync(IntPtr display, EglWindowSync.CreateSync create,
    EglWindowSync.ClientWaitSync wait, EglWindowSync.DestroySync destroy, EglGetErrorDelegate getError)
{
    const uint EGL_SYNC_FENCE_KHR = 0x30F9;
    const int EGL_SYNC_FLUSH_COMMANDS_BIT_KHR = 1;
    internal const int EGL_TIMEOUT_EXPIRED_KHR = 0x30F5;
    internal const int EGL_CONDITION_SATISFIED_KHR = 0x30F6;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate IntPtr CreateSync(IntPtr display, uint type, IntPtr attributes);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate int ClientWaitSync(IntPtr display, IntPtr sync, int flags, ulong timeout);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate uint DestroySync(IntPtr display, IntPtr sync);

    internal static EglWindowSync? TryLoad(EglApi egl, IntPtr display)
    {
        T? Resolve<T>(string name) where T : Delegate
        {
            var ptr = egl.GetProcAddress(name);
            if (ptr == IntPtr.Zero) ptr = NativeLibraryLoader.TryGetExport(egl.Handle, name);
            return NativeLibraryLoader.TryGetDelegate<T>(ptr);
        }
        return Resolve<CreateSync>("eglCreateSyncKHR") is { } c
            && Resolve<ClientWaitSync>("eglClientWaitSyncKHR") is { } w
            && Resolve<DestroySync>("eglDestroySyncKHR") is { } d
            ? new(display, c, w, d, egl.GetError) : null;
    }

    bool _disabled;

    internal IntPtr TryCreate(GlesDevice? device)
    {
        if (_disabled) return IntPtr.Zero;
        var fence = create(display, EGL_SYNC_FENCE_KHR, IntPtr.Zero);
        if (fence == IntPtr.Zero) Disable(device);
        return fence;
    }

    internal int Wait(IntPtr fence, bool flush, ulong timeout) =>
        wait(display, fence, flush ? EGL_SYNC_FLUSH_COMMANDS_BIT_KHR : 0, timeout);

    internal void Destroy(IntPtr fence)
    {
        if (destroy(display, fence) == 0) getError();
    }

    internal void Disable(GlesDevice? device, IntPtr failedFence = default)
    {
        _disabled = true;
        int error = getError();
        if (failedFence != IntPtr.Zero) Destroy(failedFence);
        if (error != EglConstants.EGL_CONTEXT_LOST) return;
        device?.MarkLost();
        throw new GpuException("EGL context lost during window synchronization.");
    }
}
