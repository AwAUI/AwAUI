using AwAUI.UI;
using AwAUICrossApp.Pages;
using Xunit;

namespace AwAUICrossApp.Tests;

public sealed class MainPageTests
{
    [Fact]
    public void MainPage_mounts_and_renders_platform_badge()
    {
        var root = new UIRoot();
        root.Mount(new MainPage { PlatformLabel = "HeadlessCI" });
        root.RunFrame();

        Assert.Contains("HeadlessCI", root.RootElement.TextContent);
        Assert.Contains("AwAUICrossApp", root.RootElement.TextContent);
    }
}
