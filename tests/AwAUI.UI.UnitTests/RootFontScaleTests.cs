using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

public class RootFontScaleTests
{
    sealed class FakePlatformSettings : PlatformSettings
    {
        double _fontScale = 1.0;

        public override double FontScale => _fontScale;

        public void SetFontScale(double value)
        {
            _fontScale = value;
            OnChanged();
        }
    }

    [Fact]
    public void Root_font_scale_updates_default_font_size_and_rem_units()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 240) });
        using var backend = new SoftwareRenderBackend();
        var textEngine = new TestTextEngine();
        var settings = new FakePlatformSettings();
        using var host = new UIHost(window, backend, textEngine, platform.Dispatcher, settings);

        host.AddStyleSheet(StyleSheet.Parse("#box { padding-left: 2rem; font-size: 1rem; }"));
        host.Mount(new Div { Children = { new Div { Id = "box" } } });
        platform.RunFrame();

        var box = host.Root.RootElement.ById("box");
        Assert.Equal(1.0, host.RootFontScale);
        Assert.Equal(14f, host.Root.RootElement.ComputedStyle!.FontSize);
        Assert.Equal(14f, box.ComputedStyle!.FontSize);
        Assert.Equal(28f, box.ComputedStyle!.PaddingLeft.Resolve(0), 1);

        // 动态系统字体缩放（模拟 Android fontScale / iOS Dynamic Type 变更）
        settings.SetFontScale(1.5);
        platform.RunFrame();

        Assert.Equal(1.5, host.RootFontScale);
        Assert.Equal(21f, host.Root.RootElement.ComputedStyle!.FontSize);
        Assert.Equal(21f, box.ComputedStyle!.FontSize);
        Assert.Equal(42f, box.ComputedStyle!.PaddingLeft.Resolve(0), 1);

        // 应用显式覆盖根字体缩放
        host.SetRootFontScale(2.0);
        platform.RunFrame();

        Assert.Equal(2.0, host.RootFontScale);
        Assert.Equal(28f, host.Root.RootElement.ComputedStyle!.FontSize);
        Assert.Equal(28f, box.ComputedStyle!.FontSize);
        Assert.Equal(56f, box.ComputedStyle!.PaddingLeft.Resolve(0), 1);
    }
}
