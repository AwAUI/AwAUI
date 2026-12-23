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
    // 模拟器进程的绝对路径指向宿主 macOS：直接访问 /System/Library/Fonts 读到的是 Mac 的字体（例如 PNG 格式的 emoji），
    // 会掩盖真机上的问题。真机没有这个变量，前缀为空。
    static readonly string SystemRoot = Environment.GetEnvironmentVariable("SIMULATOR_ROOT")
        ?? Environment.GetEnvironmentVariable("IPHONE_SIMULATOR_ROOT") ?? string.Empty;

    static readonly string[] s_extensions = { ".ttf", ".otf", ".ttc", ".otc" };
    static readonly string[] s_fallbackDirs =
    {
        SystemRoot + "/System/Library/Fonts",
        SystemRoot + "/System/Library/Fonts/Core",
        SystemRoot + "/System/Library/Fonts/CoreAddition",
        SystemRoot + "/System/Library/Fonts/CoreUI",
        SystemRoot + "/System/Library/Fonts/LanguageSupport",
    };

    static readonly string[] s_emojiFallbacks = { "Apple Color Emoji" };
    static readonly string[] s_cjkJaFallbacks = { "Hiragino Sans", "PingFang SC", "Apple SD Gothic Neo" };
    static readonly string[] s_cjkKoFallbacks = { "Apple SD Gothic Neo", "PingFang SC", "Hiragino Sans" };
    static readonly string[] s_cjkHantFallbacks = { "PingFang TC", "PingFang SC", "Hiragino Sans" };
    static readonly string[] s_cjkHansFallbacks = { "PingFang SC", "PingFang TC", "Hiragino Sans", "Apple SD Gothic Neo" };
    static readonly string[] s_kanaFallbacks = { "Hiragino Sans", "PingFang SC" };
    static readonly string[] s_hangulFallbacks = { "Apple SD Gothic Neo", "PingFang SC" };
    static readonly string[] s_arabicFallbacks = { "Geeza Pro" };
    static readonly string[] s_hebrewFallbacks = { "Arial Hebrew" };
    static readonly string[] s_devanagariFallbacks = { "Kohinoor Devanagari" };
    static readonly string[] s_thaiFallbacks = { "Thonburi" };

    static readonly string[] s_helveticaPaths =
    {
        SystemRoot + "/System/Library/Fonts/Core/Helvetica.ttc",
        SystemRoot + "/System/Library/Fonts/Helvetica.ttc",
    };
    static readonly string[] s_helveticaNeuePaths =
    {
        SystemRoot + "/System/Library/Fonts/Core/HelveticaNeue.ttc",
        SystemRoot + "/System/Library/Fonts/HelveticaNeue.ttc",
    };
    static readonly string[] s_pingFangPaths =
    {
        SystemRoot + "/System/Library/Fonts/LanguageSupport/PingFang.ttc",
        SystemRoot + "/System/Library/Fonts/Core/PingFang.ttc",
        SystemRoot + "/System/Library/Fonts/PingFang.ttc",
        SystemRoot + "/System/Library/PrivateFrameworks/FontServices.framework/CorePrivate/PingFangUI.ttc",
    };
    static readonly string[] s_menloPaths =
    {
        SystemRoot + "/System/Library/Fonts/Core/Menlo.ttc",
        SystemRoot + "/System/Library/Fonts/Menlo.ttc",
    };
    static readonly string[] s_appleColorEmojiPaths =
    {
        SystemRoot + "/System/Library/Fonts/Core/AppleColorEmoji@2x.ttc",
        SystemRoot + "/System/Library/Fonts/Core/AppleColorEmoji.ttc",
        SystemRoot + "/System/Library/Fonts/CoreAddition/AppleColorEmoji@2x.ttc",
        SystemRoot + "/System/Library/Fonts/CoreAddition/AppleColorEmoji-160px.ttc",
    };
    static readonly string[] s_hiraginoSansPaths =
    {
        SystemRoot + "/System/Library/Fonts/LanguageSupport/HiraginoKakuGothic.ttc",
        SystemRoot + "/System/Library/Fonts/Core/HiraginoKakuGothic.ttc",
        SystemRoot + "/System/Library/Fonts/LanguageSupport/HiraginoSans.ttc",
    };

    static NSString[]? s_familyMandatoryAttrs;

    readonly object _lock = new();
    readonly Dictionary<(string Family, int WeightBucket, bool Italic), string?> _directCache = new(DirectCacheKeyComparer.Instance);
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
        // 扩展 B 及之后的汉字在下面处理；BMP 中的 emoji（⌚ ❤ ⭐）分布在杂项技术符号、杂项符号、装饰符号与箭头补充区，
        // 同区块里不是 emoji 的符号（✓ ★）由调用方按字体是否收录继续回退
        if ((codePoint >= 0x1F000 && codePoint <= 0x1FFFF)
            || (codePoint >= 0x2300 && codePoint <= 0x23FF)
            || (codePoint >= 0x2600 && codePoint <= 0x27BF)
            || (codePoint >= 0x2B00 && codePoint <= 0x2BFF)
            || (codePoint >= 0x80 && codePoint < 0x2E80 && AwAUI.Unicode.UnicodeData.IsEmoji(codePoint)))
            return s_emojiFallbacks;

        // CJK 标点与全角符号 / 注音符号 / 汉字
        if ((codePoint >= 0x2E80 && codePoint <= 0x303F)
            || (codePoint >= 0x3100 && codePoint <= 0x312F)
            || (codePoint >= 0x31A0 && codePoint <= 0x31BF)
            || (codePoint >= 0x3400 && codePoint <= 0x9FFF)
            || (codePoint >= 0xF900 && codePoint <= 0xFAFF)
            || (codePoint >= 0xFE10 && codePoint <= 0xFE4F)
            || (codePoint >= 0xFF00 && codePoint <= 0xFFEF)
            || (codePoint >= 0x20000 && codePoint <= 0x2FA1F))
        {
            if (locale is not null)
            {
                if (locale.Contains("ja", StringComparison.OrdinalIgnoreCase))
                    return s_cjkJaFallbacks;
                if (locale.Contains("ko", StringComparison.OrdinalIgnoreCase))
                    return s_cjkKoFallbacks;
                if (locale.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                    || locale.Contains("TW", StringComparison.OrdinalIgnoreCase)
                    || locale.Contains("HK", StringComparison.OrdinalIgnoreCase))
                    return s_cjkHantFallbacks;
            }
            return s_cjkHansFallbacks;
        }

        // 假名
        if (codePoint >= 0x3040 && codePoint <= 0x30FF)
            return s_kanaFallbacks;

        // 韩文
        if ((codePoint >= 0xAC00 && codePoint <= 0xD7AF) || (codePoint >= 0x1100 && codePoint <= 0x11FF))
            return s_hangulFallbacks;

        // 阿拉伯文 / 希伯来文 / 天城文 / 泰文
        if (codePoint >= 0x0600 && codePoint <= 0x06FF)
            return s_arabicFallbacks;
        if (codePoint >= 0x0590 && codePoint <= 0x05FF)
            return s_hebrewFallbacks;
        if (codePoint >= 0x0900 && codePoint <= 0x097F)
            return s_devanagariFallbacks;
        if (codePoint >= 0x0E00 && codePoint <= 0x0E7F)
            return s_thaiFallbacks;

        return Array.Empty<string>();
    }

    public override string? TryFindFontFile(string familyName, int weight, FontStyle style)
    {
        if (string.IsNullOrWhiteSpace(familyName)) return null;
        string trimmed = familyName.Trim();
        int weightBucket = Math.Clamp(((weight + 50) / 100) * 100, 100, 900);
        bool italic = style != FontStyle.Normal;
        var key = (trimmed, weightBucket, italic);

        lock (_lock)
        {
            if (_directCache.TryGetValue(key, out string? cached))
                return cached;
        }

        string? resolved = TryFindKnownStaticPath(trimmed) ?? TryFindViaCoreText(trimmed, weightBucket, italic);

        lock (_lock)
        {
            _directCache[key] = resolved;
        }
        return resolved;
    }

    public override PlatformGlyphSource? TryCreateGlyphSource(string path, string postScriptName, int glyphCount, int weight) =>
        IosCoreTextGlyphSource.TryCreate(path, postScriptName, glyphCount, weight);

    static string? TryFindKnownStaticPath(string familyName)
    {
        string[]? candidates = null;
        if (familyName.Equals("Helvetica", StringComparison.OrdinalIgnoreCase))
            candidates = s_helveticaPaths;
        else if (familyName.Equals("Helvetica Neue", StringComparison.OrdinalIgnoreCase)
            || familyName.Equals("HelveticaNeue", StringComparison.OrdinalIgnoreCase))
            candidates = s_helveticaNeuePaths;
        else if (familyName.Equals("PingFang SC", StringComparison.OrdinalIgnoreCase)
            || familyName.Equals("PingFang TC", StringComparison.OrdinalIgnoreCase)
            || familyName.Equals("PingFang HK", StringComparison.OrdinalIgnoreCase))
            candidates = s_pingFangPaths;
        else if (familyName.Equals("Menlo", StringComparison.OrdinalIgnoreCase))
            candidates = s_menloPaths;
        else if (familyName.Equals("Apple Color Emoji", StringComparison.OrdinalIgnoreCase))
            candidates = s_appleColorEmojiPaths;
        else if (familyName.Equals("Hiragino Sans", StringComparison.OrdinalIgnoreCase))
            candidates = s_hiraginoSansPaths;

        if (candidates is null) return null;
        for (int i = 0; i < candidates.Length; i++)
        {
            if (File.Exists(candidates[i]))
                return candidates[i];
        }
        return null;
    }

    static string? TryFindViaCoreText(string familyName, int weightBucket, bool italic)
    {
        try
        {
            float targetWeight = CssWeightToCoreText(weightBucket);

            // 1. 仅查询指定族名下的字体列表，避免枚举全系统所有族
            var fontNames = UIFont.FontNamesForFamilyName(familyName);
            if (fontNames is { Length: > 0 })
            {
                if (fontNames.Length == 1)
                {
                    using var singleDesc = new CTFontDescriptor(fontNames[0], 16f);
                    return TryGetDescriptorFilePath(singleDesc);
                }

                string? bestPath = null;
                double bestScore = double.MaxValue;
                for (int i = 0; i < fontNames.Length; i++)
                {
                    using var desc = new CTFontDescriptor(fontNames[i], 16f);
                    EvaluateDescriptor(desc, targetWeight, italic, ref bestPath, ref bestScore);
                }
                if (bestPath is not null) return bestPath;
            }

            // 2. 回退到单族 CTFontDescriptor 精确匹配（覆盖大小写差异或仅注册在 CoreText 的族名）
            using var queryDesc = new CTFontDescriptor(new CTFontDescriptorAttributes { FamilyName = familyName });
            var mandatory = s_familyMandatoryAttrs ??= new[] { CTFontDescriptorAttributeKey.FamilyName };
            var matches = queryDesc.GetMatchingFontDescriptors(mandatory);
            if (matches is { Length: > 0 })
            {
                string? bestPath = null;
                double bestScore = double.MaxValue;
                for (int i = 0; i < matches.Length; i++)
                {
                    var match = matches[i];
                    if (match is null) continue;
                    using (match)
                    {
                        EvaluateDescriptor(match, targetWeight, italic, ref bestPath, ref bestScore);
                    }
                }
                return bestPath;
            }
        }
        catch
        {
            // 受限环境下返回 null 交由上层回退
        }
        return null;
    }

    static void EvaluateDescriptor(CTFontDescriptor desc, float targetWeight, bool italic, ref string? bestPath, ref double bestScore)
    {
        string? path = TryGetDescriptorFilePath(desc);
        if (path is null) return;

        CTFontTraits? traits = desc.GetAttribute(CTFontDescriptorAttributeKey.Traits) is NSDictionary traitsDict
            ? new CTFontTraits(traitsDict)
            : desc.GetAttributes()?.Traits;
        var symbolic = traits?.SymbolicTraits ?? CTFontSymbolicTraits.None;
        bool descItalic = (symbolic & CTFontSymbolicTraits.Italic) != 0 || (traits?.Slant is > 0.01f);
        float descWeight = traits?.Weight ?? ((symbolic & CTFontSymbolicTraits.Bold) != 0 ? 0.40f : 0.0f);

        double score = Math.Abs(descWeight - targetWeight) + (descItalic == italic ? 0.0 : 10.0);
        if (score < bestScore)
        {
            bestScore = score;
            bestPath = path;
        }
    }

    static string? TryGetDescriptorFilePath(CTFontDescriptor desc)
    {
        // GetAttributes() 只含创建描述符时给出的属性，不会解析出 kCTFontURLAttribute；必须逐个查询
        if (desc.GetAttribute(CTFontDescriptorAttributeKey.Url) is NSUrl url)
            return ExtractValidFontPath(url);
        return ExtractValidFontPath(desc.GetAttributes()?.Url);
    }

    static string? ExtractValidFontPath(NSUrl? url)
    {
        if (url is { IsFileUrl: true, Path: { Length: > 0 } path }
            && HasFontExtension(path)
            && File.Exists(path))
        {
            return path;
        }
        return null;
    }

    static float CssWeightToCoreText(int weightBucket) => weightBucket switch
    {
        <= 100 => -0.80f,
        200 => -0.60f,
        300 => -0.40f,
        400 => 0.00f,
        500 => 0.23f,
        600 => 0.30f,
        700 => 0.40f,
        800 => 0.56f,
        _ => 0.62f,
    };

    sealed class DirectCacheKeyComparer : IEqualityComparer<(string Family, int WeightBucket, bool Italic)>
    {
        public static readonly DirectCacheKeyComparer Instance = new();

        public bool Equals((string Family, int WeightBucket, bool Italic) x, (string Family, int WeightBucket, bool Italic) y) =>
            x.WeightBucket == y.WeightBucket
            && x.Italic == y.Italic
            && StringComparer.OrdinalIgnoreCase.Equals(x.Family, y.Family);

        public int GetHashCode((string Family, int WeightBucket, bool Italic) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Family), obj.WeightBucket, obj.Italic);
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
                        if (TryGetDescriptorFilePath(desc) is { } path && seen.Add(path))
                            files.Add(path);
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
