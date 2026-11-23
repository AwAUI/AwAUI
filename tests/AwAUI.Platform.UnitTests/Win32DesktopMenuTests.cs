using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>Win32 原生菜单的显示文本：助记符保留、快捷键文本换算。</summary>
public class Win32DesktopMenuTests
{
    [Theory]
    [InlineData("Control+S", "Ctrl+S")]
    [InlineData("Ctrl+S", "Ctrl+S")]
    [InlineData("Control+Shift+Z", "Ctrl+Shift+Z")]
    [InlineData("Meta+Shift+Z", "Win+Shift+Z")]
    [InlineData("Alt+F4", "Alt+F4")]
    [InlineData("Control+ArrowUp", "Ctrl+Up")]
    [InlineData("Control+PageDown", "Ctrl+PgDn")]
    [InlineData("Escape", "Esc")]
    [InlineData("Delete", "Del")]
    [InlineData("Shift+a", "Shift+A")]
    [InlineData("Control+1", "Ctrl+1")]
    public void Accelerators_use_windows_menu_spelling(string gesture, string expected)
    {
        Assert.Equal(expected, Win32MenuLogic.FormatAccelerator(gesture));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Hyper+S")]
    [InlineData("Control+")]
    [InlineData("UnknownKeyName")]
    public void Unparseable_accelerators_are_omitted(string? gesture)
    {
        Assert.Null(Win32MenuLogic.FormatAccelerator(gesture));
    }

    [Fact]
    public void Item_text_places_the_accelerator_after_a_tab()
    {
        Assert.Equal("Save\tCtrl+S", Win32MenuLogic.ItemText("Save", "Control+S"));
        Assert.Equal("Save", Win32MenuLogic.ItemText("Save", null));
        Assert.Equal("&File\tAlt+F", Win32MenuLogic.ItemText("&File", "Alt+F"));
        Assert.Equal("", Win32MenuLogic.ItemText(null, null));
    }
}
