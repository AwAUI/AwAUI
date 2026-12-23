using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Text;

namespace AwAUI.Linux.Shared;

/// <summary>
/// Linux 的原生字体服务（fontconfig，design/19「字体回退」）：族名经用户与发行版的别名规则解析，
/// 缺字按语言与字符集回退。libfontconfig 在第一次查询时动态加载；不存在或初始化失败时所有查询返回“没有结果”，
/// 由目录扫描接手。不枚举字体目录——与之组合使用，见 <c>SystemFonts.CreateProvider</c>。线程安全。
/// </summary>
internal sealed unsafe class FontconfigSystemFontProvider : SystemFontProvider
{
    const string DefaultLibrary = "libfontconfig.so.1";
    // 不会有任何别名规则认识的族名：它匹配到的就是“什么都没找到”时的默认字体
    const string UnknownFamily = "awaui-no-such-family";

    readonly string _library;
    readonly object _lock = new();
    readonly Dictionary<(string Family, int Weight, bool Italic), SystemFontFile?> _families = new();
    // 回退候选表：按语言与样式排序一次，之后每个码点只查字符集
    readonly Dictionary<(string? Lang, int Weight, bool Italic), IntPtr> _sets = new();
    readonly Dictionary<(int Weight, bool Italic), (string? Path, int Index)> _unknown = new();
    // 限制来自文档的任意族名和语言组合长期占用的托管 / 原生缓存。
    const int MaxFamilies = 512, MaxSets = 64;
    IntPtr _handle;
    Api? _api;
    bool _loaded;

    public FontconfigSystemFontProvider()
        : this(DefaultLibrary)
    {
    }

    internal FontconfigSystemFontProvider(string library) => _library = library;

    ~FontconfigSystemFontProvider()
    {
        if (_api is { } api) ClearSets(api);
        if (_handle != IntPtr.Zero) NativeLibrary.Free(_handle);
    }

    void ClearSets(Api api)
    {
        foreach (var set in _sets.Values)
            if (set != IntPtr.Zero) api.FontSetDestroy(set);
        _sets.Clear();
    }

    public override IReadOnlyList<string> FontFiles => Array.Empty<string>();

    /// <summary>用户 / 发行版配置的无衬线字体；fontconfig 不可用时为 null。</summary>
    public override string? DefaultFamilyName
    {
        get
        {
            lock (_lock) return Load() is null ? null : "sans-serif";
        }
    }

    public override bool TryMatchFont(string familyName, int weight, FontStyle style, out SystemFontFile font)
    {
        font = default;
        if (string.IsNullOrWhiteSpace(familyName)) return false;
        var key = (familyName.Trim().ToLowerInvariant(), Math.Clamp((weight + 50) / 100 * 100, 100, 900), style != FontStyle.Normal);
        SystemFontFile? result;
        lock (_lock)
        {
            if (Load() is not { } api) return false;
            if (!_families.TryGetValue(key, out result))
            {
                if (_families.Count >= MaxFamilies) _families.Clear();
                _families[key] = result = MatchFamily(api, familyName.Trim(), key.Item2, key.Item3);
            }
        }
        GC.KeepAlive(this); // 在最后一次原生调用返回前保持动态库有效
        font = result.GetValueOrDefault();
        return result is not null;
    }

    public override bool TryMatchFallbackFont(int codePoint, string? locale, int weight, FontStyle style, out SystemFontFile font)
    {
        font = default;
        if ((uint)codePoint > 0x10FFFF || codePoint is >= 0xD800 and <= 0xDFFF) return false;
        // emoji 区的码点优先彩色字体
        string? lang = codePoint is >= 0x1F000 and < 0x1FB00 ? "und-zsye" : LanguageTag(locale);
        var key = (lang, Math.Clamp((weight + 50) / 100 * 100, 100, 900), style != FontStyle.Normal);
        lock (_lock)
        {
            if (Load() is not { } api) return false;
            if (!_sets.TryGetValue(key, out IntPtr set))
            {
                if (_sets.Count >= MaxSets) ClearSets(api);
                _sets[key] = set = Sort(api, key.lang, key.Item2, key.Item3);
            }
            bool matched = FindCharacter(api, set, codePoint, out font);
            GC.KeepAlive(this); // 终结器会释放候选集与动态库
            return matched;
        }
    }

    static bool FindCharacter(Api api, IntPtr set, int codePoint, out SystemFontFile font)
    {
        font = default;
        if (set == IntPtr.Zero) return false;
        var fonts = (FcFontSet*)set;
        for (int i = 0; i < fonts->Count; i++)
        {
            IntPtr pattern = fonts->Fonts[i];
            IntPtr charset;
            fixed (byte* name = "charset\0"u8)
                if (api.PatternGetCharSet(pattern, name, 0, &charset) != 0) continue;
            if (api.CharSetHasChar(charset, (uint)codePoint) == 0) continue;
            if (Describe(api, pattern) is not { } file) continue;
            font = file;
            return true;
        }
        return false;
    }

    /// <summary>CSS 通用族名与界面字体别名换成 fontconfig 的通用族名；其他名称返回 null。</summary>
    internal static string? GenericFamily(string familyName) => familyName.ToLowerInvariant() switch
    {
        "sans-serif" or "ui-sans-serif" => "sans-serif",
        "serif" or "ui-serif" => "serif",
        "monospace" or "ui-monospace" => "monospace",
        "system-ui" or "-apple-system" or "blinkmacsystemfont" => "system-ui",
        "cursive" => "cursive",
        "fantasy" => "fantasy",
        _ => null,
    };

    /// <summary>BCP 47 → fontconfig 的语言标记：汉字按简繁与地区区分，其余只取主语言。</summary>
    internal static string? LanguageTag(string? locale)
    {
        if (string.IsNullOrEmpty(locale)) return null;
        var parts = locale.Replace('_', '-').ToLowerInvariant().Split('-');
        if (parts[0].Length is < 2 or > 3 || parts[0].AsSpan().IndexOfAnyExceptInRange('a', 'z') >= 0) return null;
        if (parts[0] != "zh") return parts[0];
        if (parts.Length > 1 && parts[1] == "hans") return "zh-cn";
        for (int i = 1; i < parts.Length; i++)
        {
            if (parts[i] is "hk" or "mo") return "zh-hk";
            if (parts[i] == "tw") return "zh-tw";
        }
        for (int i = 1; i < parts.Length; i++)
            if (parts[i] == "hant") return "zh-tw";
        return "zh-cn";
    }

    /// <summary>CSS 字重 → <c>FC_WEIGHT_*</c>。</summary>
    internal static int FontconfigWeight(int weight) => weight switch
    {
        <= 100 => 0,
        <= 200 => 40,
        <= 300 => 50,
        <= 400 => 80,
        <= 500 => 100,
        <= 600 => 180,
        <= 700 => 200,
        <= 800 => 205,
        _ => 210,
    };

    /// <summary>
    /// fontconfig 总会给出某个字体。具体族名只在结果确实是它、或者配置里为它指定了别名（结果不同于未知族名的结果）时
    /// 才采用，否则 CSS 族名链应当继续向后匹配。
    /// </summary>
    internal static bool AcceptNamed(string requested, IReadOnlyList<string> matchedFamilies, (string? Path, int Index) matched,
        (string? Path, int Index) unknown)
    {
        for (int i = 0; i < matchedFamilies.Count; i++)
            if (string.Equals(matchedFamilies[i], requested, StringComparison.OrdinalIgnoreCase)) return true;
        return matched != unknown;
    }

    Api? Load()
    {
        if (_loaded) return _api;
        _loaded = true;
        try
        {
            if (NativeLibrary.TryLoad(_library, out _handle) && Api.TryCreate(_handle) is { } api && api.Init() != 0)
                _api = api;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _api = null;
        }
        return _api;
    }

    SystemFontFile? MatchFamily(Api api, string familyName, int weight, bool italic)
    {
        string? generic = GenericFamily(familyName);
        IntPtr match = Match(api, generic ?? familyName, weight, italic);
        if (match == IntPtr.Zero) return null;
        try
        {
            if (Describe(api, match) is not { } file) return null;
            if (generic is not null) return file;
            if (!_unknown.TryGetValue((weight, italic), out var unknown))
            {
                IntPtr none = Match(api, UnknownFamily, weight, italic);
                var described = none == IntPtr.Zero ? null : Describe(api, none);
                _unknown[(weight, italic)] = unknown = (described?.Path, described?.FaceIndex ?? -1);
                if (none != IntPtr.Zero) api.PatternDestroy(none);
            }
            var families = new List<string>(2);
            for (int i = 0; GetString(api, match, "family\0"u8, i) is { } family; i++) families.Add(family);
            return AcceptNamed(familyName, families, (file.Path, file.FaceIndex), unknown) ? file : null;
        }
        finally
        {
            api.PatternDestroy(match);
        }
    }

    static IntPtr CreatePattern(Api api, string? family, string? lang, int weight, bool italic)
    {
        IntPtr pattern = api.PatternCreate();
        if (pattern == IntPtr.Zero) return IntPtr.Zero;
        if (family is not null) AddString(api, pattern, "family\0"u8, family);
        if (lang is not null) AddString(api, pattern, "lang\0"u8, lang);
        fixed (byte* name = "weight\0"u8) api.PatternAddInteger(pattern, name, FontconfigWeight(weight));
        fixed (byte* name = "slant\0"u8) api.PatternAddInteger(pattern, name, italic ? 100 : 0);
        api.ConfigSubstitute(IntPtr.Zero, pattern, 0 /* FcMatchPattern */);
        api.DefaultSubstitute(pattern);
        return pattern;
    }

    static IntPtr Match(Api api, string family, int weight, bool italic)
    {
        IntPtr pattern = CreatePattern(api, family, null, weight, italic);
        if (pattern == IntPtr.Zero) return IntPtr.Zero;
        int result;
        IntPtr match = api.FontMatch(IntPtr.Zero, pattern, &result);
        api.PatternDestroy(pattern);
        return match;
    }

    static IntPtr Sort(Api api, string? lang, int weight, bool italic)
    {
        IntPtr pattern = CreatePattern(api, "sans-serif", lang, weight, italic);
        if (pattern == IntPtr.Zero) return IntPtr.Zero;
        int result;
        // trim：去掉不增加字符覆盖的字体
        IntPtr set = api.FontSort(IntPtr.Zero, pattern, 1, null, &result);
        api.PatternDestroy(pattern);
        return set;
    }

    static void AddString(Api api, IntPtr pattern, ReadOnlySpan<byte> name, string value)
    {
        var bytes = new byte[System.Text.Encoding.UTF8.GetByteCount(value) + 1];
        System.Text.Encoding.UTF8.GetBytes(value, 0, value.Length, bytes, 0);
        fixed (byte* n = name)
        fixed (byte* v = bytes)
            api.PatternAddString(pattern, n, v);   // fontconfig 复制字符串
    }

    static string? GetString(Api api, IntPtr pattern, ReadOnlySpan<byte> name, int index)
    {
        byte* value;
        fixed (byte* n = name)
            return api.PatternGetString(pattern, n, index, &value) == 0 ? Marshal.PtrToStringUTF8((IntPtr)value) : null;
    }

    static SystemFontFile? Describe(Api api, IntPtr pattern)
    {
        string? path = GetString(api, pattern, "file\0"u8, 0);
        if (path is null || !IsSupportedFile(path)) return null;
        int index = 0;
        fixed (byte* n = "index\0"u8) api.PatternGetInteger(pattern, n, 0, &index);
        // 高 16 位是可变字体的命名实例编号
        return new SystemFontFile(path, GetString(api, pattern, "postscriptname\0"u8, 0), index & 0xFFFF);
    }

    /// <summary>引擎只解析 sfnt 系列；Type 1、PCF 等位图字体跳过。</summary>
    internal static bool IsSupportedFile(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) || extension.Equals(".otf", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".ttc", StringComparison.OrdinalIgnoreCase) || extension.Equals(".otc", StringComparison.OrdinalIgnoreCase);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FcFontSet
    {
        public int Count, Capacity;
        public IntPtr* Fonts;
    }

    sealed class Api
    {
        public delegate* unmanaged<int> Init;
        public delegate* unmanaged<IntPtr> PatternCreate;
        public delegate* unmanaged<IntPtr, void> PatternDestroy;
        public delegate* unmanaged<IntPtr, byte*, byte*, int> PatternAddString;
        public delegate* unmanaged<IntPtr, byte*, int, int> PatternAddInteger;
        public delegate* unmanaged<IntPtr, byte*, int, byte**, int> PatternGetString;
        public delegate* unmanaged<IntPtr, byte*, int, int*, int> PatternGetInteger;
        public delegate* unmanaged<IntPtr, byte*, int, IntPtr*, int> PatternGetCharSet;
        public delegate* unmanaged<IntPtr, uint, int> CharSetHasChar;
        public delegate* unmanaged<IntPtr, IntPtr, int, int> ConfigSubstitute;
        public delegate* unmanaged<IntPtr, void> DefaultSubstitute;
        public delegate* unmanaged<IntPtr, IntPtr, int*, IntPtr> FontMatch;
        public delegate* unmanaged<IntPtr, IntPtr, int, IntPtr*, int*, IntPtr> FontSort;
        public delegate* unmanaged<IntPtr, void> FontSetDestroy;

        /// <summary>缺任何一个入口时返回 null。</summary>
        public static Api? TryCreate(IntPtr library)
        {
            bool complete = true;
            IntPtr Get(string name)
            {
                if (NativeLibrary.TryGetExport(library, name, out IntPtr address)) return address;
                complete = false;
                return IntPtr.Zero;
            }
            var api = new Api
            {
                Init = (delegate* unmanaged<int>)Get("FcInit"),
                PatternCreate = (delegate* unmanaged<IntPtr>)Get("FcPatternCreate"),
                PatternDestroy = (delegate* unmanaged<IntPtr, void>)Get("FcPatternDestroy"),
                PatternAddString = (delegate* unmanaged<IntPtr, byte*, byte*, int>)Get("FcPatternAddString"),
                PatternAddInteger = (delegate* unmanaged<IntPtr, byte*, int, int>)Get("FcPatternAddInteger"),
                PatternGetString = (delegate* unmanaged<IntPtr, byte*, int, byte**, int>)Get("FcPatternGetString"),
                PatternGetInteger = (delegate* unmanaged<IntPtr, byte*, int, int*, int>)Get("FcPatternGetInteger"),
                PatternGetCharSet = (delegate* unmanaged<IntPtr, byte*, int, IntPtr*, int>)Get("FcPatternGetCharSet"),
                CharSetHasChar = (delegate* unmanaged<IntPtr, uint, int>)Get("FcCharSetHasChar"),
                ConfigSubstitute = (delegate* unmanaged<IntPtr, IntPtr, int, int>)Get("FcConfigSubstitute"),
                DefaultSubstitute = (delegate* unmanaged<IntPtr, void>)Get("FcDefaultSubstitute"),
                FontMatch = (delegate* unmanaged<IntPtr, IntPtr, int*, IntPtr>)Get("FcFontMatch"),
                FontSort = (delegate* unmanaged<IntPtr, IntPtr, int, IntPtr*, int*, IntPtr>)Get("FcFontSort"),
                FontSetDestroy = (delegate* unmanaged<IntPtr, void>)Get("FcFontSetDestroy"),
            };
            return complete ? api : null;
        }
    }
}
