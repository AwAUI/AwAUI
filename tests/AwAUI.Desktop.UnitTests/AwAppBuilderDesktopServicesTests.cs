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
}
