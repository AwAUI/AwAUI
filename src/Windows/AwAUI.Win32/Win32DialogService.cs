using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Win32.Interop;

namespace AwAUI.Win32;

/// <summary>
/// <c>MessageBoxW</c> 消息框。投递到 UI 线程后显示（系统模态循环继续分发本线程消息，窗口照常重绘），
/// 返回的任务在用户关闭后完成。MessageBoxW 不支持自定义按钮文字，<see cref="MessageBoxOptions.ConfirmText"/> /
/// <see cref="MessageBoxOptions.CancelText"/> 被忽略；破坏性操作时默认按钮落在第二个（取消）按钮上。
/// 取消令牌触发时任务以取消结束，系统对话框仍显示到用户关闭为止。
/// </summary>
internal sealed unsafe class Win32DialogService : DialogService
{
    readonly Win32Platform _platform;

    public Win32DialogService(Win32Platform platform) => _platform = platform;

    public override Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource<MessageBoxResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.CanBeCanceled)
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        _platform.Dispatcher.Post(() =>
        {
            try { tcs.TrySetResult(Show(options)); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { tcs.TrySetResult(MessageBoxResult.Unsupported); }
            catch (Exception e) when (e is not OutOfMemoryException) { tcs.TrySetException(e); }
        });
        return tcs.Task;
    }

    static MessageBoxResult Show(MessageBoxOptions options)
    {
        IntPtr owner = (options.Owner as Win32Window)?.Handle ?? IntPtr.Zero;
        if (owner == IntPtr.Zero) owner = User32.GetActiveWindow();
        uint flags = Win32DialogFlags.Compute(options, owner != IntPtr.Zero);
        string title = Sanitize(options.Title);
        string text = Sanitize(options.Message is { Length: > 0 } message ? message : options.Title);
        int result;
        fixed (char* caption = title)
        fixed (char* body = text)
            result = User32.MessageBoxW(owner, body, caption, flags);
        return Win32DialogFlags.MapResult(result, options.Buttons);
    }

    static string Sanitize(string? value) => (value ?? "").Replace('\0', ' ');
}
