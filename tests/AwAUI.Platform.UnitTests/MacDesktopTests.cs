using System;
using AwAUI.MacOS;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// macOS 桌面后端里与 AppKit 实例无关的纯逻辑（菜单快捷键解析、标准角色映射、拖放操作位与坐标换算）。
/// 真实的 NSMenu / NSDraggingInfo 需要窗口服务器与主线程，见 design/04 的验证范围说明。
/// </summary>
public class MacDesktopTests
{
    // ---------------------------------------------------------------- 菜单快捷键

    [Fact]
    public void Gesture_parses_command_shortcut_and_lowercases_the_key()
    {
        var eq = MacGestures.Parse("Meta+S");
        Assert.Equal("s", eq.Key);
        Assert.Equal(MacGestures.ModifierCommand, eq.Modifiers);
    }

    [Theory]
    [InlineData("meta+s", "s", MacGestures.ModifierCommand)]
    [InlineData("Command+Shift+Z", "z", MacGestures.ModifierCommand | MacGestures.ModifierShift)]
    [InlineData("Ctrl+Alt+Delete", "\u007f", MacGestures.ModifierControl | MacGestures.ModifierOption)]
    [InlineData("Option+F5", "", MacGestures.ModifierOption)]
    [InlineData("Meta+,", ",", MacGestures.ModifierCommand)]
    [InlineData("Space", " ", 0UL)]
    [InlineData("Enter", "\r", 0UL)]
    [InlineData("Escape", "\u001b", 0UL)]
    [InlineData("Tab", "\t", 0UL)]
    [InlineData("Backspace", "\b", 0UL)]
    [InlineData("Home", "", 0UL)]
    [InlineData("PageDown", "", 0UL)]
    [InlineData("ArrowLeft", "", 0UL)]
    [InlineData("F12", "", 0UL)]
    [InlineData("F35", "", 0UL)]
    [InlineData("Meta+Shift+S", "s", MacGestures.ModifierCommand | MacGestures.ModifierShift)]
    public void Gesture_parses_modifiers_named_keys_and_function_keys(string gesture, string key, ulong modifiers)
    {
        var eq = MacGestures.Parse(gesture);
        Assert.True(eq.HasKey);
        Assert.Equal(key, eq.Key);
        Assert.Equal(modifiers, eq.Modifiers);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Meta+")]
    [InlineData("Hyper+X")]
    [InlineData("Meta")]
    [InlineData("Ctrl+Shift")]
    [InlineData("F0")]
    [InlineData("F36")]
    [InlineData("UnknownKey")]
    public void Invalid_gestures_have_no_key_equivalent(string? gesture)
    {
        var eq = MacGestures.Parse(gesture);
        Assert.False(eq.HasKey);
        Assert.Null(eq.Key);
    }

    // ---------------------------------------------------------------- 标准角色

    [Theory]
    [InlineData(NativeMenuItemRole.About, "orderFrontStandardAboutPanel:")]
    [InlineData(NativeMenuItemRole.Hide, "hide:")]
    [InlineData(NativeMenuItemRole.HideOthers, "hideOtherApplications:")]
    [InlineData(NativeMenuItemRole.ShowAll, "unhideAllApplications:")]
    [InlineData(NativeMenuItemRole.Quit, "terminate:")]
    public void Standard_roles_map_to_appkit_selectors(NativeMenuItemRole role, string selector) =>
        Assert.Equal(selector, MacMenuLogic.RoleSelector(role));

    [Theory]
    [InlineData(NativeMenuItemRole.None)]
    [InlineData(NativeMenuItemRole.Preferences)]
    [InlineData(NativeMenuItemRole.Services)]
    public void Non_standard_roles_have_no_selector(NativeMenuItemRole role) =>
        Assert.Null(MacMenuLogic.RoleSelector(role));

    [Fact]
    public void Role_defaults_match_macos_conventions()
    {
        Assert.Equal("Quit", MacMenuLogic.DefaultTitle(NativeMenuItemRole.Quit));
        Assert.Equal("Meta+Q", MacMenuLogic.DefaultGesture(NativeMenuItemRole.Quit));
        Assert.Equal("Meta+H", MacMenuLogic.DefaultGesture(NativeMenuItemRole.Hide));
        Assert.Equal("Meta+Alt+H", MacMenuLogic.DefaultGesture(NativeMenuItemRole.HideOthers));
        Assert.Null(MacMenuLogic.DefaultGesture(NativeMenuItemRole.ShowAll));
    }

    [Theory]
    [InlineData("&File", "File")]
    [InlineData("Save && Exit", "Save & Exit")]
    [InlineData("A&B", "AB")]
    [InlineData("Trailing&", "Trailing")]
    [InlineData("&&", "&")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Mnemonics_are_stripped_for_macos(string? text, string expected) =>
        Assert.Equal(expected, MacMenuLogic.StripMnemonic(text));

    // ---------------------------------------------------------------- 拖放

    [Theory]
    [InlineData(DragDropEffects.Copy, MacDragLogic.OperationCopy)]
    [InlineData(DragDropEffects.Move, MacDragLogic.OperationMove)]
    [InlineData(DragDropEffects.Link, MacDragLogic.OperationLink)]
    [InlineData(DragDropEffects.Copy | DragDropEffects.Move,
        MacDragLogic.OperationCopy | MacDragLogic.OperationMove)]
    [InlineData(DragDropEffects.None, MacDragLogic.OperationNone)]
    public void Effects_map_to_ns_drag_operation(DragDropEffects effects, ulong operation) =>
        Assert.Equal(operation, MacDragLogic.ToOperation(effects));

    [Theory]
    [InlineData(MacDragLogic.OperationCopy, DragDropEffects.Copy)]
    [InlineData(MacDragLogic.OperationMove, DragDropEffects.Move)]
    [InlineData(MacDragLogic.OperationLink, DragDropEffects.Link)]
    [InlineData(MacDragLogic.OperationCopy | MacDragLogic.OperationLink,
        DragDropEffects.Copy | DragDropEffects.Link)]
    [InlineData(MacDragLogic.OperationGeneric, DragDropEffects.Copy)]
    [InlineData(MacDragLogic.OperationDelete | MacDragLogic.OperationPrivate, DragDropEffects.None)]
    public void Ns_drag_operation_maps_back_to_effects(ulong operation, DragDropEffects effects) =>
        Assert.Equal(effects, MacDragLogic.FromOperation(operation));

    [Fact]
    public void Operation_roundtrip_preserves_the_known_effects()
    {
        foreach (var effects in new[]
        {
            DragDropEffects.Copy,
            DragDropEffects.Move,
            DragDropEffects.Link,
            DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link,
        })
            Assert.Equal(effects, MacDragLogic.FromOperation(MacDragLogic.ToOperation(effects)));
    }

    [Theory]
    [InlineData(0, 600, 600)]
    [InlineData(100, 600, 500)]
    [InlineData(600, 600, 0)]
    [InlineData(0, 0, 0)]
    public void View_y_is_flipped_to_client_pixels(double viewY, double height, double expected) =>
        Assert.Equal(expected, MacDragLogic.ClientY(viewY, height), 6);

    [Theory]
    [InlineData("public.utf8-plain-text", true)]
    [InlineData("public.html", true)]
    [InlineData("public.file-url", true)]
    [InlineData("public.url", true)]
    [InlineData("com.example.custom", false)]
    [InlineData(null, false)]
    public void Standard_pasteboard_types_are_recognised(string? type, bool expected) =>
        Assert.Equal(expected, MacDragLogic.IsStandardType(type));

    [Fact]
    public void Drag_target_registers_text_html_file_and_url_types()
    {
        Assert.Contains("public.utf8-plain-text", MacDragLogic.PasteboardTypes);
        Assert.Contains("public.html", MacDragLogic.PasteboardTypes);
        Assert.Contains("public.file-url", MacDragLogic.PasteboardTypes);
        Assert.Contains("public.url", MacDragLogic.PasteboardTypes);
        Assert.Equal(MacDragLogic.PasteboardTypes.Length, new System.Collections.Generic.HashSet<string>(MacDragLogic.PasteboardTypes).Count);
    }
}
