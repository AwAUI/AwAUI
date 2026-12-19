using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Mobile;
using AwAUI.Platform;
using Foundation;
using UIKit;

namespace AwAUI.iOS;

/// <summary>iOS 原生消息框（<see cref="UIAlertController"/>，Alert 样式）。</summary>
public sealed class IosDialogService : DialogService
{
    readonly IosPlatform _platform;
    readonly IosDispatcher _dispatcher;

    public IosDialogService(IosPlatform platform, IosDispatcher dispatcher)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public override Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var tcs = new TaskCompletionSource<MessageBoxResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action show = () =>
        {
            var presenter = FindPresenter();
            if (presenter is null)
            {
                tcs.TrySetResult(MessageBoxResult.Unsupported);
                return;
            }

            var alert = UIAlertController.Create(options.Title, options.Message, UIAlertControllerStyle.Alert);
            var (labels, results, cancelIndex) = ButtonLayout(options);
            for (int i = 0; i < labels.Length; i++)
            {
                var result = results[i];
                var style = i == cancelIndex ? UIAlertActionStyle.Cancel
                    : i == 0 && options.IsDestructive ? UIAlertActionStyle.Destructive
                    : UIAlertActionStyle.Default;
                var action = UIAlertAction.Create(labels[i], style, _ => tcs.TrySetResult(result));
                alert.AddAction(action);
                // 破坏性操作的默认焦点落在取消按钮上，与 macOS 一致
                if (i == 0 && !options.IsDestructive) alert.PreferredAction = action;
            }

            var registration = cancellationToken.CanBeCanceled
                ? cancellationToken.Register(() => _dispatcher.Post(() =>
                {
                    if (tcs.TrySetCanceled(cancellationToken))
                        alert.DismissViewController(animated: true, completionHandler: null);
                }))
                : default;
            _ = tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);

            presenter.PresentViewController(alert, animated: true, completionHandler: null);
        };

        if (_dispatcher.CheckAccess()) show();
        else _dispatcher.Post(show);
        return tcs.Task;
    }

    /// <summary>
    /// 默认按钮文字跟随 UIKit 自身的本地化（与系统控件一致：应用声明了中文本地化时为「好 / 取消」，只有英文时为 OK / Cancel）。
    /// UIKit 字符串表没有 Yes，是 / 否按 UIKit 选中的语言取内置文字，避免同一对话框混用两种语言。
    /// </summary>
    static (string[] Labels, MessageBoxResult[] Results, int CancelIndex) ButtonLayout(MessageBoxOptions options)
    {
        var uikit = NSBundle.FromClass(new ObjCRuntime.Class(typeof(UIViewController)));
        string ok = uikit.GetLocalizedString("OK", "OK", null).ToString();
        string cancel = uikit.GetLocalizedString("Cancel", "Cancel", null).ToString();
        string? language = uikit.PreferredLocalizations is { Length: > 0 } localizations ? localizations[0] : null;
        var (yes, no) = MobileDialogLayout.YesNoLabels(language);
        return MobileDialogLayout.Buttons(options, ok, cancel, yes, no);
    }

    UIViewController? FindPresenter()
    {
        var vc = _platform.CurrentWindow?.NativeWindow.RootViewController;
        while (vc?.PresentedViewController is { } presented)
            vc = presented;
        return vc;
    }
}
