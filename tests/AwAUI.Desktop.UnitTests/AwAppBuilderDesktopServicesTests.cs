using System;
using System.Collections.Generic;
using System.Threading;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Desktop.UnitTests;

/// <summary>AwAppBuilder 的单实例与外部激活装配（design/59，D94）。</summary>
public class AwAppBuilderDesktopServicesTests
{
    sealed class ProbeApplication(PlatformBackend platform) : Application
    {
        public bool Initialized { get; private set; }
        public AppActivationArgs? InitialActivation { get; private set; }

        public override void Initialize() => Initialized = true;

        public override void OnFrameworkInitializationCompleted()
        {
            // 读取冷启动激活后立即退出：不创建窗口，Start() 直接返回
            InitialActivation = platform.GetService<IAppActivationService>()?.InitialActivation;
            ((DesktopApplicationLifetime)Lifetime!).Shutdown(7);
        }
    }

    [Fact]
    public void Secondary_instance_forwards_arguments_and_exits_without_starting_the_application()
    {
        string appId = "awaui.tests.builder." + Guid.NewGuid().ToString("N");
        using var forwarded = new SemaphoreSlim(0);
        IReadOnlyList<string>? received = null;
        using var primary = SingleInstanceGuard.TryAcquire(appId, onSecondaryInstance: a =>
        {
            received = a.Arguments;
            forwarded.Release();
        });

        var platform = new HeadlessPlatform();
        var app = new ProbeApplication(platform);
        using var builder = AwAppBuilder.Create().UsePlatform(platform).UseSingleInstance(appId);
        int exitCode = builder.RunApplication(app, "myapp://open?id=1");

        Assert.Equal(0, exitCode);
        Assert.False(app.Initialized);
        Assert.True(forwarded.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(["myapp://open?id=1"], received);
    }

    [Fact]
    public void Primary_instance_exposes_command_line_as_initial_activation()
    {
        string appId = "awaui.tests.builder." + Guid.NewGuid().ToString("N");
        var platform = new HeadlessPlatform();
        var app = new ProbeApplication(platform);
        using var builder = AwAppBuilder.Create().UsePlatform(platform).UseSingleInstance(appId);

        int exitCode = builder.RunApplication(app, "--flag", "myapp://deep/link");

        Assert.Equal(7, exitCode);
        Assert.True(app.Initialized);
        Assert.Equal(AppActivationKind.Uri, app.InitialActivation!.Kind);
        Assert.Equal("myapp://deep/link", app.InitialActivation.Uri!.OriginalString);

        // 主实例退出后锁已释放
        using var next = SingleInstanceGuard.TryAcquire(appId);
        Assert.True(next.IsPrimaryInstance);
    }

    /// <summary>初始化期间就有第二个实例启动：此时转发还不能投递到 UI 线程，必须排队。</summary>
    sealed class SecondLaunchApplication(string appId) : Application
    {
        public override void OnFrameworkInitializationCompleted()
        {
            ((DesktopApplicationLifetime)Lifetime!).ShutdownMode = ShutdownMode.OnExplicitShutdown;
            using var secondary = SingleInstanceGuard.TryAcquire(appId, ["--before-ready"]);
        }
    }

    [Fact]
    public void Primary_instance_delivers_forwarded_arguments_on_the_ui_thread()
    {
        string appId = "awaui.tests.builder." + Guid.NewGuid().ToString("N");
        int uiThreadId = Environment.CurrentManagedThreadId;
        var platform = new HeadlessPlatform();
        var app = new SecondLaunchApplication(appId);
        var received = new List<string>();
        bool onUiThread = true;
        void Exit(int code) => ((DesktopApplicationLifetime)app.Lifetime!).Shutdown(code);

        using var builder = AwAppBuilder.Create().UsePlatform(platform).UseSingleInstance(appId, activation =>
        {
            onUiThread &= Environment.CurrentManagedThreadId == uiThreadId;
            received.AddRange(activation.Arguments);
            if (received.Count == 1)
            {
                using var secondary = SingleInstanceGuard.TryAcquire(appId, ["--while-running"]);
            }
            else Exit(0);
        });
        // 转发丢失时以非零退出码结束消息循环，而不是一直等待
        using var watchdog = new Timer(_ => platform.Dispatcher.Post(() => Exit(1)), null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);

        Assert.Equal(0, builder.RunApplication(app));
        Assert.Equal(["--before-ready", "--while-running"], received);
        Assert.True(onUiThread);
    }

    [Fact]
    public void Use_app_id_sets_desktop_services_id_display_name_and_icon_uri()
    {
        DesktopServices.ResetForTesting();
        try
        {
            using var builder = AwAppBuilder.Create()
                .UseAppId("com.example.toastapp", "Toast App", @"C:\ToastApp\icon.png");

            Assert.Equal("com.example.toastapp", DesktopServices.AppId);
            Assert.Equal("Toast App", DesktopServices.AppDisplayName);
            Assert.Equal(@"C:\ToastApp\icon.png", DesktopServices.AppIconUri);
        }
        finally
        {
            DesktopServices.ResetForTesting();
        }
    }
}
