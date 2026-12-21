using System;
using System.Collections.Generic;
using System.Reflection;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Desktop.UnitTests;

/// <summary><c>Run&lt;TRoot&gt;()</c>：不写 Application 子类，直接把根节点作为主窗口内容运行。</summary>
[Collection(nameof(RunRootCollection))]
public class AwAppBuilderRunRootTests
{
    /// <summary>根节点构造时记录主窗口，然后在下一轮消息循环里退出。</summary>
    sealed class ProbeRoot : Component
    {
        [ThreadStatic] public static Window? MainWindow;
        [ThreadStatic] public static int Constructed;
        [ThreadStatic] public static PlatformBackend? Backend;

        public ProbeRoot()
        {
            Constructed++;
            var app = Application.Current ?? throw new InvalidOperationException("Root was constructed before the application started.");
            var lifetime = (DesktopApplicationLifetime)app.Lifetime!;
            Backend!.Dispatcher.Post(() =>
            {
                MainWindow = lifetime.MainWindow;
                lifetime.Shutdown(5);
            });
        }

        protected override Node Build() => new TextNode("probe");
    }

    /// <summary>记录首次 Build 与宿主配置回调的相对顺序。</summary>
    sealed class OrderingRoot : Component
    {
        [ThreadStatic] public static List<string>? Calls;

        protected override Node Build()
        {
            Calls?.Add("build");
            return new TextNode("ordering");
        }
    }

    static HeadlessPlatform Reset()
    {
        ProbeRoot.MainWindow = null;
        ProbeRoot.Constructed = 0;
        var platform = new HeadlessPlatform();
        ProbeRoot.Backend = platform;
        return platform;
    }

    [Fact]
    public void CreateHost_runs_configure_callbacks_before_the_first_build()
    {
        var calls = new List<string>();
        OrderingRoot.Calls = calls;
        try
        {
            using var builder = AwAppBuilder.Create()
                .UsePlatform(new HeadlessPlatform())
                .ConfigureHost(_ => calls.Add("host"))
                .ConfigureHost((_, _) => calls.Add("host+context"));

            using var host = builder.CreateHost(new OrderingRoot());

            Assert.Equal(["host", "host+context", "build"], calls);
        }
        finally
        {
            OrderingRoot.Calls = null;
        }
    }

    [Fact]
    public void Root_becomes_the_main_window_content_with_default_window_options()
    {
        using var builder = AwAppBuilder.Create().UsePlatform(Reset());

        int exitCode = builder.Run<ProbeRoot>();

        Assert.Equal(5, exitCode);
        Assert.Equal(1, ProbeRoot.Constructed);
        var window = Assert.IsType<Window>(ProbeRoot.MainWindow);
        Assert.IsType<ProbeRoot>(window.Content);
        Assert.Equal(WindowStartupLocation.CenterScreen, window.Options.StartupLocation);
        Assert.Equal(Assembly.GetEntryAssembly()?.GetName().Name ?? new WindowOptions().Title, window.Options.Title);
    }

    [Fact]
    public void Builder_window_settings_and_the_final_callback_are_applied_in_order()
    {
        using var builder = AwAppBuilder.Create()
            .UsePlatform(Reset())
            .UseWindow(o => { o.Title = "From builder"; o.Size = new(640, 480); });

        builder.Run<ProbeRoot>(configureWindow: o => o.Size = new(320, 240));

        var window = Assert.IsType<Window>(ProbeRoot.MainWindow);
        Assert.Equal("From builder", window.Options.Title);
        Assert.Equal(320, window.Options.Size.Width);
        Assert.Equal(240, window.Options.Size.Height);
    }

    [Fact]
    public void Host_integrations_run_after_the_application_configure_callbacks()
    {
        // 与其他用例互斥（见 RunRootCollection），所以进程级登记不会影响并行测试创建的宿主
        const string name = "test.order";
        var calls = new System.Collections.Generic.List<string>();
        HostIntegrations.Register(name, ctx =>
        {
            Assert.NotNull(ctx.Platform);
            Assert.NotNull(ctx.Renderer);
            Assert.NotNull(ctx.TextEngine);
            calls.Add("integration");
        });
        try
        {
            using var builder = AwAppBuilder.Create()
                .UsePlatform(new HeadlessPlatform())
                .ConfigureHost(_ => calls.Add("host"))
                .ConfigureHost((_, _) => calls.Add("host+context"));
            using var host = builder.CreateHost(new TextNode("hello"));

            Assert.Equal(["host", "host+context", "integration"], calls);
        }
        finally
        {
            HostIntegrations.Unregister(name);
        }
    }

    [Fact]
    public void Host_integration_names_are_unique()
    {
        const string name = "test.unique";
        try
        {
            Assert.True(HostIntegrations.Register(name, _ => { }));
            Assert.False(HostIntegrations.Register(name, _ => { }));
            Assert.Throws<ArgumentException>(() => HostIntegrations.Register(" ", _ => { }));
        }
        finally
        {
            Assert.True(HostIntegrations.Unregister(name));
            Assert.False(HostIntegrations.Unregister(name));
        }
    }

    [Fact]
    public void Explicit_position_keeps_manual_startup_location()
    {
        var options = Application.ApplyMainWindowDefaults(new WindowOptions { Position = new(10, 20) });

        Assert.Equal(WindowStartupLocation.Manual, options.StartupLocation);
    }
}

[CollectionDefinition(nameof(RunRootCollection), DisableParallelization = true)]
public sealed class RunRootCollection;
