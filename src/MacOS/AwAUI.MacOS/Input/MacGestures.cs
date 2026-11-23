using System;
using System.Collections.Generic;

namespace AwAUI.MacOS;

/// <summary>
/// 解析后的菜单快捷键（NSMenuItem 的 <c>keyEquivalent</c> + <c>keyEquivalentModifierMask</c>）。
/// </summary>
internal readonly struct MacKeyEquivalent
{
    public MacKeyEquivalent(string? key, ulong modifiers)
    {
        Key = key;
        Modifiers = modifiers;
    }

    /// <summary>非空时是有效的 key equivalent；空字符串表示「没有快捷键」。</summary>
    public string? Key { get; }

    /// <summary>NSEventModifierFlag* 位。</summary>
    public ulong Modifiers { get; }

    public bool HasKey => !string.IsNullOrEmpty(Key);
}

/// <summary>
/// 把 <see cref="AwAUI.Platform.NativeMenuItem.Gesture"/>（<c>aria-keyshortcuts</c> 拼写）转换成 AppKit 的
/// key equivalent 与修饰键掩码。纯逻辑，放在 Input/ 目录里由 <c>tests/AwAUI.Platform.UnitTests</c> 源码链接测试。
/// <para>
/// 支持 <c>Meta</c> / <c>Command</c> / <c>Cmd</c>（Command）、<c>Control</c> / <c>Ctrl</c>、<c>Alt</c> / <c>Option</c>、
/// <c>Shift</c>；字母会转成小写（Accelerator 在 AppKit 中按当前键盘布局匹配），并支持 F1–F35、方向键、
/// Home / End / PageUp / PageDown、Enter / Escape / Tab / Space / Backspace / Delete / Insert。
/// 无法识别的修饰键或键名返回无效结果（<see cref="MacKeyEquivalent.HasKey"/> 为 false），调用方不设置快捷键。
/// </para>
/// </summary>
internal static class MacGestures
{
    /// <summary>NSEventModifierFlagShift。</summary>
    public const ulong ModifierShift = 1UL << 17;

    /// <summary>NSEventModifierFlagControl。</summary>
    public const ulong ModifierControl = 1UL << 18;

    /// <summary>NSEventModifierFlagOption。</summary>
    public const ulong ModifierOption = 1UL << 19;

    /// <summary>NSEventModifierFlagCommand。</summary>
    public const ulong ModifierCommand = 1UL << 20;

    static readonly Dictionary<string, ulong> Modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Shift"] = ModifierShift,
        ["Control"] = ModifierControl,
        ["Ctrl"] = ModifierControl,
        ["Alt"] = ModifierOption,
        ["Option"] = ModifierOption,
        ["Opt"] = ModifierOption,
        ["Meta"] = ModifierCommand,
        ["Command"] = ModifierCommand,
        ["Cmd"] = ModifierCommand,
        ["Super"] = ModifierCommand,
    };

    static readonly Dictionary<string, string> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = " ",
        ["Enter"] = "\r",
        ["Return"] = "\r",
        ["Escape"] = "\u001b",
        ["Esc"] = "\u001b",
        ["Tab"] = "\t",
        ["Backspace"] = "\b",
        ["Delete"] = "\u007f",
        ["Del"] = "\u007f",
        ["Insert"] = "",
        ["Home"] = "",
        ["End"] = "",
        ["PageUp"] = "",
        ["PageDown"] = "",
        ["ArrowLeft"] = "",
        ["ArrowRight"] = "",
        ["ArrowUp"] = "",
        ["ArrowDown"] = "",
        ["Left"] = "",
        ["Right"] = "",
        ["Up"] = "",
        ["Down"] = "",
    };

    /// <summary>解析快捷键；null、空串或无法识别时返回没有快捷方式的 <see cref="MacKeyEquivalent"/>。</summary>
    public static MacKeyEquivalent Parse(string? gesture)
    {
        if (string.IsNullOrEmpty(gesture)) return default;

        var tokens = gesture!.Split('+');
        if (tokens.Length == 0) return default;

        ulong modifiers = 0;
        for (int i = 0; i < tokens.Length - 1; i++)
        {
            var token = tokens[i].Trim();
            if (token.Length == 0 || !Modifiers.TryGetValue(token, out var bit)) return default;
            modifiers |= bit;
        }

        var key = KeyEquivalent(tokens[tokens.Length - 1].Trim());
        return key is null ? default : new MacKeyEquivalent(key, modifiers);
    }

    /// <summary>单个键令牌 → key equivalent；无法识别时返回 null。</summary>
    static string? KeyEquivalent(string token)
    {
        if (token.Length == 0) return null;
        if (token.Length == 1)
        {
            char c = token[0];
            // AppKit 按小写字母匹配；大写字母 + Shift 掩码由调用方给出
            return char.IsLetter(c) ? char.ToLowerInvariant(c).ToString() : token;
        }

        if (NamedKeys.TryGetValue(token, out var named)) return named;

        // F1–F35：NSF1FunctionKey = 0xF704
        if (token.Length >= 2 && (token[0] == 'F' || token[0] == 'f'))
        {
            if (int.TryParse(token.Substring(1), out int number) && number >= 1 && number <= 35)
                return ((char)(0xF704 + number - 1)).ToString();
        }

        return null;
    }
}
