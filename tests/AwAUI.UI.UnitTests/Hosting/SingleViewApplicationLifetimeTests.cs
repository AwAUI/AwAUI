using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 单视图应用生命周期（<see cref="SingleViewApplicationLifetime"/>）：覆盖浏览器 / 无头 / 移动端共用的挂载、
/// 样式注册、配置钩子顺序、退出码与 <see cref="Application.Current"/> 清理语义。
/// </summary>
[Collection("Application")]
public partial class SingleViewApplicationLifetimeTests
{
    sealed partial class ProbeView : Component
    {
        public Action? Mounted { get; set; }

        protected override void OnMount() => Mounted?.Invoke();

        protected override Node Build() => new Div { Id = "probe", Class = "card", Children = ["Hello"] };
    }

    sealed class ProbeApplication : Application
    {
        public List<string> Events { get; } = new();
        public bool ThrowInInitialize { get; set; }

        public override void Initialize()
        {
            Events.Add("initialize");
            if (ThrowInInitialize) throw new InvalidOperationException("boom");
            Styles.Add(StyleSheet.Parse(".card { width: 120px; height: 40px; }", "app.css"));
        }

        public override void OnFrameworkInitializationCompleted()
        {
            Events.Add("initialized");
            var single = Assert.IsType<SingleViewApplicationLifetime>(Lifetime);
            single.MainView = new ProbeView { Mounted = () => Events.Add("mount") };
        }

        public override void OnExit(int exitCode) => Events.Add($"exit:{exitCode}");
    }

    [Fact]
    public void Attach_runs_full_lifecycle_in_order_and_cleans_up_on_dispose()
    {
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(new WindowOptions { Size = new Size(320, 200) });
        using var renderer = new SoftwareRenderBackend();
        var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, new TestTextEngine());
        var app = new ProbeApplication();

        lifetime.Startup += e => app.Events.Add("startup:" + string.Join(",", e.Args));
        lifetime.HostConfiguring += host =>
        {
            bool hasAppCss = host.Pipeline.StyleEngine.StyleSheets.Any(s => s.Sheet.SourceName == "app.css");
            app.Events.Add("configuring:" + (hasAppCss ? "app.css" : "missing"));
            host.Root.Clock = new ManualUIClock();
        };
        lifetime.HostConfigured += _ => app.Events.Add("configured");
        lifetime.Exit += e => app.Events.Add("lifetime-exit:" + e.ExitCode);

        using (var session = lifetime.Attach(app, "--dark"))
        {
            Assert.Same(app, Application.Current);
            Assert.NotNull(lifetime.Host);

            platform.RunFrame();
            var probe = lifetime.Host!.Root.RootElement.FindById("probe");
            Assert.NotNull(probe);
            Assert.Equal(120, probe!.BoundingRect.Width, 1);

            lifetime.Shutdown(7);
        }

        Assert.Null(Application.Current);
        Assert.Null(lifetime.Host);
        Assert.Equal(
            new[]
            {
                "initialize",
                "initialized",
                "startup:--dark",
                "configuring:app.css",
                "mount",
                "configured",
                "lifetime-exit:7",
                "exit:7",
            },
            app.Events);
    }

    [Fact]
    public void Attach_clears_application_current_when_initialize_throws()
    {
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(new WindowOptions { Size = new Size(200, 120) });
        using var renderer = new SoftwareRenderBackend();
        var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, new TestTextEngine());
        var app = new ProbeApplication { ThrowInInitialize = true };

        Assert.Throws<InvalidOperationException>(() => lifetime.Attach(app));
        Assert.Null(Application.Current);
        Assert.Null(lifetime.Host);
    }
}

file static class ElementQueryExtensions
{
    public static Element? FindById(this Element root, string id)
    {
        var stack = new Stack<Element>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.Id == id) return e;
            foreach (var child in e.Children) stack.Push(child);
        }
        return null;
    }
}
