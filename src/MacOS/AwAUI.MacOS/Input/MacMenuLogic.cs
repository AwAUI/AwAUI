using System;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>
/// 原生菜单模型里与 AppKit 无关的映射：标准角色 → 选择子、默认标题 / 快捷键、助记符剥离。
/// 纯逻辑，由 <c>tests/AwAUI.Platform.UnitTests</c> 源码链接测试。
/// </summary>
internal static class MacMenuLogic
{
    /// <summary>角色对应的标准 AppKit 选择子；没有标准选择子（Preferences / Services）时返回 null。</summary>
    public static string? RoleSelector(NativeMenuItemRole role) => role switch
    {
        NativeMenuItemRole.About => "orderFrontStandardAboutPanel:",
        NativeMenuItemRole.Hide => "hide:",
        NativeMenuItemRole.HideOthers => "hideOtherApplications:",
        NativeMenuItemRole.ShowAll => "unhideAllApplications:",
        NativeMenuItemRole.Quit => "terminate:",
        _ => null,
    };

    /// <summary>角色项没有提供文本时使用的默认标题。</summary>
    public static string DefaultTitle(NativeMenuItemRole role) => role switch
    {
        NativeMenuItemRole.About => "About",
        NativeMenuItemRole.Preferences => "Settings…",
        NativeMenuItemRole.Services => "Services",
        NativeMenuItemRole.Hide => "Hide",
        NativeMenuItemRole.HideOthers => "Hide Others",
        NativeMenuItemRole.ShowAll => "Show All",
        NativeMenuItemRole.Quit => "Quit",
        _ => "",
    };

    /// <summary>角色项没有提供手势时使用的默认快捷键（<c>aria-keyshortcuts</c> 拼写）；没有默认值时返回 null。</summary>
    public static string? DefaultGesture(NativeMenuItemRole role) => role switch
    {
        NativeMenuItemRole.Preferences => "Meta+,",
        NativeMenuItemRole.Hide => "Meta+H",
        NativeMenuItemRole.HideOthers => "Meta+Alt+H",
        NativeMenuItemRole.Quit => "Meta+Q",
        _ => null,
    };

    /// <summary>
    /// 剥离 Win32 风格的助记符：<c>&amp;X</c> 中的 <c>&amp;</c> 被移除，<c>&amp;&amp;</c> 变成一个字面量的 <c>&amp;</c>。
    /// macOS 菜单没有助记符，符号 <c>&amp;</c> 应按原文显示。
    /// </summary>
    public static string StripMnemonic(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new StringBuilder(text!.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c != '&') { builder.Append(c); continue; }
            if (i + 1 < text.Length && text[i + 1] == '&') { builder.Append('&'); i++; }
            // 单个 & 是助记符标记：丢弃
        }
        return builder.ToString();
    }
}
