using System;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>
/// Objective-C completion block 的精确内存布局。<see cref="Context"/> 只在 sheet 完成前保存托管句柄；
/// 完成后的待释放 alert 与 sheet window 放在独立的 <see cref="DeferredAlert"/> / <see cref="DeferredWindow"/>，
/// 因此重复回调不可能把原生对象误读成句柄。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MacDialogSheetBlock
{
    public IntPtr Isa;
    public int Flags;
    public int Reserved;
    public IntPtr Invoke;
    public IntPtr Descriptor;
    public IntPtr Context;
    public IntPtr DeferredAlert;
    public IntPtr DeferredWindow;

    public bool TryClaimContext(out IntPtr context)
    {
        context = Interlocked.Exchange(ref Context, IntPtr.Zero);
        return context != IntPtr.Zero;
    }

    public void ArmDeferredCleanup(IntPtr alert, IntPtr sheetWindow)
    {
        DeferredAlert = alert;
        DeferredWindow = sheetWindow;
    }

    public IntPtr TakeDeferredAlert() => Interlocked.Exchange(ref DeferredAlert, IntPtr.Zero);

    public IntPtr TakeDeferredWindow() => Interlocked.Exchange(ref DeferredWindow, IntPtr.Zero);
}

/// <summary>
/// NSAlert sheet 的完成、取消与原生资源所有权协调（纯逻辑，可在非 macOS 上测试）。
/// 完成只发生一次；sheet 路径的 alert / completion block 由调用方投递到下一个主队列轮次释放，
/// 因此迟到的取消回调绝不能再接触已经释放的原生对象。
/// </summary>
internal sealed class MacDialogSheetLifetime
{
    public const long FirstButtonResponse = 1000; // NSAlertFirstButtonReturn
    public const long AbortResponse = -1001;      // NSModalResponseAbort

    public static bool CanUseDeferredSheetBlocks(IntPtr globalBlockIsa, IntPtr dispatchMainQueue, IntPtr dispatchAsyncF) =>
        globalBlockIsa != IntPtr.Zero && dispatchMainQueue != IntPtr.Zero && dispatchAsyncF != IntPtr.Zero;

    readonly IntPtr _alert;
    readonly IntPtr _sheetWindow;
    readonly MessageBoxResult[] _buttons;
    readonly MessageBoxResult _dismissed;
    readonly object _cancellationGate = new();
    CancellationTokenRegistration _cancellation;
    int _completed;

    public MacDialogSheetLifetime(IntPtr alert, IntPtr sheetWindow, MessageBoxResult[] buttons, MessageBoxResult dismissed)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        if (buttons.Length == 0) throw new ArgumentException("At least one dialog button is required.", nameof(buttons));
        _alert = alert;
        _sheetWindow = sheetWindow;
        _buttons = buttons;
        _dismissed = dismissed;
    }

    /// <summary>记录取消注册；若完成已经发生，立即释放该注册，避免长生命周期令牌积累回调节点。</summary>
    public void SetCancellation(CancellationTokenRegistration cancellation)
    {
        lock (_cancellationGate)
        {
            if (Volatile.Read(ref _completed) == 0)
            {
                _cancellation = cancellation;
                return;
            }
        }
        // 使用非阻塞 Unregister 避免在 AppKit 回调栈上等待并发 cts.Cancel()
        cancellation.Unregister();
    }

    /// <summary>只有 sheet 仍未完成且两个原生句柄都由未完成状态保活时，取消回调才能结束 sheet。</summary>
    public bool TryBeginAbort() =>
        Volatile.Read(ref _completed) == 0 && _alert != IntPtr.Zero && _sheetWindow != IntPtr.Zero;

    /// <summary>
    /// 完成 sheet 或 modal 对话框。返回 true 表示本次调用赢得了完成权；重复 / 重入调用不再设置结果，
    /// 也不再安排第二次释放。原生清理总是经 <paramref name="scheduleDeferredRelease"/> 离开当前回调栈。
    /// </summary>
    public bool Complete(long response, IntPtr blockPtr, Action<MessageBoxResult> setResult,
        Action<IntPtr, IntPtr, IntPtr> scheduleDeferredRelease)
    {
        ArgumentNullException.ThrowIfNull(setResult);
        ArgumentNullException.ThrowIfNull(scheduleDeferredRelease);
        if (Interlocked.Exchange(ref _completed, 1) != 0) return false;
        DisposeCancellation();
        try
        {
            setResult(Map(response));
        }
        finally
        {
            scheduleDeferredRelease(_alert, _sheetWindow, blockPtr);
        }
        return true;
    }

    /// <summary>sheet 未能开始（例如原生调用在进入 AppKit 前失败）时使迟到的取消失效；资源由调用方按未开始路径同步回收。</summary>
    public void Abandon()
    {
        if (Interlocked.Exchange(ref _completed, 1) == 0) DisposeCancellation();
    }

    void DisposeCancellation()
    {
        CancellationTokenRegistration cancellation;
        lock (_cancellationGate)
        {
            cancellation = _cancellation;
            _cancellation = default;
        }
        cancellation.Unregister();
    }

    MessageBoxResult Map(long response)
    {
        long index = response - FirstButtonResponse;
        return index >= 0 && index < _buttons.Length ? _buttons[index] : _dismissed;
    }
}
