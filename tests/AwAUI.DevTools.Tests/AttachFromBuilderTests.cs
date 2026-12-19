using AwAUI.Desktop;
using AwAUI.Headless;
using AwAUI.UI;

namespace AwAUI.DevTools.Tests;

/// <summary><see cref="DevToolsAppBuilderExtensions.UseDevToolsPanel"/> 与按窗口幂等的 <see cref="DevToolsPanel.Attach"/>。</summary>
public class AttachFromBuilderTests
{
    [Fact]
    public void Attaching_twice_returns_the_existing_panel()
    {
        using var h = new Harness();

        var again = DevToolsPanel.Attach(h.App, h.Platform, h.Backend, h.TextEngine, new DevToolsPanelOptions { OpenOnAttach = true });

        Assert.Same(h.P, again);
        Assert.Same(h.P, DevToolsPanel.GetAttached(h.App));
        Assert.False(h.P.IsOpen); // 先到的选项生效，第二次调用的 OpenOnAttach 被忽略
    }

    [Fact]
    public void A_disposed_panel_is_replaced_by_the_next_attach()
    {
        using var h = new Harness();
        h.P.Dispose();
        Assert.Null(DevToolsPanel.GetAttached(h.App));

        using var next = DevToolsPanel.Attach(h.App, h.Platform, h.Backend, h.TextEngine);

        Assert.NotSame(h.P, next);
        Assert.Same(next, DevToolsPanel.GetAttached(h.App));
    }

    [Fact]
    public void UseDevToolsPanel_attaches_one_panel_per_window_with_the_given_options()
    {
        using var builder = AwAppBuilder.Create()
            .UsePlatform(new HeadlessPlatform())
            .UseTextEngine(Harness.CreateTextEngine())
            .UseDevToolsPanel(o => o.Title = "Custom DevTools")
            .UseDevToolsPanel();
        using var host = builder.CreateHost(new TextNode("hello"));

        var panel = DevToolsPanel.GetAttached(host);
        Assert.NotNull(panel);
        panel!.Open();
        Assert.Equal("Custom DevTools", ((HeadlessWindow)panel.Window!).Options.Title);
        panel.Dispose();
    }
}
