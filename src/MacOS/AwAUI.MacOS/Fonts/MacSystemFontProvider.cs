using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.Graphics.Text;
using static AwAUI.MacOS.Fonts.CoreTextInterop;

namespace AwAUI.MacOS.Fonts;

/// <summary>
/// macOS 的原生字体服务（CoreText，design/19「字体回退」）：界面字体是 San Francisco，通用族名映射到系统字体，
/// 缺字回退走 <c>CTFontCreateForStringWithLanguage</c>。只实现原生查询，不枚举字体目录——
/// 与目录扫描组合使用，见 <c>SystemFonts.CreateProvider</c>。所有原生调用都在第一次用到时才发生并缓存结果；线程安全。
/// </summary>
public sealed class MacSystemFontProvider : SystemFontProvider
{
    const uint WeightAxis = 0x77676874; // 'wght'
    const string SystemFamily = "System Font";

    readonly object _lock = new();
    readonly Dictionary<(string Family, int Weight, bool Italic), SystemFontFile?> _families = new();
    // 查询时已经打开过的可变字型：建字形源时直接复用描述符，不必再从文件里枚举几百个命名实例。随进程存活
    readonly Dictionary<(string Path, string PostScriptName), IntPtr> _descriptors = new();
    SystemFontFile? _uiFont;
    bool _uiFontResolved;

    public override IReadOnlyList<string> FontFiles => Array.Empty<string>();

    /// <summary>San Francisco 的族名；CoreText 不可用时为 null。</summary>
    public override string? DefaultFamilyName => UIFont is null ? null : SystemFamily;

    public override bool TryMatchFont(string familyName, int weight, FontStyle style, out SystemFontFile font)
    {
        font = default;
        if (!OperatingSystem.IsMacOS() || string.IsNullOrWhiteSpace(familyName)) return false;
        var key = (familyName.Trim().ToLowerInvariant(), Math.Clamp((weight + 50) / 100 * 100, 100, 900), style != FontStyle.Normal);
        SystemFontFile? result;
        lock (_lock)
        {
            if (!_families.TryGetValue(key, out result))
                _families[key] = result = Resolve(familyName.Trim(), key.Item2, key.Item3);
        }
        font = result.GetValueOrDefault();
        return result is not null;
    }

    public override bool TryMatchFallbackFont(int codePoint, string? locale, int weight, FontStyle style, out SystemFontFile font)
    {
        font = default;
        if (!OperatingSystem.IsMacOS() || (uint)codePoint > 0x10FFFF || codePoint is >= 0xD800 and <= 0xDFFF) return false;

        IntPtr pool = objc_autoreleasePoolPush();
        IntPtr baseFont = IntPtr.Zero, text = IntPtr.Zero, language = IntPtr.Zero, match = IntPtr.Zero;
        try
        {
            baseFont = CreateSystemFont(weight, style != FontStyle.Normal);
            if (baseFont == IntPtr.Zero) return false;
            string s = char.ConvertFromUtf32(codePoint);
            text = CreateString(s);
            if (!string.IsNullOrEmpty(locale)) language = CreateString(locale!);
            match = CTFontCreateForStringWithLanguage(baseFont, text, new CFRange { Location = 0, Length = s.Length }, language);
            if (Describe(match) is not { } file) return false;
            font = file;
            return true;
        }
        finally
        {
            Release(match);
            Release(language);
            Release(text);
            Release(baseFont);
            objc_autoreleasePoolPop(pool);
        }
    }

    public override PlatformGlyphSource? TryCreateGlyphSource(string path, string postScriptName, int glyphCount, int weight)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        IntPtr known;
        lock (_lock) _descriptors.TryGetValue((path, postScriptName), out known);
        return MacCoreTextGlyphSource.TryCreate(path, postScriptName, glyphCount, weight, known);
    }

    /// <summary>通用族名与系统界面字体的别名归到三种设计；其他名称按真实族名查询。</summary>
    internal static MacFontDesign ClassifyFamily(string familyName) => familyName.ToLowerInvariant() switch
    {
        "system-ui" or "-apple-system" or "blinkmacsystemfont" or "sans-serif" or "ui-sans-serif"
            or "system font" or ".applesystemuifont" or "sf pro" => MacFontDesign.SansSerif,
        "monospace" or "ui-monospace" or "sf mono" => MacFontDesign.Monospace,
        "serif" or "ui-serif" or "new york" => MacFontDesign.Serif,
        "cursive" or "fantasy" => MacFontDesign.Unmapped,
        _ => MacFontDesign.Named,
    };

    SystemFontFile? Resolve(string familyName, int weight, bool italic)
    {
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            switch (ClassifyFamily(familyName))
            {
                case MacFontDesign.SansSerif:
                    if (!italic) return UIFont;
                    IntPtr font = CreateSystemFont(400, italic: true);
                    try { return Describe(font) ?? UIFont; }
                    finally { Release(font); }
                case MacFontDesign.Monospace:
                    return SystemFile(italic ? "SFNSMonoItalic.ttf" : "SFNSMono.ttf") ?? MatchFamily("Menlo", weight, italic);
                case MacFontDesign.Serif:
                    return SystemFile(italic ? "NewYorkItalic.ttf" : "NewYork.ttf") ?? MatchFamily("Times New Roman", weight, italic);
                case MacFontDesign.Named:
                    return MatchFamily(familyName, weight, italic);
                default:
                    return null;
            }
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    SystemFontFile? UIFont
    {
        get
        {
            if (!OperatingSystem.IsMacOS()) return null;
            lock (_lock)
            {
                if (_uiFontResolved) return _uiFont;
                IntPtr font = IntPtr.Zero;
                try
                {
                    font = CTFontCreateUIFontForLanguage(UIFontSystem, 13, IntPtr.Zero);
                    _uiFont = Describe(font);
                }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
                {
                    _uiFont = null;
                }
                finally
                {
                    Release(font);
                    _uiFontResolved = true;
                }
                return _uiFont;
            }
        }
    }

    /// <summary>与系统界面字体同目录的另一个系统字体文件（私有族名按名称创建不出来，只能按文件打开）。</summary>
    SystemFontFile? SystemFile(string fileName)
    {
        if (UIFont is not { } ui || Path.GetDirectoryName(ui.Path) is not { } directory) return null;
        string path = Path.Combine(directory, fileName);
        if (!File.Exists(path)) return null;
        IntPtr url = CreateFileUrl(path), descriptors = IntPtr.Zero, font = IntPtr.Zero;
        try
        {
            descriptors = CTFontManagerCreateFontDescriptorsFromURL(url);
            if (descriptors == IntPtr.Zero || CFArrayGetCount(descriptors) == 0) return null;
            font = CTFontCreateWithFontDescriptor(CFArrayGetValueAtIndex(descriptors, 0), 13, IntPtr.Zero);
            return Describe(font);
        }
        finally
        {
            Release(font);
            Release(descriptors);
            Release(url);
        }
    }

    /// <summary>按字重（可变字体设置 'wght' 轴，否则只影响回退链的选择）创建系统界面字体；调用方释放。</summary>
    static IntPtr CreateSystemFont(int weight, bool italic)
    {
        IntPtr font = CTFontCreateUIFontForLanguage(UIFontSystem, 13, IntPtr.Zero);
        if (font == IntPtr.Zero) return IntPtr.Zero;
        if (italic && CTFontCreateCopyWithSymbolicTraits(font, 13, IntPtr.Zero, ItalicTrait, ItalicTrait) is var slanted && slanted != IntPtr.Zero)
        {
            Release(font);
            font = slanted;
        }
        if (weight == 400) return font;

        IntPtr axis = CreateNumber(unchecked((int)WeightAxis)), value = CreateNumber(weight);
        IntPtr variation = CreateDictionary(new[] { axis }, new[] { value });
        IntPtr attributes = CreateDictionary(new[] { Keys.Variation }, new[] { variation });
        IntPtr descriptor = CTFontCopyFontDescriptor(font);
        IntPtr varied = CTFontDescriptorCreateCopyWithAttributes(descriptor, attributes);
        IntPtr result = CTFontCreateWithFontDescriptor(varied, 13, IntPtr.Zero);
        Release(varied);
        Release(descriptor);
        Release(attributes);
        Release(variation);
        Release(value);
        Release(axis);
        if (result == IntPtr.Zero) return font;
        Release(font);
        return result;
    }

    SystemFontFile? MatchFamily(string familyName, int weight, bool italic)
    {
        IntPtr name = CreateString(familyName);
        IntPtr attributes = CreateDictionary(new[] { Keys.FamilyName }, new[] { name });
        IntPtr query = CTFontDescriptorCreateWithAttributes(attributes);
        IntPtr matches = CTFontDescriptorCreateMatchingFontDescriptors(query, IntPtr.Zero);
        try
        {
            if (matches == IntPtr.Zero) return null;
            IntPtr best = IntPtr.Zero;
            double bestScore = double.MaxValue;
            double target = TraitWeight(weight);
            for (nint i = 0, count = CFArrayGetCount(matches); i < count; i++)
            {
                IntPtr descriptor = CFArrayGetValueAtIndex(matches, i);
                // 不接受 CoreText 的替代结果：CSS 族名链上不存在的族应当继续向后匹配
                string? family = TakeString(CTFontDescriptorCopyAttribute(descriptor, Keys.FamilyName));
                if (!string.Equals(family, familyName, StringComparison.OrdinalIgnoreCase)) continue;
                IntPtr traits = CTFontDescriptorCopyAttribute(descriptor, Keys.Traits);
                double traitWeight = 0;
                bool slanted = false;
                if (traits != IntPtr.Zero)
                {
                    traitWeight = NumberValue(CFDictionaryGetValue(traits, Keys.WeightTrait));
                    slanted = ((uint)NumberValue(CFDictionaryGetValue(traits, Keys.SymbolicTrait)) & ItalicTrait) != 0;
                    Release(traits);
                }
                double score = Math.Abs(traitWeight - target) + (slanted == italic ? 0 : 10);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = descriptor;
                }
            }
            if (best == IntPtr.Zero) return null;
            IntPtr font = CTFontCreateWithFontDescriptor(best, 13, IntPtr.Zero);
            try { return Describe(font); }
            finally { Release(font); }
        }
        finally
        {
            Release(matches);
            Release(query);
            Release(attributes);
            Release(name);
        }
    }

    /// <summary>CSS 字重 → <c>kCTFontWeightTrait</c>（NSFontWeight 的取值）。</summary>
    internal static double TraitWeight(int weight) => weight switch
    {
        <= 100 => -0.80,
        <= 200 => -0.60,
        <= 300 => -0.40,
        <= 400 => 0.00,
        <= 500 => 0.23,
        <= 600 => 0.30,
        <= 700 => 0.40,
        <= 800 => 0.56,
        _ => 0.62,
    };

    /// <summary>字型所在的文件与名称；没有本地文件或是 LastResort 占位字体时返回 null。</summary>
    SystemFontFile? Describe(IntPtr font)
    {
        if (font == IntPtr.Zero) return null;
        string? name = TakeString(CTFontCopyPostScriptName(font));
        if (name is null || name.Contains("LastResort", StringComparison.OrdinalIgnoreCase)) return null;
        string? path = TakeFilePath(CTFontCopyAttribute(font, Keys.Url));
        if (path is null || !File.Exists(path)) return null;
        bool variable = HasAxis(font, WeightAxis);
        if (variable)
            lock (_lock)
                if (!_descriptors.ContainsKey((path, name))) _descriptors.Add((path, name), CTFontCopyFontDescriptor(font));
        return new SystemFontFile(path, name, platformOutlines: variable);
    }

    internal static bool HasAxis(IntPtr font, uint tag)
    {
        IntPtr axes = CTFontCopyVariationAxes(font);
        if (axes == IntPtr.Zero) return false;
        try
        {
            for (nint i = 0, count = CFArrayGetCount(axes); i < count; i++)
                if ((uint)(long)NumberValue(CFDictionaryGetValue(CFArrayGetValueAtIndex(axes, i), Keys.AxisIdentifier)) == tag)
                    return true;
            return false;
        }
        finally
        {
            Release(axes);
        }
    }
}

/// <summary><see cref="MacSystemFontProvider.ClassifyFamily"/> 的结果。</summary>
internal enum MacFontDesign
{
    Named,
    SansSerif,
    Serif,
    Monospace,
    Unmapped,
}
