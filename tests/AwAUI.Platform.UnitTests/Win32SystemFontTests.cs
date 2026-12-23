using AwAUI.Graphics.Text;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>DirectWrite 字体服务在其他系统上的降级；Windows 上验证真实的族名与码点映射。</summary>
public class Win32SystemFontTests
{
    [Fact]
    public void Answers_nothing_outside_windows()
    {
        if (OperatingSystem.IsWindows()) return;
        var provider = new Win32SystemFontProvider();
        Assert.Null(provider.DefaultFamilyName);
        Assert.False(provider.TryMatchFont("Segoe UI", 400, FontStyle.Normal, out _));
        Assert.False(provider.TryMatchFallbackFont(0x4E2D, "zh-CN", 400, FontStyle.Normal, out _));
        Assert.Empty(provider.FontFiles);
    }

    sealed class DirectWriteFactAttribute : FactAttribute
    {
        public DirectWriteFactAttribute()
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(6, 3)) Skip = "Requires DirectWrite on Windows 8.1 or later.";
        }
    }

    [DirectWriteFact]
    public void Windows_matches_installed_fonts_and_maps_a_text_run()
    {
        var provider = new Win32SystemFontProvider();
        Assert.True(provider.TryMatchFont("Segoe UI", 400, FontStyle.Normal, out var regular));
        Assert.True(File.Exists(regular.Path));
        Assert.True(regular.FaceIndex >= 0);
        Assert.True(provider.TryMatchFont("segoe ui", 700, FontStyle.Italic, out var boldItalic));
        Assert.True(File.Exists(boldItalic.Path));
        Assert.NotEqual((regular.Path, regular.FaceIndex), (boldItalic.Path, boldItalic.FaceIndex));
        Assert.False(provider.TryMatchFont("AwAUI No Such Font 177", 400, FontStyle.Normal, out _));
        Assert.True(provider.TryMatchFallbackFont('A', "en-US", 400, FontStyle.Normal, out var latin));
        Assert.True(File.Exists(latin.Path));
        Assert.Equal((regular.Path, regular.FaceIndex), (latin.Path, latin.FaceIndex));
        if (provider.TryMatchFont("Segoe UI Emoji", 400, FontStyle.Normal, out _))
        {
            Assert.True(provider.TryMatchFallbackFont(0x1F600, "en-US", 400, FontStyle.Normal, out var emoji));
            Assert.True(File.Exists(emoji.Path));
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0xD800)]
    [InlineData(0x110000)]
    public void Invalid_scalars_never_reach_directwrite(int codePoint) =>
        Assert.False(new Win32SystemFontProvider().TryMatchFallbackFont(codePoint, null, 400, FontStyle.Normal, out _));
}
