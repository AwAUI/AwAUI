using System;
using System.Collections.Generic;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUI.Desktop.UnitTests;

/// <summary>
/// <see cref="AppBuilder{TSelf}"/> 的单视图挂载（浏览器 / 移动端入口包共用的路径），用无头平台代替真实的画布与 Activity。
/// 与其他用到 <see cref="AppTheme"/> / <see cref="Application.Current"/> 的用例互斥执行。
/// </summary>
[Collection(nameof(RunRootCollection))]
public class AppBuilderSingleViewTests
{
    /// <summary>测试用的单视图构建器：和入口包一样，平台就绪后创建窗口并调用 AttachSingleView。</summary>
    sealed class TestSingleViewBuilder : AppBuilder<TestSingleViewBuilder>
    {
        public IDisposable Attach<TRoot>(HeadlessPlatform platform, SoftwareRenderBackend renderer) where TRoot : Node, new()
        {
            RunPlatformConfiguration(platform);
            var window = platform.CreateWindow(new WindowOptions { Size = new Size(320, 200) });
            return AttachSingleView(CreateRootApplication<TRoot>(), window, platform, renderer, ["--flag"]);
        }

        public IDisposable AttachApplication(Application application, HeadlessPlatform platform, SoftwareRenderBackend renderer)
        {
            var window = platform.CreateWindow(new WindowOptions { Size = new Size(320, 200) });
            return AttachSingleView(application, window, platform, renderer, null);
        }
    }

    sealed class Page : Component
    {
        protected override Node Build() => new Div { Id = "page" };
    }

    sealed class TitledApplication : Application
    {
        protected override Node? CreateMainView() => new Div { Id = "app-view" };

        protected override void ConfigureMainWindow(WindowOptions options) => options.Size = new Size(333, 222);
    }

    [Fact]
    public void Root_view_is_mounted_with_default_theme_styles_and_callbacks_in_order()
    {
        AppTheme.Use(null);
        var calls = new List<string>();
        var platform = new HeadlessPlatform();
        using var renderer = new SoftwareRenderBackend();
        using var builder = new TestSingleViewBuilder()
            .UseStyleSheet(".x { color: red; }", "builder.css")
            .ConfigurePlatform(p => calls.Add(p == platform ? "platform" : "wrong platform"))
            .ConfigureHost(_ => calls.Add("host"))
            .ConfigureHost((_, ctx) => calls.Add(ctx.Renderer == renderer ? "host+context" : "wrong renderer"));

        using var session = builder.Attach<Page>(platform, renderer);

        Assert.Equal(["platform", "host", "host+context"], calls);
        var app = Assert.IsType<SingleViewApplicationLifetime>(Application.Current!.Lifetime);
        Assert.IsType<Page>(app.MainView);
        Assert.Equal(["--flag"], app.Args);
        var host = app.Host!;
        Assert.Contains(host.Pipeline.StyleEngine.StyleSheets, s => ReferenceEquals(s.Sheet, FluentTheme.StyleSheet));
        Assert.Contains(Application.Current.Styles, s => s.SourceName == "builder.css");
    }

    [Fact]
    public void Single_view_hosts_observe_the_same_application_scroll_physics()
    {
        var platform = new HeadlessPlatform();
        using var renderer = new SoftwareRenderBackend();
        using var builder = new TestSingleViewBuilder().UseScrollPhysics(ScrollPhysics.Elastic);
        using var session = builder.Attach<Page>(platform, renderer);

        var app = Assert.IsType<SingleViewApplicationLifetime>(Application.Current!.Lifetime);
        Assert.Same(ScrollPhysics.Elastic, app.Host!.Pipeline.DefaultScrollPhysics);
    }

    [Fact]
    public void Use_window_options_reach_applications_that_create_their_main_view()
    {
        AppTheme.Use(null);
        var platform = new HeadlessPlatform();
        var app = new TitledApplication();
        using var builder = AwAppBuilder.Create()
            .UsePlatform(platform)
            .UseWindow(o => o.Title = "From builder");
        Window? main = null;
        platform.Dispatcher.Post(() =>
        {
            main = ((DesktopApplicationLifetime)app.Lifetime!).MainWindow;
            ((DesktopApplicationLifetime)app.Lifetime!).Shutdown(0);
        });

        builder.RunApplication(app);

        Assert.NotNull(main);
        Assert.Equal("From builder", main!.Options.Title);
        Assert.Equal(333, main.Options.Size.Width);
        Assert.Equal(WindowStartupLocation.CenterScreen, main.Options.StartupLocation);
        Assert.IsType<Div>(main.Content);
    }
}
