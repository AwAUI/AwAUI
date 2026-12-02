using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// WindowOptions.SizeToContent 的端到端行为（无头平台）：内容 measured size → 窗口客户区跟随、
/// 单轴模式只动一个轴、min/max 约束生效、内容变化后继续跟随，以及用户手动 resize 后停止跟随（WPF 语义）。
/// </summary>
public class SizeToContentTests
{
    const string FixedCss = "#box { width: 120px; height: 80px; }";

    static UIHost CreateSizedHost(HeadlessPlatform platform, WindowOptions options, Node root, params string[] css)
    {
        var sheets = css.Select(c => StyleSheet.Parse(c)).ToArray();
        return AwApp.CreateHost(platform, options, new SoftwareRenderBackend(), new TestTextEngine(), root, sheets);
    }

    static Node FixedBox() => new Div { Id = "box" };

    [Fact]
    public void WidthAndHeight_sizes_the_window_to_the_content_on_mount()
    {
        var platform = new HeadlessPlatform();
        var host = CreateSizedHost(platform,
            new WindowOptions { Size = new Size(400, 300), SizeToContent = SizeToContent.WidthAndHeight },
            FixedBox(), FixedCss);
        var window = (HeadlessWindow)host.Window;

        // Mount 的同步布局已求出内容尺寸并调整客户区
        Assert.Equal(new Size(120, 80), window.ClientSize);

        platform.RunFrame();
        Assert.Equal(new Size(120, 80), host.Pipeline.Viewport);
    }

    [Fact]
    public void Width_mode_only_follows_the_width()
    {
        var platform = new HeadlessPlatform();
        var host = CreateSizedHost(platform,
            new WindowOptions { Size = new Size(400, 300), SizeToContent = SizeToContent.Width },
            FixedBox(), FixedCss);
        var window = (HeadlessWindow)host.Window;

        Assert.Equal(120, window.ClientSize.Width);
        Assert.Equal(300, window.ClientSize.Height); // 高度保持当前值
    }

    [Fact]
    public void Height_mode_only_follows_the_height()
    {
        var platform = new HeadlessPlatform();
        var host = CreateSizedHost(platform,
            new WindowOptions { Size = new Size(400, 300), SizeToContent = SizeToContent.Height },
            FixedBox(), FixedCss);
        var window = (HeadlessWindow)host.Window;

        Assert.Equal(400, window.ClientSize.Width);
        Assert.Equal(80, window.ClientSize.Height);
    }

    [Fact]
    public void Min_max_constraints_clamp_the_content_size()
    {
        var platform = new HeadlessPlatform();
        var host = CreateSizedHost(platform,
            new WindowOptions
            {
                Size = new Size(400, 300),
                SizeToContent = SizeToContent.WidthAndHeight,
                MinWidth = 150, MaxWidth = 500, MaxHeight = 60,
            },
            FixedBox(), FixedCss);
        var window = (HeadlessWindow)host.Window;

        Assert.Equal(150, window.ClientSize.Width);  // 内容 120 被 min 抬到 150
        Assert.Equal(60, window.ClientSize.Height);  // 内容 80 被 max 压到 60
    }

    [Fact]
    public void Manual_mode_never_resizes_the_window()
    {
        var platform = new HeadlessPlatform();
        var host = CreateSizedHost(platform,
            new WindowOptions { Size = new Size(400, 300) },
            FixedBox(), FixedCss);
        var window = (HeadlessWindow)host.Window;

        Assert.Equal(new Size(400, 300), window.ClientSize);
        platform.RunFrame();
        Assert.Equal(new Size(400, 300), window.ClientSize);
    }

    [Fact]
    public void Content_growth_is_followed_on_later_frames()
    {
        var width = new State<int>(120);
        var platform = new HeadlessPlatform();
        var host = CreateSizedHost(platform,
            new WindowOptions { Size = new Size(400, 300), SizeToContent = SizeToContent.WidthAndHeight },
            new Lambda { Render = () => new Div { Id = "box", Style = $"width: {width.Value}px; height: 80px;" } });
        var window = (HeadlessWindow)host.Window;
        Assert.Equal(new Size(120, 80), window.ClientSize);

        width.Value = 200;
        platform.RunFrame();   // State 变化 → 重建/重排 → 调整窗口
        platform.RunFrame();   // OnResized → 新视口布局（收敛）

        Assert.Equal(new Size(200, 80), window.ClientSize);
    }

    [Fact]
    public void User_resize_stops_the_automatic_follow()
    {
        var width = new State<int>(120);
        var platform = new HeadlessPlatform();
        var host = CreateSizedHost(platform,
            new WindowOptions { Size = new Size(400, 300), SizeToContent = SizeToContent.WidthAndHeight },
            new Lambda { Render = () => new Div { Id = "box", Style = $"width: {width.Value}px; height: 80px;" } });
        var window = (HeadlessWindow)host.Window;
        Assert.Equal(new Size(120, 80), window.ClientSize);

        // 用户拖动边框把窗口拉大：随后内容变化不再跟随
        window.Resize(new Size(300, 200), 1);
        window.SendUserResize();
        platform.RunFrame();

        width.Value = 220;
        platform.RunFrame();
        platform.RunFrame();

        Assert.Equal(new Size(300, 200), window.ClientSize);
    }

    [Fact]
    public void Programmatic_resize_before_user_resize_does_not_stop_the_follow()
    {
        var width = new State<int>(120);
        var platform = new HeadlessPlatform();
        var host = CreateSizedHost(platform,
            new WindowOptions { Size = new Size(400, 300), SizeToContent = SizeToContent.WidthAndHeight },
            new Lambda { Render = () => new Div { Id = "box", Style = $"width: {width.Value}px; height: 80px;" } });
        var window = (HeadlessWindow)host.Window;

        // 平台把程序性调整经 OnResized 上报（SetClientSize 路径）：不算用户调整，继续跟随
        width.Value = 180;
        platform.RunFrame();
        platform.RunFrame();
        Assert.Equal(new Size(180, 80), window.ClientSize);
    }

    [Fact]
    public void Maximizing_pauses_but_does_not_end_the_follow()
    {
        var width = new State<int>(120);
        var platform = new HeadlessPlatform();
        var host = CreateSizedHost(platform,
            new WindowOptions { Size = new Size(400, 300), SizeToContent = SizeToContent.WidthAndHeight },
            new Lambda { Render = () => new Div { Id = "box", Style = $"width: {width.Value}px; height: 80px;" } });
        var window = (HeadlessWindow)host.Window;

        // 最大化期间不调整窗口
        window.SendStateChanged(WindowState.Maximized);
        width.Value = 200;
        platform.RunFrame();
        platform.RunFrame();
        Assert.Equal(new Size(120, 80), window.ClientSize);

        // 还原后继续跟随到最新内容尺寸
        window.SendStateChanged(WindowState.Normal);
        platform.RunFrame();
        platform.RunFrame();
        Assert.Equal(new Size(200, 80), window.ClientSize);
    }
}
