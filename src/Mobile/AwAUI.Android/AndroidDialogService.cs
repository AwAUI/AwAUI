using System;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.Android;

/// <summary>Android 原生消息框（<see cref="AlertDialog"/>）：确认为 Positive 按钮，取消 / 否为 Negative，YesNoCancel 的取消为 Neutral。</summary>
public sealed class AndroidDialogService : DialogService
{
    readonly Activity _activity;
    readonly AndroidDispatcher _dispatcher;

    public AndroidDialogService(Activity activity, AndroidDispatcher dispatcher)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public override Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var tcs = new TaskCompletionSource<MessageBoxResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action show = () =>
        {
            if (_activity.IsFinishing || _activity.IsDestroyed)
            {
                tcs.TrySetResult(MessageBoxResult.Unsupported);
                return;
            }
            try
            {
                Show(options, tcs, cancellationToken);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        };

        if (_dispatcher.CheckAccess()) show();
        else _dispatcher.Post(show);
        return tcs.Task;
    }

    void Show(MessageBoxOptions options, TaskCompletionSource<MessageBoxResult> tcs, CancellationToken cancellationToken)
    {
        var (labels, results, _) = MobileDialogLayout.Buttons(options,
            ok: _activity.GetString(global::Android.Resource.String.Ok),
            cancel: _activity.GetString(global::Android.Resource.String.Cancel),
#pragma warning disable CA1422 // android.R.string.yes / no 已标记过时，但仍是系统本地化的「是 / 否」
            yes: _activity.GetString(global::Android.Resource.String.Yes),
            no: _activity.GetString(global::Android.Resource.String.No));
#pragma warning restore CA1422

        using var builder = new AlertDialog.Builder(_activity);
        builder.SetTitle(options.Title);
        if (!string.IsNullOrEmpty(options.Message)) builder.SetMessage(options.Message);
        if (options.Kind is MessageBoxKind.Warning or MessageBoxKind.Error)
            builder.SetIcon(global::Android.Resource.Drawable.IcDialogAlert);

        builder.SetPositiveButton(labels[0], (_, _) => tcs.TrySetResult(results[0]));
        if (labels.Length > 1) builder.SetNegativeButton(labels[1], (_, _) => tcs.TrySetResult(results[1]));
        if (labels.Length > 2) builder.SetNeutralButton(labels[2], (_, _) => tcs.TrySetResult(results[2]));

        var dialog = builder.Create()!;
        // 返回键 / 点对话框外：有取消按钮时视为取消，只有「确定」时为 None；Dismiss 在按钮回调之后触发，TrySetResult 只取第一次
        var dismissResult = MobileDialogLayout.DismissResult(options);
        dialog.DismissEvent += (_, _) => tcs.TrySetResult(dismissResult);

        var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(() => _dispatcher.Post(() =>
            {
                if (tcs.TrySetCanceled(cancellationToken) && dialog.IsShowing)
                    dialog.Dismiss();
            }))
            : default;
        _ = tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);

        dialog.Show();
        // 破坏性操作：默认焦点放在取消按钮上，避免外接键盘回车直接确认
        if (options.IsDestructive && labels.Length > 1)
            dialog.GetButton((int)DialogButtonType.Negative)?.RequestFocus();
    }
}
