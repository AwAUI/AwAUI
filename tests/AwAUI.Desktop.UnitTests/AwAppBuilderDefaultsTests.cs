using System;
using System.IO;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUI.Desktop.UnitTests;

/// <summary>
/// AwAppBuilder 的零配置默认值：不写 Use* 调用时，主题与渲染后端按约定装配。
/// <see cref="AppTheme"/> 是进程级状态，所以这些用例放在同一个测试类里顺序执行，并在结束时恢复。
/// </summary>
public class AwAppBuilderDefaultsTests
{
    const string FluentOptIn = "data-aw-fluent";

    [Fact]
    public void Fluent_theme_is_applied_when_no_theme_is_declared()
    {
        AppTheme.Use(null);
        using var builder = AwAppBuilder.Create().UsePlatform(new HeadlessPlatform());
        using var host = builder.CreateHost(new TextNode("hello"));

        Assert.Equal("", host.Root.RootElement.GetAttributeOverride(FluentOptIn));
        Assert.Contains(host.Pipeline.StyleEngine.StyleSheets, s => ReferenceEquals(s.Sheet, FluentTheme.StyleSheet));
    }

    [Fact]
    public void Declared_theme_suppresses_the_default_fluent_theme()
    {
        try
        {
            AppTheme.Use("custom");
            using var builder = AwAppBuilder.Create().UsePlatform(new HeadlessPlatform());
            using var host = builder.CreateHost(new TextNode("hello"));

            Assert.Null(host.Root.RootElement.GetAttributeOverride(FluentOptIn));
            Assert.DoesNotContain(host.Pipeline.StyleEngine.StyleSheets, s => ReferenceEquals(s.Sheet, FluentTheme.StyleSheet));
        }
        finally
        {
            AppTheme.Use(null);
        }
    }

    [Fact]
    public void Explicit_fluent_call_after_the_default_does_not_add_the_sheet_twice()
    {
        AppTheme.Use(null);
        using var builder = AwAppBuilder.Create()
            .UsePlatform(new HeadlessPlatform())
            .ConfigureHost(h => h.UseFluentTheme());
        using var host = builder.CreateHost(new TextNode("hello"));

        int count = 0;
        foreach (var registered in host.Pipeline.StyleEngine.StyleSheets)
            if (ReferenceEquals(registered.Sheet, FluentTheme.StyleSheet)) count++;
        Assert.Equal(1, count);
    }

    [Fact]
    public void Empty_theme_name_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => AppTheme.Use("  "));
    }

    [Fact]
    public void Scroll_physics_is_applied_to_each_host_before_callbacks_and_is_scoped_to_its_builder()
    {
        using var builder = AwAppBuilder.Create()
            .UsePlatform(HeadlessPlatform.CreateClassic())
            .UseScrollPhysics(ScrollPhysics.Elastic)
            .UseScrollPhysics(ScrollPhysics.Stretch)
            .ConfigureHost(h => Assert.Same(ScrollPhysics.Stretch, h.Pipeline.DefaultScrollPhysics));
        using var primary = builder.CreateHost(new Div());
        using var secondary = builder.CreateHost(new Div());
        primary.Pipeline.DefaultScrollPhysics = ScrollPhysics.None;
        Assert.Same(ScrollPhysics.Stretch, secondary.Pipeline.DefaultScrollPhysics);

        using var other = AwAppBuilder.Create().UsePlatform(HeadlessPlatform.CreateClassic());
        using var host = other.CreateHost(new Div());
        Assert.Same(ScrollPhysics.Overpan, host.Pipeline.DefaultScrollPhysics);
        Assert.Throws<ArgumentNullException>(() => other.UseScrollPhysics(null!));
    }

    [Fact]
    public void Explicit_platform_defaults_to_the_software_renderer()
    {
        AppTheme.Use(null);
        RenderBackend? renderer = null;
        using var builder = AwAppBuilder.Create()
            .UsePlatform(new HeadlessPlatform())
            .ConfigureHost((_, ctx) => renderer = ctx.Renderer);
        using var host = builder.CreateHost(new TextNode("hello"));

        Assert.IsType<SoftwareRenderBackend>(renderer);
    }

    [Fact]
    public void Software_renderer_environment_variable_overrides_a_gpu_request()
    {
        string? previous = Environment.GetEnvironmentVariable(AppLaunchOptions.RendererEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(AppLaunchOptions.RendererEnvironmentVariable, "Software");
            Assert.True(AppLaunchOptions.SoftwareRendererRequested);
            using var renderer = DesktopPlatform.CreateRenderer(preferGpu: true);
            Assert.IsType<SoftwareRenderBackend>(renderer);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppLaunchOptions.RendererEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void Launch_options_ignore_arguments_that_were_not_passed()
    {
        Assert.False(AppLaunchOptions.HasArgument("--awaui-test-not-passed"));
        Assert.Throws<ArgumentNullException>(() => AppLaunchOptions.HasArgument(null!));
    }

    [Fact]
    public void UseClientSideWindowDecorations_toggles_wayland_ssd_preference()
    {
        bool previous = DesktopPlatform.PreferWaylandWithoutServerDecorations;
        try
        {
            DesktopPlatform.PreferWaylandWithoutServerDecorations = false;
            using var builder = AwAppBuilder.Create().UsePlatform(new HeadlessPlatform());
            Assert.Same(builder, builder.UseClientSideWindowDecorations());
            Assert.True(DesktopPlatform.PreferWaylandWithoutServerDecorations);

            builder.UseClientSideWindowDecorations(false);
            Assert.False(DesktopPlatform.PreferWaylandWithoutServerDecorations);
        }
        finally
        {
            DesktopPlatform.PreferWaylandWithoutServerDecorations = previous;
        }
    }

    [Fact]
    public void UseFontFile_registers_font_and_maps_default_sans_before_first_frame()
    {
        AppTheme.Use(null);
        string fontPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "TestFiles", "Fonts", "Abel-Regular.ttf"));
        Assert.True(File.Exists(fontPath), $"Missing test font at {fontPath}");

        using var builder = AwAppBuilder.Create()
            .UsePlatform(new HeadlessPlatform())
            .UseFontFile(fontPath, setAsDefaultSans: true);
        using var host = builder.CreateHost(new TextNode("hello"));

        var fonts = Assert.IsAssignableFrom<FontCollection>(host.Root.TextEngine!.Fonts);
        Assert.Contains("Abel", fonts.FamilyNames);
        var matched = fonts.Match(new FontQuery(new[] { "sans-serif" }));
        Assert.NotNull(matched);
        Assert.Equal("Abel", matched!.Descriptor.FamilyName);
    }

    [Fact]
    public void UseSynchronizationContext_is_opt_in_and_installs_dispatcher_context_on_host()
    {
        AppTheme.Use(null);
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);

            // 默认不启用
            using (var defaultBuilder = AwAppBuilder.Create().UsePlatform(new HeadlessPlatform()))
            using (var defaultHost = defaultBuilder.CreateHost(new TextNode("default")))
            {
                Assert.Null(defaultHost.SynchronizationContext);
                Assert.Null(SynchronizationContext.Current);
            }

            // 显式启用 UseSynchronizationContext()
            var platform = new HeadlessPlatform();
            using (var builder = AwAppBuilder.Create()
                .UsePlatform(platform)
                .UseSynchronizationContext())
            using (var host = builder.CreateHost(new TextNode("sync")))
            {
                Assert.NotNull(host.SynchronizationContext);
                Assert.Same(host.SynchronizationContext, SynchronizationContext.Current);
                Assert.Same(platform.Dispatcher, host.SynchronizationContext!.Dispatcher);
            }

            // 宿主释放后恢复之前的上下文
            Assert.Null(SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}
