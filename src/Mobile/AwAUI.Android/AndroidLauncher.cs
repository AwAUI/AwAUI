using System;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using AwAUI.Mobile;
using AwAUI.Platform;
using AndroidUri = Android.Net.Uri;

namespace AwAUI.Android;

/// <summary>
/// Android 系统启动器（design/24 §2.6）：经 <see cref="Intent.ActionView"/> 打开受白名单允许的 URI 或 content:// 文件。
/// </summary>
public sealed class AndroidLauncher : Launcher
{
    readonly Activity _activity;
    readonly AndroidDispatcher _dispatcher;

    public AndroidLauncher(Activity activity, AndroidDispatcher dispatcher)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public override bool CanLaunchUri(Uri? uri) => MobileLauncherValidation.CanLaunchUri(uri);

    public override Task<bool> LaunchUriAsync(Uri uri)
    {
        if (uri is null || !CanLaunchUri(uri))
            return Task.FromResult(false);

        return RunOnMain(() =>
        {
            var androidUri = AndroidUri.Parse(uri.AbsoluteUri);
            if (androidUri is null) return false;
            using var intent = new Intent(Intent.ActionView, androidUri);
            intent.AddCategory(Intent.CategoryBrowsable);
            return TryStartActivity(intent);
        });
    }

    public override Task<bool> LaunchFileAsync(StorageFile file)
    {
        if (file is null) return Task.FromResult(false);

        AndroidUri? uri = null;
        if (file is AndroidStorageFile androidFile)
            uri = androidFile.ContentUri;
        else if (!string.IsNullOrWhiteSpace(file.Path) && file.Path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            uri = AndroidUri.Parse(file.Path);

        if (uri is null) return Task.FromResult(false);

        return RunOnMain(() =>
        {
            string? mime = _activity.ContentResolver?.GetType(uri);
            if (string.IsNullOrWhiteSpace(mime))
                mime = MobileFileTypeMapping.GuessMimeType(file.Name);
            using var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, mime);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            return TryStartActivity(intent);
        });
    }

    bool TryStartActivity(Intent intent)
    {
        try
        {
            _activity.StartActivity(intent);
            return true;
        }
        catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException)
        {
            return false;
        }
    }

    Task<bool> RunOnMain(Func<bool> func)
    {
        if (_dispatcher.CheckAccess())
            return Task.FromResult(func());
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.Post(() =>
        {
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }
}

/// <summary>Android 系统返回键服务（将 <see cref="AndroidWindow.HandleBackPressed"/> 桥接到 <see cref="IBackButtonService"/>）。</summary>
public sealed class AndroidBackButtonService : IBackButtonService
{
    public event Action? BackRequested;

    internal bool HasSubscribers => BackRequested is not null;

    internal bool RaiseBackRequested()
    {
        var handler = BackRequested;
        if (handler is null) return false;
        handler();
        return true;
    }
}
