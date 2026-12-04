using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.Graphics.Text;
using CoreText;
using Foundation;
using UIKit;

namespace AwAUI.iOS;

/// <summary>
/// iOS 系统字体提供者（design/24 §1）：通过 CoreText / <see cref="UIFont.FamilyNames"/> 与
/// <see cref="CTFontDescriptor"/> 查询系统安装字体文件路径，并提供面向 iOS 的多语种与 Emoji 回退族名。
/// </summary>
public sealed class IosSystemFontProvider : SystemFontProvider
{
    static readonly string[] s_extensions = { ".ttf", ".otf", ".ttc", ".otc" };
    static readonly string[] s_fallbackDirs =
    {
        "/System/Library/Fonts",
        "/System/Library/Fonts/Core",
        "/System/Library/Fonts/CoreAddition",
        "/System/Library/Fonts/CoreUI",
        "/System/Library/Fonts/LanguageSupport",
    };

    readonly object _lock = new();
    IReadOnlyList<string>? _files;

    public override IReadOnlyList<string> FontFiles
    {
        get
        {
            lock (_lock) return _files ??= EnumerateFonts();
        }
    }

    public override string? DefaultFamilyName => "Helvetica";

    public override IReadOnlyList<string> GetFallbackFamilies(int codePoint, string? locale)
    {
        if (codePoint >= 0x1F000)
            return new[] { "Apple Color Emoji" };

        // CJK 标点与全角符号 / 汉字
        if ((codePoint >= 0x2E80 && codePoint <= 0x303F)
            || (codePoint >= 0x3400 && codePoint <= 0x9FFF)
            || (codePoint >= 0xF900 && codePoint <= 0xFAFF)
            || (codePoint >= 0xFE10 && codePoint <= 0xFE4F)
            || (codePoint >= 0xFF00 && codePoint <= 0xFFEF)
            || (codePoint >= 0x20000 && codePoint <= 0x2FA1F))
        {
            if (locale is not null)
            {
                if (locale.Contains("ja", StringComparison.OrdinalIgnoreCase))
                    return new[] { "Hiragino Sans", "PingFang SC", "Apple SD Gothic Neo" };
                if (locale.Contains("ko", StringComparison.OrdinalIgnoreCase))
                    return new[] { "Apple SD Gothic Neo", "PingFang SC", "Hiragino Sans" };
                if (locale.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                    || locale.Contains("TW", StringComparison.OrdinalIgnoreCase)
                    || locale.Contains("HK", StringComparison.OrdinalIgnoreCase))
                    return new[] { "PingFang TC", "PingFang SC", "Hiragino Sans" };
            }
            return new[] { "PingFang SC", "PingFang TC", "Hiragino Sans", "Apple SD Gothic Neo" };
        }

        // 假名
        if (codePoint >= 0x3040 && codePoint <= 0x30FF)
            return new[] { "Hiragino Sans", "PingFang SC" };

        // 韩文
        if ((codePoint >= 0xAC00 && codePoint <= 0xD7AF) || (codePoint >= 0x1100 && codePoint <= 0x11FF))
            return new[] { "Apple SD Gothic Neo", "PingFang SC" };

        // 阿拉伯文 / 希伯来文
        if (codePoint >= 0x0600 && codePoint <= 0x06FF)
            return new[] { "Geeza Pro" };
        if (codePoint >= 0x0590 && codePoint <= 0x05FF)
            return new[] { "Arial Hebrew" };
        if (codePoint >= 0x0900 && codePoint <= 0x097F)
            return new[] { "Kohinoor Devanagari" };
        if (codePoint >= 0x0E00 && codePoint <= 0x0E7F)
            return new[] { "Thonburi" };

        return Array.Empty<string>();
    }

    static IReadOnlyList<string> EnumerateFonts()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<string>();

        // 1. 经 UIFont.FamilyNames + CTFontDescriptor 提取系统注册字体的真实文件 URL
        try
        {
            var families = UIFont.FamilyNames;
            if (families is not null)
            {
                for (int i = 0; i < families.Length; i++)
                {
                    var fontNames = UIFont.FontNamesForFamilyName(families[i]);
                    if (fontNames is null) continue;
                    for (int j = 0; j < fontNames.Length; j++)
                    {
                        using var desc = new CTFontDescriptor(fontNames[j], 16f);
                        var attrs = desc.GetAttributes();
                        if (attrs?.Dictionary is { } dict
                            && dict.TryGetValue(CTFontDescriptorAttributeKey.Url, out var urlObj)
                            && urlObj is NSUrl url
                            && url.IsFileUrl
                            && url.Path is { Length: > 0 } path
                            && HasFontExtension(path)
                            && File.Exists(path)
                            && seen.Add(path))
                        {
                            files.Add(path);
                        }
                    }
                }
            }
        }
        catch
        {
            // 在受限环境下回退到目录扫描。
        }

        // 2. 目录补充扫描（覆盖部分未出现在 UIFont.FamilyNames 中的系统回退字体）
        for (int i = 0; i < s_fallbackDirs.Length; i++)
        {
            string dir = s_fallbackDirs[i];
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (HasFontExtension(file) && seen.Add(file))
                        files.Add(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 忽略不可读子目录。
            }
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    static bool HasFontExtension(string file)
    {
        for (int i = 0; i < s_extensions.Length; i++)
        {
            if (file.EndsWith(s_extensions[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
