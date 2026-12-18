using System;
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
        [ThreadStatic] public static PlatformBackend? Platform;

        public ProbeRoot()
        {
            Constructed++;
            var app = Application.Current ?? throw new InvalidOperationException("Root was constructed before the application started.");
            var lifetime = (DesktopApplicationLifetime)app.Lifetime!;
            Platform!.Dispatcher.Post(() =>
            {
                MainWindow = lifetime.MainWindow;
                lifetime.Shutdown(5);
            });
        }

        protected override Node Build() => new TextNode("probe");
    }

    static HeadlessPlatform Reset()
    {
        ProbeRoot.MainWindow = null;
        ProbeRoot.Constructed = 0;
        var platform = new HeadlessPlatform();
        ProbeRoot.Platform = platform;
        return platform;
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
    public void Explicit_position_keeps_manual_startup_location()
    {
        var configured = new WindowOptions { Position = new(10, 20) };

        var options = AwAppBuilder.CreateMainWindowOptions(configured);

        Assert.Equal(WindowStartupLocation.Manual, options.StartupLocation);
        Assert.NotSame(configured, options);
    }
}

[CollectionDefinition(nameof(RunRootCollection), DisableParallelization = true)]
public sealed class RunRootCollection;
