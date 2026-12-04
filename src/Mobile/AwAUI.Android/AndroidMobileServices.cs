using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using AwAUI.Mobile;
using AwAUI.Platform;
using AndroidUri = Android.Net.Uri;

namespace AwAUI.Android;

/// <summary>Android 触觉反馈服务（基于 <see cref="View.PerformHapticFeedback(FeedbackConstants)"/>）。</summary>
public sealed class AndroidHapticsService : IHapticsService
{
    readonly AndroidPlatform _platform;
    readonly Activity _activity;

    public AndroidHapticsService(AndroidPlatform platform, Activity activity)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
    }

    public void Perform(HapticFeedbackKind kind)
    {
        var view = (View?)_platform.CurrentWindow?.View ?? _activity.Window?.DecorView;
        if (view is null) return;

        FeedbackConstants constant = MapFeedbackConstant(kind);
        view.PerformHapticFeedback(constant);
    }

    static FeedbackConstants MapFeedbackConstant(HapticFeedbackKind kind)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            return kind switch
            {
                HapticFeedbackKind.Success => FeedbackConstants.Confirm,
                HapticFeedbackKind.Error => FeedbackConstants.Reject,
                HapticFeedbackKind.Warning => FeedbackConstants.Reject,
                HapticFeedbackKind.Selection => FeedbackConstants.ClockTick,
                HapticFeedbackKind.Heavy => FeedbackConstants.LongPress,
                HapticFeedbackKind.Medium => FeedbackConstants.ContextClick,
                _ => FeedbackConstants.KeyboardTap,
            };
        }

        return kind switch
        {
            HapticFeedbackKind.Heavy => FeedbackConstants.LongPress,
            HapticFeedbackKind.Selection => FeedbackConstants.ClockTick,
            HapticFeedbackKind.Medium => FeedbackConstants.ContextClick,
            _ => FeedbackConstants.KeyboardTap,
        };
    }
}

/// <summary>Android 系统分享面板服务（<see cref="Intent.ActionSend"/> / <c>Intent.CreateChooser</c>）。</summary>
public sealed class AndroidShareService : IShareService
{
    readonly Activity _activity;
    readonly AndroidDispatcher _dispatcher;

    public AndroidShareService(Activity activity, AndroidDispatcher dispatcher)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public Task<bool> ShareAsync(ShareRequest request)
    {
        if (request is null || request.IsEmpty)
            return Task.FromResult(false);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action action = () =>
        {
            try
            {
                tcs.TrySetResult(StartShareIntent(request));
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        };

        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
        return tcs.Task;
    }

    bool StartShareIntent(ShareRequest request)
    {
        var fileUris = new List<AndroidUri>();
        for (int i = 0; i < request.Files.Count; i++)
        {
            var f = request.Files[i];
            if (f is AndroidStorageFile asf)
            {
                fileUris.Add(asf.ContentUri);
            }
            else if (!string.IsNullOrWhiteSpace(f.Path) && f.Path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                var parsed = AndroidUri.Parse(f.Path);
                if (parsed is not null) fileUris.Add(parsed);
            }
        }

        string? combinedText = BuildShareText(request.Text, request.Uri);
        Intent intent;
        if (fileUris.Count > 1)
        {
            intent = new Intent(Intent.ActionSendMultiple);
            intent.SetType("*/*");
            var list = new List<IParcelable>(fileUris.Count);
            for (int i = 0; i < fileUris.Count; i++) list.Add(fileUris[i]);
            intent.PutParcelableArrayListExtra(Intent.ExtraStream, list);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
        }
        else if (fileUris.Count == 1)
        {
            intent = new Intent(Intent.ActionSend);
            string mime = _activity.ContentResolver?.GetType(fileUris[0])
                ?? MobileFileTypeMapping.GuessMimeType(request.Files[0].Name);
            intent.SetType(mime);
            intent.PutExtra(Intent.ExtraStream, fileUris[0]);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
        }
        else
        {
            if (string.IsNullOrEmpty(combinedText)) return false;
            intent = new Intent(Intent.ActionSend);
            intent.SetType("text/plain");
        }

        if (!string.IsNullOrEmpty(request.Title))
            intent.PutExtra(Intent.ExtraSubject, request.Title);
        if (!string.IsNullOrEmpty(combinedText))
            intent.PutExtra(Intent.ExtraText, combinedText);

        using (intent)
        using (var chooser = Intent.CreateChooser(intent, request.Title))
        {
            if (chooser is null) return false;
            try
            {
                _activity.StartActivity(chooser);
                return true;
            }
            catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException)
            {
                return false;
            }
        }
    }

    static string? BuildShareText(string? text, Uri? uri)
    {
        if (!string.IsNullOrEmpty(text) && uri is not null)
            return text + "\n" + uri.AbsoluteUri;
        if (!string.IsNullOrEmpty(text)) return text;
        return uri?.AbsoluteUri;
    }
}

/// <summary>Android Deep Link / 文件关联唤起服务（接收 <c>Activity.Intent</c> 与 <c>OnNewIntent</c>）。</summary>
public sealed class AndroidAppActivationService : IAppActivationService
{
    readonly Activity _activity;
    AppActivationArgs? _initialActivation;

    public AndroidAppActivationService(Activity activity)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _initialActivation = TryParseIntent(activity.Intent);
    }

    public AppActivationArgs? InitialActivation => _initialActivation;
    public event Action<AppActivationArgs>? Activated;

    internal void HandleIntent(Intent? intent)
    {
        var args = TryParseIntent(intent);
        if (args is null) return;
        _initialActivation ??= args;
        Activated?.Invoke(args);
    }

    AppActivationArgs? TryParseIntent(Intent? intent)
    {
        if (intent is null) return null;
        string? action = intent.Action;
        if (!string.Equals(action, Intent.ActionView, StringComparison.Ordinal)
            && !string.Equals(action, Intent.ActionSend, StringComparison.Ordinal))
        {
            return null;
        }

        AndroidUri? androidUri = intent.Data;
        if (androidUri is null) return null;
        string? raw = androidUri.ToString();
        if (string.IsNullOrEmpty(raw)) return null;

        if (raw!.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            var file = new AndroidStorageFile(_activity, androidUri);
            Uri.TryCreate(raw, UriKind.Absolute, out var parsed);
            return new AppActivationArgs(AppActivationKind.File, parsed, new StorageFile[] { file });
        }

        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            return new AppActivationArgs(AppActivationKind.Uri, uri);

        return null;
    }
}

/// <summary>Android 系统状态栏与导航栏前景图标外观服务。</summary>
public sealed class AndroidSystemBarsService : ISystemBarsService
{
    readonly Activity _activity;
    SystemBarStyle _statusBarStyle = SystemBarStyle.Default;
    SystemBarStyle _navigationBarStyle = SystemBarStyle.Default;

    public AndroidSystemBarsService(Activity activity) =>
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));

    public SystemBarStyle StatusBarStyle => _statusBarStyle;
    public SystemBarStyle NavigationBarStyle => _navigationBarStyle;

    public void SetStatusBarStyle(SystemBarStyle style)
    {
        _statusBarStyle = style;
        Apply();
    }

    public void SetNavigationBarStyle(SystemBarStyle style)
    {
        _navigationBarStyle = style;
        Apply();
    }

    internal void Apply()
    {
        var window = _activity.Window;
        var decor = window?.DecorView;
        if (window is null || decor is null) return;

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var controller = window.InsetsController;
            if (controller is null) return;

            const int lightStatus = (int)WindowInsetsControllerAppearance.LightStatusBars;
            const int lightNav = (int)WindowInsetsControllerAppearance.LightNavigationBars;

            if (_statusBarStyle != SystemBarStyle.Default)
            {
                int value = _statusBarStyle == SystemBarStyle.DarkContent ? lightStatus : 0;
                controller.SetSystemBarsAppearance(value, lightStatus);
            }
            if (_navigationBarStyle != SystemBarStyle.Default)
            {
                int value = _navigationBarStyle == SystemBarStyle.DarkContent ? lightNav : 0;
                controller.SetSystemBarsAppearance(value, lightNav);
            }
        }
        else
        {
#pragma warning disable CA1422 // API < 30 回退使用 SystemUiFlags
            var flags = decor.SystemUiFlags;
            if (_statusBarStyle == SystemBarStyle.DarkContent)
                flags |= SystemUiFlags.LightStatusBar;
            else if (_statusBarStyle == SystemBarStyle.LightContent)
                flags &= ~SystemUiFlags.LightStatusBar;

            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                if (_navigationBarStyle == SystemBarStyle.DarkContent)
                    flags |= SystemUiFlags.LightNavigationBar;
                else if (_navigationBarStyle == SystemBarStyle.LightContent)
                    flags &= ~SystemUiFlags.LightNavigationBar;
            }
            decor.SystemUiFlags = flags;
#pragma warning restore CA1422
        }
    }
}
