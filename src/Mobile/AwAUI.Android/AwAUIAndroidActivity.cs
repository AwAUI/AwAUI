using System;
using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Window;
using AwAUI.Platform;

namespace AwAUI.Android;

/// <summary>
/// Android 应用宿主基类（design/24 §2.2）：自动接管 Activity 生命周期、配置变更、系统返回键、
/// 内存压力通知与 SAF 文件选择回调，并将 <see cref="AndroidPlatform"/> 交付给应用。
/// <para>
/// 应用的 <c>MainActivity</c> 继承本类并重写 <see cref="OnAttachPlatform"/>，在其中使用
/// <c>SingleViewApplicationLifetime</c> 或 <c>AwApp.CreateHost</c> 挂载根组件即可。应用通常继承 <c>AwAUI.Android.App</c> 包里的 <c>AwAUIActivity</c>，它在此之上提供构建器、默认渲染器与主题。
/// </para>
/// </summary>
public abstract class AwAUIAndroidActivity : Activity
{
    AndroidPlatform? _platform;
    IDisposable? _session;
    BackInvokedCallback? _backCallback;

    /// <summary>当前 Activity 绑定的 <see cref="AndroidPlatform"/>；在 <see cref="OnCreate"/> 后可用。</summary>
    protected AndroidPlatform? Platform => _platform;

    /// <summary>
    /// 在 <see cref="OnCreate"/> 中由宿主调用，应用在此创建并挂载 UI 根（例如使用
    /// <c>SingleViewApplicationLifetime.Attach</c> 或 <c>AwApp.CreateHost</c>），返回的可释放对象会在
    /// <see cref="OnDestroy"/> 中自动释放。
    /// </summary>
    protected abstract IDisposable? OnAttachPlatform(AndroidPlatform platform, Bundle? savedInstanceState);

    /// <summary>配置窗口外观（默认无标题栏、edge-to-edge 安全区布局与 <see cref="SoftInput.AdjustResize"/>）。</summary>
    protected virtual void ConfigureWindow()
    {
        RequestWindowFeature(WindowFeatures.NoTitle);
        var window = Window;
        if (window is null) return;
#pragma warning disable CA1422 // AdjustResize 在 API 30+ 标记过时，仍用于兼容旧版软键盘尺寸调整
        window.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateUnspecified);
#pragma warning restore CA1422
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && !OperatingSystem.IsAndroidVersionAtLeast(35))
        {
#pragma warning disable CA1422 // API 30-34 启用 edge-to-edge（API 35+ 默认 edge-to-edge）
            window.SetDecorFitsSystemWindows(false);
#pragma warning restore CA1422
        }
        else if (!OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var decor = window.DecorView;
            if (decor is not null)
            {
#pragma warning disable CA1422 // API < 30 edge-to-edge 回退
                decor.SystemUiFlags = SystemUiFlags.LayoutStable
                    | SystemUiFlags.LayoutHideNavigation
                    | SystemUiFlags.LayoutFullscreen;
#pragma warning restore CA1422
            }
        }
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        ConfigureWindow();
        base.OnCreate(savedInstanceState);

        _platform = new AndroidPlatform(this);
        RegisterPredictiveBackCallback();
        _session = OnAttachPlatform(_platform, savedInstanceState);
    }

    protected override void OnStart()
    {
        base.OnStart();
        _platform?.CurrentWindow?.NotifyLifecycle(AppLifecycle.Foreground);
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (_platform?.CurrentWindow is { } window)
        {
            window.NotifyLifecycle(AppLifecycle.Active);
            window.NotifyActivated(true);
            window.RequestFrame();
        }
    }

    protected override void OnPause()
    {
        if (_platform?.CurrentWindow is { } window)
        {
            window.TextInput?.ResetComposition();
            window.NotifyActivated(false);
            window.NotifyLifecycle(AppLifecycle.Inactive);
        }
        base.OnPause();
    }

    protected override void OnStop()
    {
        _platform?.CurrentWindow?.NotifyLifecycle(AppLifecycle.Background);
        base.OnStop();
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        _platform?.CurrentWindow?.NotifyActivated(hasFocus);
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        _platform?.HandleConfigurationChanged(newConfig);
    }

    public override void OnTrimMemory([GeneratedEnum] TrimMemory level)
    {
        base.OnTrimMemory(level);
        if ((int)level >= (int)TrimMemory.RunningModerate)
            _platform?.CurrentWindow?.NotifyMemoryPressure();
    }

    public override void OnLowMemory()
    {
        base.OnLowMemory();
        _platform?.CurrentWindow?.NotifyMemoryPressure();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        _platform?.HandleNewIntent(intent);
    }

    protected override void OnActivityResult(int requestCode, [GeneratedEnum] Result resultCode, Intent? data)
    {
        if (_platform is not null && _platform.HandleActivityResult(requestCode, resultCode, data))
            return;
        base.OnActivityResult(requestCode, resultCode, data);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, [GeneratedEnum] global::Android.Content.PM.Permission[] grantResults)
    {
        if (_platform is not null && _platform.HandleRequestPermissionsResult(requestCode, permissions, grantResults))
            return;
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
    }

#pragma warning disable CA1422 // API < 33 兼容返回键回调
    public override void OnBackPressed()
    {
        if (_platform?.CurrentWindow is { } window && window.HandleBackPressed())
            return;
        base.OnBackPressed();
    }
#pragma warning restore CA1422

    protected override void OnDestroy()
    {
        UnregisterPredictiveBackCallback();
        try
        {
            _session?.Dispose();
        }
        finally
        {
            _session = null;
            _platform?.Dispose();
            _platform = null;
        }
        base.OnDestroy();
    }

    void RegisterPredictiveBackCallback()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        if (_backCallback is not null) return;
        _backCallback = new BackInvokedCallback(this);
        OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(IOnBackInvokedDispatcher.PriorityDefault, _backCallback);
    }

    void UnregisterPredictiveBackCallback()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        if (_backCallback is null) return;
        OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(_backCallback);
        _backCallback.Dispose();
        _backCallback = null;
    }

    sealed class BackInvokedCallback : Java.Lang.Object, IOnBackInvokedCallback
    {
        readonly AwAUIAndroidActivity _owner;
        public BackInvokedCallback(AwAUIAndroidActivity owner) => _owner = owner;
        public void OnBackInvoked() => _owner._platform?.CurrentWindow?.HandleBackPressed();
    }
}
