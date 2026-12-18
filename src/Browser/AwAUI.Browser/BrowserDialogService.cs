using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Browser.Interop;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary>
/// 浏览器消息框：<c>window.alert</c> / <c>window.confirm</c>（页面级模态，按钮文字由浏览器决定）。
/// 只有「确认 / 取消」两个按钮，<see cref="MessageBoxButtons.YesNoCancel"/> 按「是 / 否」处理。
/// 浏览器阻止对话框（例如沙盒 iframe）时返回 <see cref="MessageBoxResult.Unsupported"/>。
/// </summary>
internal sealed class BrowserDialogService : DialogService
{
    public override Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        string title = options.Title ?? "";
        if (options.Buttons == MessageBoxButtons.Ok)
            return Task.FromResult(BrowserInterop.ShowAlert(title, options.Message) ? MessageBoxResult.Ok : MessageBoxResult.Unsupported);
        int confirmed = BrowserInterop.ShowConfirm(title, options.Message);
        return Task.FromResult(confirmed switch
        {
            1 => options.Buttons == MessageBoxButtons.OkCancel ? MessageBoxResult.Ok : MessageBoxResult.Yes,
            0 => options.Buttons == MessageBoxButtons.OkCancel ? MessageBoxResult.Cancel : MessageBoxResult.No,
            _ => MessageBoxResult.Unsupported,
        });
    }
}
