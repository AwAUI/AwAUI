using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Threading;
using Foundation;
using UIKit;
using UniformTypeIdentifiers;
using Clipboard = AwAUI.Platform.Clipboard;

namespace AwAUI.iOS;

/// <summary>
/// iOS 平台后端（design/24 §3）。单根视图模型；主线程调度由 <see cref="NSRunLoop.Main"/> 驱动。
/// </summary>
public sealed class IosPlatform : PlatformBackend, IDisposable
{
    readonly IosDispatcher _dispatcher;
    readonly IosScreens _screens;
    readonly IosClipboard _clipboard;
    readonly IosPlatformSettings _settings;
    readonly IosAppearancePreference _appearance;
    readonly IosReducedMotionPreference _reducedMotion;
    IosWindow? _window;
    bool _disposed;

    public IosPlatform()
    {
        _dispatcher = new IosDispatcher();
        _screens = new IosScreens();
        _clipboard = new IosClipboard(_dispatcher);
        _settings = new IosPlatformSettings();
        _appearance = new IosAppearancePreference();
        _reducedMotion = new IosReducedMotionPreference();
    }

    public override string Name => "iOS";
    public override IDispatcher Dispatcher => _dispatcher;
    public override Clipboard? Clipboard => _clipboard;
    public override Screens? Screens => _screens;

    public override T? GetService<T>() where T : class
    {
        if (typeof(T) == typeof(Clipboard)) return _clipboard as T;
        if (typeof(T) == typeof(Screens)) return _screens as T;
        if (typeof(T) == typeof(PlatformSettings)) return _settings as T;
        if (typeof(T) == typeof(IAppearancePreference)) return _appearance as T;
        if (typeof(T) == typeof(IReducedMotionPreference)) return _reducedMotion as T;
        return null;
    }

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(IosPlatform));
        if (_window is not null)
            throw new InvalidOperationException("iOS backend supports only a single root window.");
        _window = new IosWindow(this, options ?? new WindowOptions());
        return _window;
    }

    /// <summary>iOS 主消息循环由 <see cref="UIApplication.Main"/> 驱动，此方法为空操作。</summary>
    public override void Run() { }

    /// <summary>iOS 无合法强制退出 API，只停止帧钟。</summary>
    public override void Exit() => _window?.StopFrameClock();

    internal IosAppearancePreference Appearance => _appearance;
    internal IosReducedMotionPreference ReducedMotion => _reducedMotion;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _window?.Dispose();
        _window = null;
        _screens.Dispose();
        _reducedMotion.Dispose();
    }
}

/// <summary>基于 <see cref="NSRunLoop.Main"/> 的主线程调度器。</summary>
public sealed class IosDispatcher : IDispatcher
{
    public bool CheckAccess() => NSThread.IsMain;

    public void Post(Action action)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        NSRunLoop.Main.BeginInvokeOnMainThread(action);
    }
}

/// <summary>iOS 显示器集合（<see cref="UIScreen"/>）。</summary>
public sealed class IosScreens : Screens, IDisposable
{
    readonly NSObject _connectObserver;
    readonly NSObject _disconnectObserver;
    readonly NSObject _modeObserver;
    IReadOnlyList<Screen> _all;
    Screen _primary;

    public IosScreens()
    {
        (_all, _primary) = QueryScreens();
        var center = NSNotificationCenter.DefaultCenter;
        _connectObserver = center.AddObserver(UIScreen.DidConnectNotification, _ => Refresh());
        _disconnectObserver = center.AddObserver(UIScreen.DidDisconnectNotification, _ => Refresh());
        _modeObserver = center.AddObserver(UIScreen.ModeDidChangeNotification, _ => Refresh());
    }

    public override IReadOnlyList<Screen> All => _all;
    public override Screen Primary => _primary;

    void Refresh()
    {
        (_all, _primary) = QueryScreens();
        OnChanged();
    }

    static (IReadOnlyList<Screen> All, Screen Primary) QueryScreens()
    {
#pragma warning disable CA1422 // UIScreen.Screens / MainScreen 在多 Scene 下标记过时，作平台统一查询回退
        var uiScreens = UIScreen.Screens;
        var main = UIScreen.MainScreen;
#pragma warning restore CA1422
        var list = new List<Screen>(uiScreens.Length);
        for (int i = 0; i < uiScreens.Length; i++)
        {
            var s = uiScreens[i];
            var b = s.Bounds;
            var rect = new Rect((float)b.X, (float)b.Y, (float)b.Width, (float)b.Height);
            bool isPrimary = ReferenceEquals(s, main) || i == 0;
            list.Add(new Screen($"Screen {i + 1}", rect, rect, (double)s.Scale, isPrimary));
        }
        if (list.Count == 0)
        {
            var fallback = new Rect(0, 0, 390, 844);
            list.Add(new Screen("Main", fallback, fallback, 2.0, isPrimary: true));
        }
        return (list, list[0]);
    }

    public void Dispose()
    {
        var center = NSNotificationCenter.DefaultCenter;
        center.RemoveObserver(_connectObserver);
        center.RemoveObserver(_disconnectObserver);
        center.RemoveObserver(_modeObserver);
    }
}

/// <summary>iOS 系统剪贴板（<see cref="UIPasteboard.General"/>）。</summary>
public sealed class IosClipboard : Clipboard
{
    readonly IosDispatcher _dispatcher;

    public IosClipboard(IosDispatcher dispatcher) => _dispatcher = dispatcher;

    public override Task<string?> GetTextAsync() => RunOnMain(() =>
    {
        var text = UIPasteboard.General.String;
        return text is null ? null : LimitLength(text);
    });

    public override Task<bool> SetTextAsync(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        return RunOnMain(() =>
        {
            UIPasteboard.General.String = LimitLength(text);
            return true;
        });
    }

    public override Task<string?> GetHtmlAsync() => RunOnMain(() =>
    {
        var data = UIPasteboard.General.DataForPasteboardType(UTTypes.Html.Identifier);
        if (data is null) return null;
        var html = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
        return html is null ? null : LimitLength(html);
    });

    public override Task<bool> SetHtmlAsync(string html)
    {
        if (html is null) throw new ArgumentNullException(nameof(html));
        return RunOnMain(() =>
        {
            string limited = LimitLength(html);
            var dict = new NSDictionary(
                new NSString(UTTypes.Html.Identifier), new NSString(limited),
                new NSString(UTTypes.Utf8PlainText.Identifier), new NSString(limited));
            UIPasteboard.General.Items = new[] { dict };
            return true;
        });
    }

    Task<T> RunOnMain<T>(Func<T> func)
    {
        if (_dispatcher.CheckAccess())
            return Task.FromResult(func());
        var tcs = new TaskCompletionSource<T>();
        _dispatcher.Post(() =>
        {
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }
}

/// <summary>iOS 平台设置。</summary>
public sealed class IosPlatformSettings : PlatformSettings
{
    public override double TouchDoubleClickDistance => 16;

    public override PointerCapability PrimaryPointerCapability => PointerCapability.Coarse;

    public override PointerCapability AnyPointerCapability => PointerCapability.Coarse;
}

/// <summary>iOS 深色模式偏好（<see cref="UITraitCollection"/>）。</summary>
public sealed class IosAppearancePreference : IAppearancePreference
{
    bool _prefersDark;

    public IosAppearancePreference()
    {
#pragma warning disable CA1422 // CurrentTraitCollection 在 iOS 17+ 标记过时，初始化读取默认外观
        _prefersDark = UITraitCollection.CurrentTraitCollection.UserInterfaceStyle == UIUserInterfaceStyle.Dark;
#pragma warning restore CA1422
    }

    public bool PrefersDark => _prefersDark;
    public event Action<bool>? PrefersDarkChanged;

    internal void UpdateFromTraitCollection(UITraitCollection? traitCollection)
    {
        if (traitCollection is null) return;
        bool dark = traitCollection.UserInterfaceStyle == UIUserInterfaceStyle.Dark;
        if (dark == _prefersDark) return;
        _prefersDark = dark;
        PrefersDarkChanged?.Invoke(dark);
    }
}

/// <summary>iOS 减少动态效果偏好（<see cref="UIAccessibility.IsReduceMotionEnabled"/>）。</summary>
public sealed class IosReducedMotionPreference : IReducedMotionPreference, IDisposable
{
    readonly NSObject _observer;
    bool _prefersReducedMotion;

    public IosReducedMotionPreference()
    {
        _prefersReducedMotion = UIAccessibility.IsReduceMotionEnabled;
        _observer = NSNotificationCenter.DefaultCenter.AddObserver(
            new NSString("UIAccessibilityReduceMotionStatusDidChangeNotification"),
            _ =>
            {
                bool next = UIAccessibility.IsReduceMotionEnabled;
                if (next == _prefersReducedMotion) return;
                _prefersReducedMotion = next;
                PrefersReducedMotionChanged?.Invoke(next);
            });
    }

    public bool PrefersReducedMotion => _prefersReducedMotion;
    public event Action<bool>? PrefersReducedMotionChanged;

    public void Dispose() => NSNotificationCenter.DefaultCenter.RemoveObserver(_observer);
}
