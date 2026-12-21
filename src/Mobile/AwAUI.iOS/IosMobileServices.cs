using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Platform;
using CoreGraphics;
using Foundation;
using UIKit;

namespace AwAUI.iOS;

/// <summary>iOS 触觉反馈服务（基于 <see cref="UIImpactFeedbackGenerator"/> / <see cref="UISelectionFeedbackGenerator"/> / <see cref="UINotificationFeedbackGenerator"/>）。</summary>
public sealed class IosHapticsService : IHapticsService, IDisposable
{
    readonly IosPlatform _platform;
    readonly IosDispatcher _dispatcher;
    UIView? _attachedView;
    UIImpactFeedbackGenerator? _lightImpact;
    UIImpactFeedbackGenerator? _mediumImpact;
    UIImpactFeedbackGenerator? _heavyImpact;
    UISelectionFeedbackGenerator? _selection;
    UINotificationFeedbackGenerator? _notification;
    bool _disposed;

    public IosHapticsService(IosPlatform platform, IosDispatcher dispatcher)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void Perform(HapticFeedbackKind kind)
    {
        if (_disposed) return;
        if (_dispatcher.CheckAccess())
            PerformOnMain(kind);
        else
            _dispatcher.Post(() => PerformOnMain(kind));
    }

    void PerformOnMain(HapticFeedbackKind kind)
    {
        if (_disposed) return;
        UIView? currentView = _platform.CurrentWindow?.View;
        if (OperatingSystem.IsIOSVersionAtLeast(17, 5) && !ReferenceEquals(_attachedView, currentView))
        {
            DisposeGenerators();
            _attachedView = currentView;
        }

        switch (kind)
        {
            case HapticFeedbackKind.Light:
                PerformImpact(UIImpactFeedbackStyle.Light);
                break;
            case HapticFeedbackKind.Medium:
                PerformImpact(UIImpactFeedbackStyle.Medium);
                break;
            case HapticFeedbackKind.Heavy:
                PerformImpact(UIImpactFeedbackStyle.Heavy);
                break;
            case HapticFeedbackKind.Selection:
            {
                var gen = GetSelectionGenerator();
                gen.Prepare();
                gen.SelectionChanged();
                break;
            }
            case HapticFeedbackKind.Success:
            {
                var gen = GetNotificationGenerator();
                gen.Prepare();
                gen.NotificationOccurred(UINotificationFeedbackType.Success);
                break;
            }
            case HapticFeedbackKind.Warning:
            {
                var gen = GetNotificationGenerator();
                gen.Prepare();
                gen.NotificationOccurred(UINotificationFeedbackType.Warning);
                break;
            }
            case HapticFeedbackKind.Error:
            {
                var gen = GetNotificationGenerator();
                gen.Prepare();
                gen.NotificationOccurred(UINotificationFeedbackType.Error);
                break;
            }
        }
    }

    void PerformImpact(UIImpactFeedbackStyle style)
    {
        var gen = GetImpactGenerator(style);
        gen.Prepare();
        gen.ImpactOccurred();
    }

    UIImpactFeedbackGenerator GetImpactGenerator(UIImpactFeedbackStyle style)
    {
        ref UIImpactFeedbackGenerator? slot = ref _mediumImpact;
        if (style == UIImpactFeedbackStyle.Light) slot = ref _lightImpact;
        else if (style == UIImpactFeedbackStyle.Heavy) slot = ref _heavyImpact;

        if (slot is null)
        {
            if (OperatingSystem.IsIOSVersionAtLeast(17, 5) && _attachedView is { } view)
            {
                slot = UIImpactFeedbackGenerator.GetFeedbackGenerator(style, view);
            }
            else
            {
#pragma warning disable CA1422 // iOS 15-17.4 回退构造函数
                slot = new UIImpactFeedbackGenerator(style);
#pragma warning restore CA1422
            }
        }
        return slot;
    }

    UISelectionFeedbackGenerator GetSelectionGenerator()
    {
        if (_selection is null)
        {
            _selection = OperatingSystem.IsIOSVersionAtLeast(17, 5) && _attachedView is { } view
                ? UISelectionFeedbackGenerator.GetFeedbackGenerator(view)
                : new UISelectionFeedbackGenerator();
        }
        return _selection;
    }

    UINotificationFeedbackGenerator GetNotificationGenerator()
    {
        if (_notification is null)
        {
            _notification = OperatingSystem.IsIOSVersionAtLeast(17, 5) && _attachedView is { } view
                ? UINotificationFeedbackGenerator.GetFeedbackGenerator(view)
                : new UINotificationFeedbackGenerator();
        }
        return _notification;
    }

    void DisposeGenerators()
    {
        _lightImpact?.Dispose();
        _lightImpact = null;
        _mediumImpact?.Dispose();
        _mediumImpact = null;
        _heavyImpact?.Dispose();
        _heavyImpact = null;
        _selection?.Dispose();
        _selection = null;
        _notification?.Dispose();
        _notification = null;
        _attachedView = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_dispatcher.CheckAccess())
            DisposeGenerators();
        else
            _dispatcher.Post(DisposeGenerators);
    }
}

/// <summary>iOS 系统分享面板服务（<see cref="UIActivityViewController"/>）。</summary>
public sealed class IosShareService : IShareService
{
    readonly IosPlatform _platform;
    readonly IosDispatcher _dispatcher;

    public IosShareService(IosPlatform platform, IosDispatcher dispatcher)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public Task<bool> ShareAsync(ShareRequest request)
    {
        if (request is null || request.IsEmpty)
            return Task.FromResult(false);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action action = () =>
        {
            var presenter = FindPresenter();
            if (presenter is null)
            {
                tcs.TrySetResult(false);
                return;
            }

            var items = BuildItems(request);
            if (items.Length == 0)
            {
                tcs.TrySetResult(false);
                return;
            }

            var activity = new UIActivityViewController(items, applicationActivities: null);
            if (activity.PopoverPresentationController is { } popover && presenter.View is { } view)
            {
                popover.SourceView = view;
                popover.SourceRect = new CGRect(view.Bounds.GetMidX(), view.Bounds.GetMidY(), 1, 1);
                popover.PermittedArrowDirections = 0;
            }
            presenter.PresentViewController(activity, animated: true, completionHandler: () => tcs.TrySetResult(true));
        };

        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
        return tcs.Task;
    }

    static NSObject[] BuildItems(ShareRequest request)
    {
        var items = new List<NSObject>();
        if (!string.IsNullOrEmpty(request.Text))
            items.Add(new NSString(request.Text!));
        if (request.Uri is not null && NSUrl.FromString(request.Uri.AbsoluteUri) is { } nsUri)
            items.Add(nsUri);

        for (int i = 0; i < request.Files.Count; i++)
        {
            var f = request.Files[i];
            if (f is IosStorageFile iosFile)
                items.Add(iosFile.FileUrl);
            else if (!string.IsNullOrWhiteSpace(f.Path) && File.Exists(f.Path))
                items.Add(NSUrl.CreateFileUrl(f.Path, isDir: false, relativeToUrl: null));
        }
        return items.ToArray();
    }

    UIViewController? FindPresenter()
    {
        var vc = _platform.CurrentWindow?.NativeWindow.RootViewController;
        while (vc?.PresentedViewController is { } presented)
            vc = presented;
        return vc;
    }
}

/// <summary>iOS Deep Link / Universal Link / 文件关联唤起服务。</summary>
public sealed class IosAppActivationService : IAppActivationService
{
    AppActivationArgs? _initialActivation;

    public AppActivationArgs? InitialActivation => _initialActivation;
    public event Action<AppActivationArgs>? Activated;

    internal void HandleOpenUrl(NSUrl? url)
    {
        if (url is null) return;
        AppActivationArgs? args;
        if (url.IsFileUrl)
        {
            var file = new IosStorageFile(url, securityScoped: true);
            Uri.TryCreate(url.AbsoluteString, UriKind.Absolute, out var parsed);
            args = new AppActivationArgs(AppActivationKind.File, parsed, new StorageFile[] { file });
        }
        else if (Uri.TryCreate(url.AbsoluteString, UriKind.Absolute, out var uri))
        {
            args = new AppActivationArgs(AppActivationKind.Uri, uri);
        }
        else
        {
            return;
        }

        _initialActivation ??= args;
        Activated?.Invoke(args);
    }

    internal bool HandleUserActivity(NSUserActivity? userActivity)
    {
        if (userActivity?.WebPageUrl is not { } url) return false;
        HandleOpenUrl(url);
        return true;
    }
}

/// <summary>iOS 状态栏前景风格服务（驱动 <see cref="UIViewController.PreferredStatusBarStyle"/>）。</summary>
public sealed class IosSystemBarsService : ISystemBarsService
{
    readonly IosPlatform _platform;
    readonly IosDispatcher _dispatcher;
    SystemBarStyle _statusBarStyle = SystemBarStyle.Default;
    SystemBarStyle _navigationBarStyle = SystemBarStyle.Default;

    public IosSystemBarsService(IosPlatform platform, IosDispatcher dispatcher)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public SystemBarStyle StatusBarStyle => _statusBarStyle;
    public SystemBarStyle NavigationBarStyle => _navigationBarStyle;

    public void SetStatusBarStyle(SystemBarStyle style)
    {
        if (_statusBarStyle == style) return;
        _statusBarStyle = style;
        Action action = () => _platform.CurrentWindow?.UpdateStatusBarAppearance();
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
    }

    public void SetNavigationBarStyle(SystemBarStyle style) => _navigationBarStyle = style;

    internal UIStatusBarStyle ToUIStatusBarStyle() => _statusBarStyle switch
    {
        SystemBarStyle.LightContent => UIStatusBarStyle.LightContent,
        SystemBarStyle.DarkContent => UIStatusBarStyle.DarkContent,
        _ => UIStatusBarStyle.Default,
    };
}
