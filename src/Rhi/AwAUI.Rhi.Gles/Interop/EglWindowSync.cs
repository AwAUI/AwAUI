using System;
using System.Runtime.InteropServices;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Gles.Interop;

/// <summary>
/// Android 同步窗口的可选 EGL_KHR_fence_sync。句柄属于 EGLDisplay 而不是 Surface，
/// 窗口重建后仍须用原来的 API 回收。它只表示命令完成，不是合成器的呈现 fence。
/// </summary>
internal sealed class EglWindowSync(IntPtr display, EglWindowSync.CreateSync create,
    EglWindowSync.ClientWaitSync wait, EglWindowSync.DestroySync destroy, EglGetErrorDelegate getError,
    EglWindowSync.GetSyncAttrib? getStatus = null, bool batchFrames = false)
{
    const int EGL_SYNC_STATUS_KHR = 0x30F1;
    const int EGL_SIGNALED_KHR = 0x30F2;
    const int EGL_UNSIGNALED_KHR = 0x30F3;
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

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate uint GetSyncAttrib(IntPtr display, IntPtr sync, int attribute, out int value);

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
            ? new(display, c, w, d, egl.GetError, Resolve<GetSyncAttrib>("eglGetSyncAttribKHR"),
                AppContext.TryGetSwitch("AwAUI.Rhi.Gles.BatchAndroidWindowFences", out bool batch) && batch)
            : null;
    }

    bool _disabled;
    GetSyncAttrib? _status = getStatus;
    int _busyFrames;

    // 连续窗口帧才合并完成点。驱动不支持查询、同步失效或最近一次回收仍需等待时逐帧提交。
    internal bool BatchEnabled { get; } = batchFrames;
    internal bool CanBatch => BatchEnabled && !_disabled && _status is not null && _busyFrames == 0;

    internal IntPtr TryCreate(GlesDevice? device)
    {
        if (_disabled) return IntPtr.Zero;
        var fence = create(display, EGL_SYNC_FENCE_KHR, IntPtr.Zero);
        if (fence == IntPtr.Zero) Disable(device);
        return fence;
    }

    internal int Wait(IntPtr fence, bool flush, ulong timeout)
    {
        // 已提交且 flush 的窗口帧通常在回收前就已完成。只读一次 EGL fence 状态，
        // 已完成就不再进入阻塞式等待；不以窗口已呈现或下一帧到来推断完成。
        if (_busyFrames > 0 && !flush && timeout != 0)
            _busyFrames--;
        else if (!flush && _status is { } read)
        {
            if (read(display, fence, EGL_SYNC_STATUS_KHR, out int state) == 0)
            {
                _status = null;
                return EglConstants.EGL_FALSE; // 由提交对象消费错误并安全回退
            }
            if (state == EGL_SIGNALED_KHR) return EGL_CONDITION_SATISFIED_KHR;
            if (state == EGL_UNSIGNALED_KHR && timeout == 0) return EGL_TIMEOUT_EXPIRED_KHR;
            // 偶发积压不等于驱动不支持查询。暂时退回独立 fence 和直接等待，
            // 连续繁忙时每八次阻塞回收最多重新探测一次；零超时轮询不消耗此窗口。
            if (state == EGL_UNSIGNALED_KHR) _busyFrames = 7;
            else _status = null;
        }
        return wait(display, fence, flush ? EGL_SYNC_FLUSH_COMMANDS_BIT_KHR : 0, timeout);
    }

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
