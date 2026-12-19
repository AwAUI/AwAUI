using System;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// <see cref="Application.CreateMainView"/>：同一个应用不按 <see cref="Application.Lifetime"/> 分支，
/// 单视图端直接作为主视图；重写 <see cref="Application.OnFrameworkInitializationCompleted"/> 的旧写法不受影响。
/// </summary>
[Collection("Application")]
public class ApplicationMainViewTests
{
    sealed class ViewApplication : Application
    {
        public int Created { get; private set; }

        protected override Node? CreateMainView()
        {
            Created++;
            return new Div { Id = "main" };
        }
    }

    sealed class LegacyApplication : Application
    {
        protected override Node? CreateMainView() => throw new InvalidOperationException("must not be called");

        public override void OnFrameworkInitializationCompleted() =>
            ((SingleViewApplicationLifetime)Lifetime!).MainView = new Div { Id = "legacy" };
    }

    static SingleViewApplicationLifetime CreateLifetime(SoftwareRenderBackend renderer)
    {
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(new WindowOptions { Size = new Size(200, 100) });
        return new SingleViewApplicationLifetime(window, platform, renderer, new TestTextEngine());
    }

    [Fact]
    public void Single_view_lifetime_mounts_the_main_view()
    {
        using var renderer = new SoftwareRenderBackend();
        var lifetime = CreateLifetime(renderer);
        var app = new ViewApplication();

        using (lifetime.Attach(app))
        {
            Assert.Equal(1, app.Created);
            var view = Assert.IsType<Div>(lifetime.MainView);
            Assert.Equal("main", view.Id);
            Assert.NotNull(lifetime.Host);
        }
    }

    [Fact]
    public void Overriding_OnFrameworkInitializationCompleted_without_base_skips_CreateMainView()
    {
        using var renderer = new SoftwareRenderBackend();
        var lifetime = CreateLifetime(renderer);

        using (lifetime.Attach(new LegacyApplication()))
            Assert.Equal("legacy", Assert.IsType<Div>(lifetime.MainView).Id);
    }

    [Fact]
    public void Main_window_defaults_center_and_keep_explicit_titles()
    {
        var centered = Application.ApplyMainWindowDefaults(new WindowOptions { Title = "Mine" });
        Assert.Equal(WindowStartupLocation.CenterScreen, centered.StartupLocation);
        Assert.Equal("Mine", centered.Title);

        var placed = Application.ApplyMainWindowDefaults(new WindowOptions { Position = new Point(5, 6) });
        Assert.Equal(WindowStartupLocation.Manual, placed.StartupLocation);
    }
}
