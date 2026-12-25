using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Text;
using AwAUI.Unicode;

namespace AwAUI.Text;

/// <summary>
/// 系统字体：按操作系统约定的字体目录枚举字体文件，并按文字与语言环境给出回退族名（design/19「字体回退」）。
/// 只枚举路径，字型由 <see cref="FontCollection"/> 按需加载。平台后端没有系统字体（Web、Headless）时使用 <see cref="SystemFontProvider.Empty"/>。
/// </summary>
public static class SystemFonts
{
    static readonly Lazy<SystemFontProvider> s_default = new(
        () => new DirectorySystemFontProvider(GetDefaultDirectories()));

    /// <summary>当前操作系统的系统字体提供者（延迟枚举，第一次用到字体时才访问磁盘）。</summary>
    public static SystemFontProvider Default => s_default.Value;

    /// <summary>创建一个接入系统字体的字体集合：应用注册的字体优先，缺字时回退到系统字体。</summary>
    public static FontCollection CreateCollection() => new() { SystemFonts = Default };

    /// <summary>
    /// 在目录扫描之上接入平台层的原生字体服务（CoreText、fontconfig、DirectWrite）：原生查询优先，
    /// 查不到或失败时退回 <see cref="DirectorySystemFontProvider"/> 的行为。<paramref name="native"/> 为 null 时返回 <see cref="Default"/>。
    /// </summary>
    public static SystemFontProvider CreateProvider(SystemFontProvider? native) =>
        native is null ? Default : new DirectorySystemFontProvider(GetDefaultDirectories(), native);

    /// <summary>当前操作系统的字体目录（可能包含不存在或空的目录）。</summary>
    public static IReadOnlyList<string> GetDefaultDirectories() =>
        GetDefaultDirectories(
            IsAndroidPlatform(),
            IsIosPlatform(),
            IsMacOsPlatform(),
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            IsHarmonyOsPlatform());

    /// <summary>按目标平台标识返回默认字体目录（供跨平台单元测试与移动端提供者复用）。</summary>
    internal static IReadOnlyList<string> GetDefaultDirectories(
        bool isAndroid, bool isIos, bool isMacOs, bool isWindows, bool isHarmonyOs = false)
    {
        var dirs = new List<string>();
        if (isHarmonyOs)
        {
            dirs.Add("/system/fonts");
            dirs.Add("/system/etc/fonts");
            dirs.Add("/data/service/el1/public/for-all-app/fonts");
        }
        else if (isAndroid)
        {
            dirs.Add("/system/fonts");
            dirs.Add("/system/product/fonts");
            dirs.Add("/product/fonts");
            dirs.Add("/vendor/fonts");
            dirs.Add("/data/fonts/files");
        }
        else if (isIos)
        {
            dirs.Add("/System/Library/Fonts");
            dirs.Add("/System/Library/Fonts/Core");
            dirs.Add("/System/Library/Fonts/CoreAddition");
            dirs.Add("/System/Library/Fonts/CoreUI");
            dirs.Add("/System/Library/Fonts/LanguageSupport");
            dirs.Add("/Library/Fonts");
        }
        else if (isMacOs)
        {
            dirs.Add("/System/Library/Fonts");
            dirs.Add("/System/Library/Fonts/Supplemental");
            // macOS 14/15/26 ships PingFang.ttc and other CJK system fonts under MobileAsset Font7/Font8.
            if (Directory.Exists("/System/Library/AssetsV2/com_apple_MobileAsset_Font8"))
                dirs.Add("/System/Library/AssetsV2/com_apple_MobileAsset_Font8");
            if (Directory.Exists("/System/Library/AssetsV2/com_apple_MobileAsset_Font7"))
                dirs.Add("/System/Library/AssetsV2/com_apple_MobileAsset_Font7");
            dirs.Add("/Library/Fonts");
            AddUserDir(dirs, "Library", "Fonts");
        }
        else if (isWindows)
        {
            // Prefer environment variables on Windows to avoid loading shell32.dll + windows.storage.dll (~16 MB) via SHGetKnownFolderPath.
            var windir = Environment.GetEnvironmentVariable("WINDIR");
            if (string.IsNullOrEmpty(windir)) windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (windir.Length > 0) dirs.Add(Path.Combine(windir, "Fonts"));
            var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (string.IsNullOrEmpty(local)) local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (local.Length > 0) dirs.Add(Path.Combine(local, "Microsoft", "Windows", "Fonts"));
        }
        else
        {
            dirs.Add("/usr/share/fonts");
            dirs.Add("/usr/local/share/fonts");
            AddUserDir(dirs, ".fonts");
            AddUserDir(dirs, ".local", "share", "fonts");
        }
        return dirs;

        static void AddUserDir(List<string> dirs, params string[] parts)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length > 0) dirs.Add(Path.Combine(home, Path.Combine(parts)));
        }
    }

    internal static bool IsAndroidPlatform()
    {
#if NET8_0_OR_GREATER
        return OperatingSystem.IsAndroid();
#else
        return RuntimeInformation.IsOSPlatform(OSPlatform.Create("ANDROID"));
#endif
    }

    internal static bool IsIosPlatform()
    {
#if NET8_0_OR_GREATER
        return OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst();
#else
        return RuntimeInformation.IsOSPlatform(OSPlatform.Create("IOS"))
            || RuntimeInformation.IsOSPlatform(OSPlatform.Create("MACCATALYST"));
#endif
    }

    internal static bool IsMacOsPlatform()
    {
#if NET8_0_OR_GREATER
        return OperatingSystem.IsMacOS();
#else
        return RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && !IsIosPlatform();
#endif
    }

    internal static bool IsHarmonyOsPlatform()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Create("OHOS"))
            || RuntimeInformation.IsOSPlatform(OSPlatform.Create("HARMONYOS")))
            return true;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return false;
        return File.Exists("/system/fonts/HarmonyOS_Sans.ttf")
            || File.Exists("/system/fonts/HarmonyOS_Sans_SC.ttf")
            || File.Exists("/system/etc/param/ohos.para");
    }
}

/// <summary>
/// 扫描一组目录（递归）的 <see cref="SystemFontProvider"/>：字体文件在第一次访问时枚举并缓存。
/// 回退族名按文字（UAX #24）给出各平台的常见字体，顺序即优先级；族名是否存在由 <see cref="FontCollection"/> 解析时校验。
/// </summary>
public sealed class DirectorySystemFontProvider : SystemFontProvider
{
    static readonly string[] s_extensions = { ".ttf", ".otf", ".ttc", ".otc" };

    readonly IReadOnlyList<string> _directories;
    readonly object _lock = new();
    readonly SystemFontProvider? _native;
    IReadOnlyList<string>? _files;

    public DirectorySystemFontProvider(IEnumerable<string> directories)
        : this(directories, null)
    {
    }

    /// <param name="directories">扫描的字体目录。</param>
    /// <param name="native">平台的原生字体服务，见 <see cref="SystemFonts.CreateProvider"/>。</param>
    public DirectorySystemFontProvider(IEnumerable<string> directories, SystemFontProvider? native)
    {
        _native = native;
        _directories = directories as IReadOnlyList<string> ?? new List<string>(directories ?? Array.Empty<string>());
    }

    public override IReadOnlyList<string> FontFiles
    {
        get
        {
            lock (_lock) return _files ??= Enumerate();
        }
    }

    public override bool TryMatchFont(string familyName, int weight, FontStyle style, out SystemFontFile font)
    {
        font = default;
        if (_native is null) return false;
        // Windows 常用字体的零枚举直探保持优先，不为它们建立 DirectWrite 字体集合
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && !string.IsNullOrWhiteSpace(familyName)
            && TryFindDirectWindowsFontFile(NormalizeFamilyKey(familyName), weight, style) is not null)
            return false;
        try
        {
            return _native.TryMatchFont(familyName, weight, style, out font);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    public override bool TryMatchFallbackFont(int codePoint, string? locale, int weight, FontStyle style, out SystemFontFile font)
    {
        font = default;
        if (_native is null) return false;
        try
        {
            return _native.TryMatchFallbackFont(codePoint, locale, weight, style, out font);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    public override PlatformGlyphSource? TryCreateGlyphSource(string path, string postScriptName, int glyphCount, int weight)
    {
        try
        {
            return _native?.TryCreateGlyphSource(path, postScriptName, glyphCount, weight);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    public override string? DefaultFamilyName => NativeDefaultFamilyName() ??
        GetDefaultFamilyName(
            SystemFonts.IsAndroidPlatform(),
            SystemFonts.IsIosPlatform(),
            SystemFonts.IsMacOsPlatform(),
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            SystemFonts.IsHarmonyOsPlatform());

    string? NativeDefaultFamilyName()
    {
        try
        {
            return _native?.DefaultFamilyName;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    internal static string GetDefaultFamilyName(
        bool isAndroid, bool isIos, bool isMacOs, bool isWindows, bool isHarmonyOs = false)
    {
        if (isHarmonyOs) return "HarmonyOS Sans";
        if (isAndroid) return "Roboto";
        // 界面字体：macOS / iOS 的系统字体是 .AppleSystemUIFont / .SFUI（没有常规族名），不接入 CoreText 时用 Helvetica
        if (isIos || isMacOs) return "Helvetica";
        if (isWindows) return "Segoe UI";
        return "DejaVu Sans";
    }

    static readonly string[] s_arabicFallbacks = { "Geeza Pro", "Noto Sans Arabic", "Segoe UI", "Tahoma", "DejaVu Sans" };
    static readonly string[] s_hebrewFallbacks = { "Arial Hebrew", "Noto Sans Hebrew", "Segoe UI", "DejaVu Sans" };
    static readonly string[] s_indicFallbacks = { "Kohinoor Devanagari", "Nirmala UI", "Noto Sans Devanagari", "DejaVu Sans" };
    static readonly string[] s_thaiFallbacks = { "Thonburi", "Leelawadee UI", "Noto Sans Thai", "DejaVu Sans" };
    static readonly string[] s_armenianFallbacks = { "Mshtakan", "Segoe UI", "Noto Sans Armenian", "DejaVu Sans" };
    static readonly string[] s_georgianFallbacks = { "Sylfaen", "Noto Sans Georgian", "DejaVu Sans" };
    static readonly string[] s_emojiFallbacksApple = { "Apple Color Emoji", "Segoe UI Emoji", "Noto Color Emoji", "Noto Emoji" };
    static readonly string[] s_emojiFallbacksWindows = { "Segoe UI Emoji", "Noto Color Emoji", "Apple Color Emoji", "Noto Emoji" };
    static readonly string[] s_emojiFallbacksOther = { "Noto Color Emoji", "Segoe UI Emoji", "Apple Color Emoji", "Noto Emoji" };

    static string[] EmojiFallbacks() =>
        SystemFonts.IsMacOsPlatform() || SystemFonts.IsIosPlatform() ? s_emojiFallbacksApple
        : RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? s_emojiFallbacksWindows
        : s_emojiFallbacksOther;
    static readonly string[] s_japaneseFallbacks = { "Hiragino Sans", "Hiragino Kaku Gothic ProN", "Noto Sans CJK JP", "Noto Sans JP", "Yu Gothic", "Meiryo", "MS Gothic" };
    static readonly string[] s_koreanFallbacks = { "Apple SD Gothic Neo", "Noto Sans CJK KR", "Noto Sans KR", "Malgun Gothic", "NanumGothic" };
    static readonly string[] s_hanSimplifiedApple = { "PingFang SC", "Hiragino Sans GB", "HarmonyOS Sans SC", "Noto Sans CJK SC", "Noto Sans SC", "Source Han Sans SC", "Heiti SC", "STHeiti" };
    static readonly string[] s_hanSimplifiedWindows = { "Microsoft YaHei", "SimSun", "SimHei", "HarmonyOS Sans SC", "Noto Sans CJK SC", "Noto Sans SC", "Source Han Sans SC" };
    static readonly string[] s_hanSimplifiedOther = { "HarmonyOS Sans SC", "Noto Sans CJK SC", "Noto Sans SC", "Source Han Sans SC", "WenQuanYi Micro Hei", "Droid Sans Fallback", "PingFang SC", "Microsoft YaHei", "SimHei", "SimSun" };
    static readonly string[] s_hanTraditionalApple = { "PingFang TC", "Heiti TC", "HarmonyOS Sans TC", "Noto Sans CJK TC", "Noto Sans TC", "Source Han Sans TC" };
    static readonly string[] s_hanTraditionalWindows = { "Microsoft JhengHei", "HarmonyOS Sans TC", "Noto Sans CJK TC", "Noto Sans TC", "Source Han Sans TC" };
    static readonly string[] s_hanTraditionalOther = { "HarmonyOS Sans TC", "Noto Sans CJK TC", "Noto Sans TC", "Source Han Sans TC", "PingFang TC", "Microsoft JhengHei", "Heiti TC" };
    static readonly string[] s_hanDefaultOther = Combine(s_hanSimplifiedOther, s_hanTraditionalOther, s_japaneseFallbacks, s_koreanFallbacks);
    static readonly string[] s_hanDefaultApple = Combine(s_hanSimplifiedApple, s_hanTraditionalApple, s_japaneseFallbacks, s_koreanFallbacks);
    static readonly string[] s_hanDefaultWindows = Combine(s_hanSimplifiedWindows, s_hanTraditionalWindows, s_japaneseFallbacks, s_koreanFallbacks);

    static string[] Combine(params string[][] arrays)
    {
        int total = 0;
        for (int i = 0; i < arrays.Length; i++) total += arrays[i].Length;
        var result = new string[total];
        int offset = 0;
        for (int i = 0; i < arrays.Length; i++)
        {
            Array.Copy(arrays[i], 0, result, offset, arrays[i].Length);
            offset += arrays[i].Length;
        }
        return result;
    }

    public override IReadOnlyList<string> GetFallbackFamilies(int codePoint, string? locale)
    {
        var (simplified, traditional, japanese, korean) = ResolveCjkLocale(locale);
        // 汉字标点与全角形式（，。、「」【】等）的 Script 是 Common，但只有 CJK 字体收录
        if (IsCjkPunctuation(codePoint)) return Han(simplified, traditional, japanese, korean);
        var script = UnicodeData.GetScript(codePoint);
        return script switch
        {
            Script.Han => Han(simplified, traditional, japanese, korean),
            Script.Hiragana or Script.Katakana or Script.Bopomofo => s_japaneseFallbacks,
            Script.Hangul => s_koreanFallbacks,
            Script.Arabic or Script.Syriac or Script.Nko or Script.Thaana or Script.Mongolian => s_arabicFallbacks,
            Script.Hebrew => s_hebrewFallbacks,
            Script.Devanagari or Script.Bengali or Script.Gurmukhi or Script.Gujarati or Script.Oriya or Script.Tamil
                or Script.Telugu or Script.Kannada or Script.Malayalam or Script.Sinhala => s_indicFallbacks,
            Script.Thai or Script.Lao or Script.Khmer or Script.Myanmar => s_thaiFallbacks,
            Script.Armenian => s_armenianFallbacks,
            Script.Georgian => s_georgianFallbacks,
            _ => IsEmojiCandidate(codePoint) ? EmojiFallbacks() : Array.Empty<string>(),
        };
    }

    /// <summary>Android / Windows 常用系统字体零枚举直探。</summary>
    public override string? TryFindFontFile(string familyName, int weight, FontStyle style)
    {
        if (string.IsNullOrWhiteSpace(familyName)) return null;
        string normalized = NormalizeFamilyKey(familyName);
        if (normalized.Length == 0) return null;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return TryFindDirectWindowsFontFile(normalized, weight, style);

        if (SystemFonts.IsAndroidPlatform())
            return TryFindDirectAndroidFontFile(normalized, weight, style);

        return null;
    }

    /// <summary>Android <c>/system/etc/fonts.xml</c> 快速家族索引，避免逐一打开数百个系统字体文件读取 name 表。</summary>
    public override IReadOnlyDictionary<string, IReadOnlyList<string>>? TryBuildFamilyIndex()
    {
        if (!SystemFonts.IsAndroidPlatform()) return null;
        if (FindSystemFontsDirectory(_directories, "/system/fonts") is null) return null;
        return TryReadAndroidFontsXmlMap();
    }

    static string NormalizeFamilyKey(string name)
    {
        Span<char> buffer = name.Length <= 128 ? stackalloc char[name.Length] : new char[name.Length];
        int n = 0;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsLetterOrDigit(c)) buffer[n++] = char.ToLowerInvariant(c);
        }
        return n == 0 ? string.Empty : new string(buffer.Slice(0, n));
    }

    string? TryFindDirectAndroidFontFile(string normalizedFamily, int weight, FontStyle style)
    {
        string? fontsDir = FindSystemFontsDirectory(_directories, "/system/fonts");
        if (fontsDir is null) return null;

        bool italic = style != FontStyle.Normal;
        ReadOnlySpan<string> candidates = normalizedFamily switch
        {
            "roboto" or "sansserif" or "systemui" => italic
                ? (weight >= 600
                    ? new[] { "Roboto-BoldItalic.ttf", "RobotoStatic-Regular.ttf", "Roboto-Regular.ttf" }
                    : weight >= 500
                        ? new[] { "Roboto-MediumItalic.ttf", "Roboto-Italic.ttf", "Roboto-Regular.ttf" }
                        : new[] { "Roboto-Italic.ttf", "Roboto-Regular.ttf" })
                : (weight >= 800
                    ? new[] { "Roboto-Black.ttf", "Roboto-Bold.ttf", "Roboto-Regular.ttf" }
                    : weight >= 600
                        ? new[] { "Roboto-Bold.ttf", "Roboto-Regular.ttf" }
                        : weight >= 500
                            ? new[] { "Roboto-Medium.ttf", "Roboto-Regular.ttf" }
                            : weight <= 300
                                ? new[] { "Roboto-Light.ttf", "Roboto-Regular.ttf" }
                                : new[] { "Roboto-Regular.ttf", "RobotoStatic-Regular.ttf" }),
            "robotomono" or "droidsansmono" or "monospace" => new[] { "DroidSansMono.ttf", "RobotoMono-Regular.ttf", "CutiveMono.ttf" },
            "notoserif" or "serif" => italic
                ? (weight >= 600 ? new[] { "NotoSerif-BoldItalic.ttf", "NotoSerif-Regular.ttf" } : new[] { "NotoSerif-Italic.ttf", "NotoSerif-Regular.ttf" })
                : (weight >= 600 ? new[] { "NotoSerif-Bold.ttf", "NotoSerif-Regular.ttf" } : new[] { "NotoSerif-Regular.ttf" }),
            "notosanscjksc" or "notosanssc" or "notosanscjktc" or "notosanscjkjp" or "notosanscjkkr" =>
                new[] { "NotoSansCJK-Regular.ttc", "NotoSansSC-Regular.otf", "DroidSansFallback.ttf" },
            "droidsansfallback" => new[] { "DroidSansFallback.ttf" },
            "notocoloremoji" or "notoemoji" => new[] { "NotoColorEmoji.ttf", "NotoColorEmojiFlags.ttf" },
            _ => default,
        };

        for (int i = 0; i < candidates.Length; i++)
        {
            string full = Path.Combine(fontsDir, candidates[i]);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    static IReadOnlyDictionary<string, IReadOnlyList<string>>? TryReadAndroidFontsXmlMap()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var aliases = new List<(string Name, string To)>();

        ParseAndroidFontsXml("/system/etc/fonts.xml", "/system/fonts", map, aliases);
        ParseAndroidFontsXml("/system/etc/font_fallback.xml", "/system/fonts", map, aliases);

        for (int i = 0; i < aliases.Count; i++)
        {
            var (name, to) = aliases[i];
            if (map.TryGetValue(to, out var targetPaths))
            {
                for (int j = 0; j < targetPaths.Count; j++)
                    AddToMap(map, name, targetPaths[j]);
            }
        }

        if (map.Count == 0) return null;
        var result = new Dictionary<string, IReadOnlyList<string>>(map.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in map)
            result[kv.Key] = kv.Value;
        return result;
    }

    /// <summary>
    /// 解析 Android 字体配置中的命名族与别名。API 31 起可变字体的 <c>&lt;font&gt;</c> 在文件名之后带 <c>&lt;axis/&gt;</c> 子元素，
    /// 文件名只取到第一个子元素为止。
    /// </summary>
    internal static void ParseAndroidFontsXml(string xmlPath, string fontsDir, Dictionary<string, List<string>> map, List<(string Name, string To)> aliases)
    {
        if (!File.Exists(xmlPath)) return;
        string content;
        try { content = File.ReadAllText(xmlPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }

        string? currentFamily = null;
        int pos = 0;
        while (pos < content.Length)
        {
            int lt = content.IndexOf('<', pos);
            if (lt < 0) break;
            int gt = content.IndexOf('>', lt + 1);
            if (gt < 0) break;

            ReadOnlySpan<char> tag = content.AsSpan(lt + 1, gt - lt - 1).Trim();
            pos = gt + 1;

            if (tag.StartsWith("!--".AsSpan(), StringComparison.Ordinal))
            {
                int commentEnd = content.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                if (commentEnd < 0) break;
                pos = commentEnd + 3;
                continue;
            }
            if (tag.StartsWith("/family".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                currentFamily = null;
                continue;
            }
            if (tag.StartsWith("family".AsSpan(), StringComparison.OrdinalIgnoreCase)
                && (tag.Length == 6 || char.IsWhiteSpace(tag[6])))
            {
                currentFamily = ExtractXmlAttribute(tag, "name");
                continue;
            }
            if (tag.StartsWith("alias".AsSpan(), StringComparison.OrdinalIgnoreCase)
                && tag.Length > 5 && char.IsWhiteSpace(tag[5]))
            {
                string? name = ExtractXmlAttribute(tag, "name");
                string? to = ExtractXmlAttribute(tag, "to");
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(to))
                    aliases.Add((name!, to!));
                continue;
            }
            if (currentFamily is not null
                && tag.StartsWith("font".AsSpan(), StringComparison.OrdinalIgnoreCase)
                && (tag.Length == 4 || char.IsWhiteSpace(tag[4]))
                && !tag.EndsWith("/".AsSpan(), StringComparison.Ordinal))
            {
                int closeFont = content.IndexOf("</font", pos, StringComparison.OrdinalIgnoreCase);
                if (closeFont < 0) continue;
                int textEnd = content.IndexOf('<', pos);
                string fileName = content.Substring(pos, textEnd - pos).Trim();
                pos = closeFont + 6;
                if (fileName.Length == 0 || !HasFontExtension(fileName)) continue;
                string fullPath = Path.IsPathRooted(fileName) ? fileName : Path.Combine(fontsDir, fileName);
                if (File.Exists(fullPath))
                    AddToMap(map, currentFamily, fullPath);
            }
        }
    }

    static string? ExtractXmlAttribute(ReadOnlySpan<char> tag, string attrName)
    {
        int idx = 0;
        while (idx < tag.Length)
        {
            int found = tag.Slice(idx).IndexOf(attrName.AsSpan(), StringComparison.OrdinalIgnoreCase);
            if (found < 0) return null;
            int abs = idx + found;
            bool boundaryOk = abs == 0 || char.IsWhiteSpace(tag[abs - 1]);
            int after = abs + attrName.Length;
            idx = after;
            if (!boundaryOk) continue;
            while (after < tag.Length && char.IsWhiteSpace(tag[after])) after++;
            if (after >= tag.Length || tag[after] != '=') continue;
            after++;
            while (after < tag.Length && char.IsWhiteSpace(tag[after])) after++;
            if (after >= tag.Length) return null;
            char quote = tag[after];
            if (quote != '"' && quote != '\'') continue;
            int valStart = after + 1;
            int valEnd = tag.Slice(valStart).IndexOf(quote);
            if (valEnd < 0) return null;
            return tag.Slice(valStart, valEnd).ToString();
        }
        return null;
    }

    IReadOnlyList<string> Enumerate()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<string>();
        foreach (var dir in _directories)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (!HasFontExtension(file)) continue;
                    if (seen.Add(file)) files.Add(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 目录不可读：跳过（系统字体目录偶尔包含无法访问的链接）
            }
        }
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    static bool HasFontExtension(string file)
    {
        foreach (var ext in s_extensions)
            if (file.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>汉字标点、全角形式与竖排标点所在的区块（Script 为 Common，但通常只有 CJK 字体收录）。</summary>
    /// <summary>
    /// 应先查找 emoji 字体的码点：U+1F000 之后的符号区，以及分散在 BMP 中的 emoji（© ‼ ⌚ ☀ ❤ ⭐ 等）。
    /// 数字、# 与 * 也有 Emoji 属性，但单独出现时是普通文本，不在此列。
    /// </summary>
    static bool IsEmojiCandidate(int codePoint) =>
        codePoint >= 0x1F000 || codePoint >= 0x80 && (UnicodeData.IsEmoji(codePoint) || UnicodeData.IsExtendedPictographic(codePoint));

    static bool IsCjkPunctuation(int codePoint) =>
        codePoint is >= 0x2E80 and <= 0x2EFF      // CJK Radicals Supplement
            or >= 0x3000 and <= 0x303F            // CJK Symbols and Punctuation
            or >= 0xFE30 and <= 0xFE4F            // CJK Compatibility Forms
            or >= 0xFF00 and <= 0xFFEF            // Halfwidth and Fullwidth Forms
            or >= 0xFE10 and <= 0xFE1F;           // Vertical Forms

    // ---------------------------------------------------------------- 语言 → 汉字变体

    /// <summary>从 BCP 47 标签解析汉字变体偏好：简体（zh 大陆/新加坡）、繁体（zh-TW/HK/MO 与 Hant）、日本、韩国。</summary>
    static (bool Simplified, bool Traditional, bool Japanese, bool Korean) ResolveCjkLocale(string? locale)
    {
        if (string.IsNullOrEmpty(locale)) return (true, true, true, true);
        var parts = locale!.Replace('_', '-').Split('-');
        bool simplified = false, traditional = false, japanese = false, korean = false;
        foreach (var part in parts)
        {
            if (part.Equals("Hant", StringComparison.OrdinalIgnoreCase) || part.Equals("TW", StringComparison.OrdinalIgnoreCase)
                || part.Equals("HK", StringComparison.OrdinalIgnoreCase) || part.Equals("MO", StringComparison.OrdinalIgnoreCase))
                traditional = true;
            else if (part.Equals("Hans", StringComparison.OrdinalIgnoreCase) || part.Equals("CN", StringComparison.OrdinalIgnoreCase)
                || part.Equals("SG", StringComparison.OrdinalIgnoreCase))
                simplified = true;
            else if (part.Equals("ja", StringComparison.OrdinalIgnoreCase) || part.Equals("Jpan", StringComparison.OrdinalIgnoreCase))
                japanese = true;
            else if (part.Equals("ko", StringComparison.OrdinalIgnoreCase) || part.Equals("Kore", StringComparison.OrdinalIgnoreCase))
                korean = true;
        }
        if (!simplified && !traditional && !japanese && !korean) simplified = true;   // 未知语言：简体优先
        return (simplified, traditional, japanese, korean);
    }

    static IReadOnlyList<string> Han(bool simplified, bool traditional, bool japanese, bool korean)
    {
        bool isApple = SystemFonts.IsMacOsPlatform() || SystemFonts.IsIosPlatform();
        bool isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        if (simplified && traditional && japanese && korean)
            return isApple ? s_hanDefaultApple : isWindows ? s_hanDefaultWindows : s_hanDefaultOther;
        if (simplified && !traditional && !japanese && !korean)
            return isApple ? s_hanSimplifiedApple : isWindows ? s_hanSimplifiedWindows : s_hanSimplifiedOther;
        if (!simplified && traditional && !japanese && !korean)
            return isApple ? s_hanTraditionalApple : isWindows ? s_hanTraditionalWindows : s_hanTraditionalOther;
        if (!simplified && !traditional && japanese && !korean)
            return s_japaneseFallbacks;
        if (!simplified && !traditional && !japanese && korean)
            return s_koreanFallbacks;

        var families = new List<string>(24);
        if (simplified)
            families.AddRange(isApple ? s_hanSimplifiedApple : isWindows ? s_hanSimplifiedWindows : s_hanSimplifiedOther);
        if (traditional)
            families.AddRange(isApple ? s_hanTraditionalApple : isWindows ? s_hanTraditionalWindows : s_hanTraditionalOther);
        if (japanese) families.AddRange(s_japaneseFallbacks);
        if (korean) families.AddRange(s_koreanFallbacks);
        return families;
    }

    // ---------------------------------------------------------------- Windows 零枚举直探 & 注册表索引

    /// <summary>
    /// Windows 常用系统字体直探：按（规范化族名、字重、斜体）直接定位精确文件路径（单次 File.Exists），
    /// 避免启动阶段枚举 C:\Windows\Fonts 下全部 500+ 文件并一次性 mmap 6–8 个未使用的字重变体。
    /// 仅当提供者包含 Windows 字体目录时生效，测试目录不受影响。
    /// </summary>
    internal string? TryFindDirectWindowsFontFile(string normalizedFamily, int weight, FontStyle style)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
        string? fontsDir = FindWindowsFontsDirectory();
        if (fontsDir is null) return null;

        bool italic = style != FontStyle.Normal;
        string? fileName = normalizedFamily switch
        {
            "segoeui" => italic
                ? (weight >= 600 ? "segoeuiz.ttf" : "segoeuii.ttf")
                : weight >= 850 ? "seguibl.ttf"
                : weight >= 650 ? "segoeuib.ttf"
                : weight >= 550 ? "seguisb.ttf"
                : weight <= 325 ? "segoeuil.ttf"
                : weight <= 375 ? "segoeuisl.ttf"
                : "segoeui.ttf",
            "consolas" => italic
                ? (weight >= 600 ? "consolaz.ttf" : "consolai.ttf")
                : (weight >= 600 ? "consolab.ttf" : "consola.ttf"),
            "arial" => italic
                ? (weight >= 600 ? "arialbi.ttf" : "ariali.ttf")
                : (weight >= 600 ? "arialbd.ttf" : "arial.ttf"),
            "tahoma" => weight >= 600 ? "tahomabd.ttf" : "tahoma.ttf",
            "microsoftyahei" => weight >= 600 ? "msyhbd.ttc" : weight <= 350 ? "msyhl.ttc" : "msyh.ttc",
            "segoeuiemoji" => "seguiemj.ttf",
            "segoeuisymbol" => "seguisym.ttf",
            "cascadiamono" => "CascadiaMono.ttf",
            "cascadiacode" => "CascadiaCode.ttf",
            "timesnewroman" => italic
                ? (weight >= 600 ? "timesbi.ttf" : "timesi.ttf")
                : (weight >= 600 ? "timesbd.ttf" : "times.ttf"),
            "couriernew" => italic
                ? (weight >= 600 ? "courbi.ttf" : "couri.ttf")
                : (weight >= 600 ? "courbd.ttf" : "cour.ttf"),
            "verdana" => italic
                ? (weight >= 600 ? "verdanaz.ttf" : "verdanai.ttf")
                : (weight >= 600 ? "verdanab.ttf" : "verdana.ttf"),
            "calibri" => italic
                ? (weight >= 600 ? "calibriz.ttf" : "calibrii.ttf")
                : (weight >= 600 ? "calibrib.ttf" : "calibri.ttf"),
            _ => null,
        };
        if (fileName is null) return null;

        string candidate = Path.Combine(fontsDir, fileName);
        if (File.Exists(candidate)) return candidate;
        // 某些精简系统缺 Semibold / Black 等子变体时，Segoe UI 回退到 Regular
        if (normalizedFamily == "segoeui" && fileName != "segoeui.ttf")
        {
            string fallback = Path.Combine(fontsDir, "segoeui.ttf");
            if (File.Exists(fallback)) return fallback;
        }
        return null;
    }

    string? _windowsFontsDirectory;
    bool _windowsFontsDirectoryResolved;

    /// <summary>
    /// 提供者目录中的 Windows 系统字体目录（<c>%WINDIR%\Fonts</c>）。注册表映射与直探文件名只对它成立：
    /// 其他同样以 <c>Fonts</c> 结尾的目录（应用自带的字体、测试字体目录）必须按目录内容枚举。
    /// </summary>
    string? FindWindowsFontsDirectory()
    {
        if (!_windowsFontsDirectoryResolved)
        {
            var windir = Environment.GetEnvironmentVariable("WINDIR");
            if (string.IsNullOrEmpty(windir)) windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            _windowsFontsDirectory = FindSystemFontsDirectory(_directories, string.IsNullOrEmpty(windir) ? null : Path.Combine(windir, "Fonts"));
            _windowsFontsDirectoryResolved = true;
        }
        return _windowsFontsDirectory;
    }

    /// <summary>在 <paramref name="directories"/> 中找与 <paramref name="systemFontsDirectory"/> 相同（不区分大小写、忽略结尾分隔符）的目录。</summary>
    internal static string? FindSystemFontsDirectory(IReadOnlyList<string> directories, string? systemFontsDirectory)
    {
        if (string.IsNullOrEmpty(systemFontsDirectory)) return null;
        string? system = NormalizeDirectory(systemFontsDirectory!);
        if (system is null) return null;
        for (int i = 0; i < directories.Count; i++)
        {
            var dir = directories[i];
            if (string.IsNullOrEmpty(dir)) continue;
            if (string.Equals(NormalizeDirectory(dir), system, StringComparison.OrdinalIgnoreCase)) return dir;
        }
        return null;

        static string? NormalizeDirectory(string dir)
        {
            try { return Path.GetFullPath(dir).TrimEnd('\\', '/'); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Windows 全量索引快路径：直接读取 HKLM / HKCU 的 Fonts 注册表映射（&lt;1 ms），
    /// 避免同步打开并解析 C:\Windows\Fonts 下全部 500+ 个字体文件的 name 表。
    /// 返回 (家族名 → 字体文件路径列表)；非 Windows 或非系统字体目录返回 null。
    /// </summary>
    internal Dictionary<string, List<string>>? TryReadWindowsRegistryFontMap()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
        string? fontsDir = FindWindowsFontsDirectory();
        if (fontsDir is null) return null;

        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        ReadRegistryFontsHive(new IntPtr(unchecked((int)0x80000002)), fontsDir, map); // HKEY_LOCAL_MACHINE
        ReadRegistryFontsHive(new IntPtr(unchecked((int)0x80000001)), fontsDir, map); // HKEY_CURRENT_USER
        return map.Count > 0 ? map : null;
    }

    static unsafe void ReadRegistryFontsHive(IntPtr rootHive, string fontsDir, Dictionary<string, List<string>> map)
    {
        const string SubKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
        const uint KeyRead = 0x20019;
        const uint RegSz = 1;
        const uint RegExpandSz = 2;

        IntPtr hKey = IntPtr.Zero;
        fixed (char* subKeyPtr = SubKey)
        {
            if (Advapi32Fonts.RegOpenKeyExW(rootHive, subKeyPtr, 0, KeyRead, out hKey) != 0 || hKey == IntPtr.Zero)
                return;
        }
        try
        {
            char* nameBuf = stackalloc char[256];
            byte* dataBuf = stackalloc byte[1024];
            for (uint index = 0; ; index++)
            {
                uint nameLen = 256;
                uint dataLen = 1024;
                uint type = 0;
                int status = Advapi32Fonts.RegEnumValueW(hKey, index, nameBuf, ref nameLen, IntPtr.Zero, ref type, dataBuf, ref dataLen);
                if (status != 0) break;
                if (type != RegSz && type != RegExpandSz || nameLen == 0 || dataLen < 2) continue;

                string valueName = new string(nameBuf, 0, (int)nameLen);
                int dataChars = (int)(dataLen / 2);
                char* dataPtr = (char*)dataBuf;
                while (dataChars > 0 && dataPtr[dataChars - 1] == '\0') dataChars--;
                if (dataChars <= 0) continue;
                string fileSpec = new string(dataPtr, 0, dataChars).Trim();
                if (type == RegExpandSz) fileSpec = Environment.ExpandEnvironmentVariables(fileSpec);
                if (!HasFontExtension(fileSpec)) continue;
                string fullPath = Path.IsPathRooted(fileSpec) ? fileSpec : Path.Combine(fontsDir, fileSpec);
                AddRegistryFontNames(valueName, fullPath, map);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        finally
        {
            Advapi32Fonts.RegCloseKey(hKey);
        }
    }

    static void AddRegistryFontNames(string valueName, string fullPath, Dictionary<string, List<string>> map)
    {
        // 注册表值名常见形态："Segoe UI Bold (TrueType)"、"Microsoft YaHei & Microsoft YaHei UI (TrueType)"
        int paren = valueName.LastIndexOf('(');
        string clean = (paren > 0 ? valueName.Substring(0, paren) : valueName).Trim();
        if (clean.Length == 0) return;

        int start = 0;
        while (start < clean.Length)
        {
            int amp = clean.IndexOf('&', start);
            string part = (amp >= 0 ? clean.Substring(start, amp - start) : clean.Substring(start)).Trim();
            start = amp >= 0 ? amp + 1 : clean.Length;
            if (part.Length == 0) continue;
            AddToMap(map, part, fullPath);
            string stripped = StripStyleSuffix(part);
            if (stripped.Length > 0 && !stripped.Equals(part, StringComparison.OrdinalIgnoreCase))
                AddToMap(map, stripped, fullPath);
        }
    }

    static void AddToMap(Dictionary<string, List<string>> map, string family, string path)
    {
        if (!map.TryGetValue(family, out var list)) map[family] = list = new List<string>(2);
        for (int i = 0; i < list.Count; i++)
            if (list[i].Equals(path, StringComparison.OrdinalIgnoreCase)) return;
        list.Add(path);
    }

    static readonly string[] s_styleSuffixes =
    {
        " Bold Italic", " Bold Oblique", " Semibold Italic", " Semilight Italic", " Light Italic",
        " Black Italic", " Medium Italic", " ExtraBold Italic", " ExtraLight Italic", " Thin Italic",
        " Regular", " Bold", " Italic", " Oblique", " Semibold", " SemiBold", " Semilight", " SemiLight",
        " Light", " Black", " Medium", " Heavy", " Thin", " ExtraBold", " ExtraLight", " Condensed",
    };

    static string StripStyleSuffix(string name)
    {
        string current = name;
        bool changed;
        do
        {
            changed = false;
            for (int i = 0; i < s_styleSuffixes.Length; i++)
            {
                var suffix = s_styleSuffixes[i];
                if (current.Length > suffix.Length && current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    current = current.Substring(0, current.Length - suffix.Length).TrimEnd();
                    changed = true;
                    break;
                }
            }
        } while (changed);
        return current;
    }

    static unsafe class Advapi32Fonts
    {
        [DllImport("advapi32.dll", ExactSpelling = true)]
        public static extern int RegOpenKeyExW(IntPtr hKey, char* lpSubKey, uint ulOptions, uint samDesired, out IntPtr phkResult);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        public static extern int RegEnumValueW(IntPtr hKey, uint dwIndex, char* lpValueName, ref uint lpcchValueName,
            IntPtr lpReserved, ref uint lpType, byte* lpData, ref uint lpcbData);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        public static extern int RegCloseKey(IntPtr hKey);
    }
}
