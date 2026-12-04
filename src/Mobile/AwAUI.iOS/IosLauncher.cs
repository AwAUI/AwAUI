using System;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Mobile;
using AwAUI.Platform;
using CoreGraphics;
using Foundation;
using UIKit;

namespace AwAUI.iOS;

/// <summary>
/// iOS 系统启动器（design/24 §3.6）：经 <see cref="UIApplication.OpenUrlAsync"/> 打开白名单 URI，
/// 并通过 <see cref="UIActivityViewController"/> 打开 / 分享本地文件。
/// </summary>
public sealed class IosLauncher : Launcher
{
    readonly IosPlatform _platform;
    readonly IosDispatcher _dispatcher;

    public IosLauncher(IosPlatform platform, IosDispatcher dispatcher)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public override bool CanLaunchUri(Uri? uri) => MobileLauncherValidation.CanLaunchUri(uri);

    public override Task<bool> LaunchUriAsync(Uri uri)
    {
        if (uri is null || !CanLaunchUri(uri))
            return Task.FromResult(false);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnMain(async () =>
        {
            try
            {
                var nsUrl = NSUrl.FromString(uri.AbsoluteUri);
                if (nsUrl is null)
                {
                    tcs.TrySetResult(false);
                    return;
                }
                bool opened = await UIApplication.SharedApplication.OpenUrlAsync(nsUrl, new UIApplicationOpenUrlOptions());
                tcs.TrySetResult(opened);
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        });
        return tcs.Task;
    }

    public override Task<bool> LaunchFileAsync(StorageFile file)
    {
        if (file is null) return Task.FromResult(false);

        NSUrl? url = null;
        if (file is IosStorageFile iosFile)
            url = iosFile.FileUrl;
        else if (!string.IsNullOrWhiteSpace(file.Path) && File.Exists(file.Path))
            url = NSUrl.CreateFileUrl(file.Path, isDir: false, relativeToUrl: null);

        if (url is null) return Task.FromResult(false);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnMain(() =>
        {
            var presenter = FindPresenter();
            if (presenter is null)
            {
                tcs.TrySetResult(false);
                return;
            }
            var activity = new UIActivityViewController(new NSObject[] { url }, applicationActivities: null);
            if (activity.PopoverPresentationController is { } popover && presenter.View is { } view)
            {
                popover.SourceView = view;
                popover.SourceRect = new CGRect(view.Bounds.GetMidX(), view.Bounds.GetMidY(), 1, 1);
                popover.PermittedArrowDirections = 0;
            }
            presenter.PresentViewController(activity, animated: true, completionHandler: () => tcs.TrySetResult(true));
        });
        return tcs.Task;
    }

    UIViewController? FindPresenter()
    {
        var vc = _platform.CurrentWindow?.NativeWindow.RootViewController;
        while (vc?.PresentedViewController is { } presented)
            vc = presented;
        return vc;
    }

    void RunOnMain(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
    }
}
