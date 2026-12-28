using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.Graphics.Text;
using AwAUI.Text.OpenType;
using AwAUI.Unicode;

namespace AwAUI.Text;

/// <summary>
/// 内存中的字体集合：从字节或文件注册字型，按 CSS Fonts 4 §5.2 的算法匹配，并在已注册的字型中做码点回退。
/// 不枚举系统字体（那属于平台层）。线程安全。
/// </summary>
public sealed class FontCollection : FontManager
{
    sealed class Entry
    {
        public Entry(FontFace face, FontDescriptor descriptor, string[] familyNames, int order, string? path = null, bool platformOutlines = false)
        {
            Path = path;
            PlatformOutlines = platformOutlines;
            Face = face;
            Descriptor = descriptor;
            FamilyNames = familyNames;
            Order = order;
        }

        public FontFace Face { get; }
        public FontDescriptor Descriptor { get; }
        /// <summary>可用于匹配的族名（排版族名、旧式族名）。</summary>
        public string[] FamilyNames { get; }
        public int Order { get; }
        /// <summary>系统字体文件的路径；应用注册的字型为 null。</summary>
        public string? Path { get; }
        /// <summary>见 <see cref="SystemFontFile.PlatformOutlines"/>。</summary>
        public bool PlatformOutlines { get; }
    }

    readonly object _lock = new();
    readonly List<Entry> _entries = new();
    readonly List<string> _familyNames = new();
    readonly HashSet<string> _familySet = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<Entry>> _byFamily = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string[]> _generic = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<FallbackKey, FontFace?> _fallbackCache = new();
    // 表现形式回退与普通回退共用缓存：在码点之上加标志位区分
    const int EmojiPresentationKey = 1 << 24, TextPresentationKey = 1 << 25;
    const int EmojiProbe = 0x1F600;
    static readonly string[] s_textSymbolFamilies =
        { "Apple Symbols", "Zapf Dingbats", "Segoe UI Symbol", "Noto Sans Symbols", "Noto Sans Symbols 2", "Noto Sans Symbols2", "DejaVu Sans" };
    const int MaxFallbackCache = 4096;
    // 匹配结果缓存：按（族名列表、字重、风格、字宽）记忆。注册字体、通用族名映射或系统字体变化时清空。
    // 命中时只做一次哈希与字典查找，不再加迭代器、不再分配；条目数受样式数量限制。
    readonly Dictionary<MatchKey, FontFace?> _matchCache = new();
    const int MaxMatchCache = 1024;
    // 系统字体：族名 → 字型（首次解析后缓存）；文件路径 → 文件中的全部字型。
    // 全量索引只记录（文件、面）位置——族名从 name 表读取，字型在命中族名后才加载，
    // 否则 Windows 的 Fonts 目录（约 470 MB）会整个进入进程内存。
    readonly Dictionary<string, Entry[]?> _systemFamilies = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, FontFace[]> _systemFaces = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<SystemFaceRef>> _systemIndex = new(StringComparer.OrdinalIgnoreCase);
    SystemFontProvider? _systemFonts;
    bool _systemIndexBuilt;
    // 索引是否含有全部文件的族名。provider 给出的索引（Android fonts.xml）只有别名与少数族名，查不到时仍要按文件名提示查找
    bool _systemIndexHasAllNames;
    // 需要平台字形源的字型（见 OpenTypeFace.NeedsPlatformGlyphs）→ 绑定后的字型；平台不支持时为 null
    readonly Dictionary<(OpenTypeFace Face, int Weight), OpenTypeFace?> _platformFaces = new();
    readonly Dictionary<(string Path, int FaceIndex), OpenTypeFace?> _outlineFreeFaces = new();
    int _generation;

    internal override int Generation => System.Threading.Volatile.Read(ref _generation);

    void BumpGeneration()
    {
        int next = _generation + 1;
        if (next < 0) next = 0;
        System.Threading.Volatile.Write(ref _generation, next);
    }

    /// <summary>系统字体索引中的一项：某个文件中的某个面。字型按需加载。</summary>
    readonly struct SystemFaceRef : IEquatable<SystemFaceRef>
    {
        public SystemFaceRef(string path, int faceIndex)
        {
            Path = path;
            FaceIndex = faceIndex;
        }

        public string Path { get; }
        public int FaceIndex { get; }

        public bool Equals(SystemFaceRef other) =>
            FaceIndex == other.FaceIndex && string.Equals(Path, other.Path, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is SystemFaceRef other && Equals(other);

        public override int GetHashCode() => (StringComparer.Ordinal.GetHashCode(Path) * 397) ^ FaceIndex;
    }

    /// <summary>
    /// 系统字体提供者（design/19「字体回退」）：应用注册的字体找不到族名或缺少某个码点时，按语言环境回退到系统字体。
    /// 为 null（默认）时只使用已注册的字体。设置后清空回退缓存与系统字体索引。
    /// 平台后端没有系统字体（Web、Headless）时保持 null 或设为 <see cref="SystemFontProvider.Empty"/>。
    /// </summary>
    public SystemFontProvider? SystemFonts
    {
        get => _systemFonts;
        set
        {
            lock (_lock)
            {
                if (ReferenceEquals(_systemFonts, value)) return;
                _systemFonts = value;
                _systemFamilies.Clear();
                _systemFaces.Clear();
                _systemIndex.Clear();
                _systemIndexBuilt = false;
                _systemIndexHasAllNames = false;
                _platformFaces.Clear();
                _outlineFreeFaces.Clear();
                _fallbackCache.Clear();
                _matchCache.Clear();
                BumpGeneration();
            }
        }
    }

    public override IReadOnlyList<string> FamilyNames
    {
        get
        {
            lock (_lock) return _familyNames.ToArray();
        }
    }

    /// <summary>注册的字型总数。</summary>
    public int Count
    {
        get
        {
            lock (_lock) return _entries.Count;
        }
    }

    /// <summary>已加载的系统字体文件数（测试用：全量索引不应把整个系统字体目录读进内存）。</summary>
    internal int LoadedSystemFaceFiles
    {
        get
        {
            lock (_lock) return _systemFaces.Count;
        }
    }

    /// <summary>
    /// 把通用族名（sans-serif、serif、monospace、system-ui 等）或任意别名映射到具体的族名列表。
    /// 传入空列表取消映射。
    /// </summary>
    public void SetGenericFamily(string name, params string[] families)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        if (families is null) throw new ArgumentNullException(nameof(families));
        lock (_lock)
        {
            if (families.Length == 0) _generic.Remove(name);
            else _generic[name] = (string[])families.Clone();
            _fallbackCache.Clear();
            _matchCache.Clear();
            BumpGeneration();
        }
    }

    public override FontRegistration Register(FontSource source, in FontDescriptor? overrideDescriptor = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var data = source.GetData();
        IReadOnlyList<OpenTypeFace> faces = source.FaceIndex < 0
            ? OpenTypeFace.LoadAll(data)
            : new[] { OpenTypeFace.Load(data, source.FaceIndex) };
        var array = new FontFace[faces.Count];
        for (int i = 0; i < array.Length; i++) array[i] = faces[i];
        return Add(source, array, overrideDescriptor);
    }

    /// <summary>从字节注册（.ttf / .otf / .ttc 中的全部字型）。</summary>
    public FontRegistration Register(ReadOnlyMemory<byte> data, in FontDescriptor? overrideDescriptor = null) =>
        Register(FontSource.FromMemory(data), overrideDescriptor);

    /// <summary>从文件注册。</summary>
    public FontRegistration RegisterFile(string path, in FontDescriptor? overrideDescriptor = null) =>
        Register(FontSource.FromFile(path), overrideDescriptor);

    /// <summary>注册一个已有的字型对象（例如自定义的 <see cref="FontFace"/> 实现）。</summary>
    public FontRegistration Register(FontFace face, in FontDescriptor? overrideDescriptor = null)
    {
        if (face is null) throw new ArgumentNullException(nameof(face));
        return Add(null, new[] { face }, overrideDescriptor);
    }

    FontRegistration Add(FontSource? source, FontFace[] faces, FontDescriptor? overrideDescriptor)
    {
        var descriptors = new FontDescriptor[faces.Length];
        lock (_lock)
        {
            for (int i = 0; i < faces.Length; i++)
            {
                var face = faces[i];
                var d = overrideDescriptor ?? face.Descriptor;
                descriptors[i] = d;
                var names = new List<string>(2);
                if (d.FamilyName.Length > 0) names.Add(d.FamilyName);
                // 没有覆盖描述符时，旧式族名（nameID 1）也能匹配，例如「Helvetica Light」
                if (overrideDescriptor is null && face is OpenTypeFace ot && ot.Names.Family is { Length: > 0 } legacy
                    && !names.Exists(n => string.Equals(n, legacy, StringComparison.OrdinalIgnoreCase)))
                    names.Add(legacy);
                var entry = new Entry(face, d, names.ToArray(), _entries.Count);
                _entries.Add(entry);
                foreach (var n in entry.FamilyNames)
                {
                    if (!_byFamily.TryGetValue(n, out var list)) _byFamily.Add(n, list = new List<Entry>());
                    list.Add(entry);
                }
                if (d.FamilyName.Length > 0 && _familySet.Add(d.FamilyName)) _familyNames.Add(d.FamilyName);
            }
            _fallbackCache.Clear();
            _matchCache.Clear();
            BumpGeneration();
        }
        return new FontRegistration(source, faces, descriptors);
    }

    public override FontFace? Match(in FontQuery query)
    {
        var key = new MatchKey(query);
        lock (_lock)
        {
            // 命中时不分配、不展开族名（不产生迭代器）
            if (_matchCache.TryGetValue(key, out var cached)) return cached;

            FontFace? result = null;
            // 第一遍：先按已注册字体、通用族名与系统文件名提示匹配整个回退链，避免首个跨平台族名（如 macOS/Linux 上的 "Segoe UI"）
            // 直接触发全盘 BuildSystemIndex() 扫描数百个字体文件。
            foreach (var family in ExpandFamilies(query.Families))
            {
                if (_byFamily.TryGetValue(family, out var list) && list.Count > 0)
                {
                    result = SelectBest(list, query)?.Face;
                    break;
                }
                var system = ResolveSystemFamily(family, query, allowFullIndex: false);
                if (system is not null)
                {
                    result = system;
                    break;
                }
            }
            // 第二遍：仅当整个族名回退链在快速路径全部未命中时，才建立系统字体全量索引做深度查找
            if (result is null && _systemFonts is not null)
            {
                foreach (var family in ExpandFamilies(query.Families))
                {
                    if (_byFamily.TryGetValue(family, out var list) && list.Count > 0) break;
                    var system = ResolveSystemFamily(family, query, allowFullIndex: true);
                    if (system is not null)
                    {
                        result = system;
                        break;
                    }
                }
            }
            // 指定的族名都不存在：退回系统默认族（与浏览器对未知 font-family 的处理一致）
            if (result is null && _systemFonts?.DefaultFamilyName is { } defaultFamily)
                result = ResolveSystemFamily(defaultFamily, query, allowFullIndex: true);

            if (_matchCache.Count >= MaxMatchCache) _matchCache.Clear();
            _matchCache[key.Detach()] = result;
            return result;
        }
    }

    /// <summary>
    /// 回退顺序：查询中的族名（已注册字体与系统字体快速解析）→ 其余已注册的族（按注册顺序）→ 系统字体回退
    /// （操作系统原生回退、查询中的族名全量索引、按语言环境与文字选择的回退族名、平台默认族、全量扫描）。
    /// 每个族内只考虑含有该码点的字型，再按 CSS 算法选择风格最接近者。结果按（码点、语言环境、字重、风格、字宽、族名列表）缓存。
    /// 没有任何字型能显示该码点时触发 <see cref="FontManager.MissingGlyphs"/>。
    /// </summary>
    public override FontFace? Fallback(int codePoint, in FontQuery baseQuery, string? locale)
    {
        FontFace? result;
        lock (_lock)
        {
            var key = new FallbackKey(codePoint, baseQuery, locale);
            if (_fallbackCache.TryGetValue(key, out var cached)) return cached;

            result = null;
            var visited = new HashSet<Entry>();
            var candidates = new List<Entry>();
            foreach (var family in ExpandFamilies(baseQuery.Families))
            {
                if (_byFamily.TryGetValue(family, out var list))
                {
                    result = BestWithGlyph(list, codePoint, baseQuery, candidates, visited)?.Face;
                    if (result is not null) break;
                    continue;
                }
                if (_systemFonts is not null
                    && !IsGenericFamily(family)
                    && ResolveSystemFamily(family, baseQuery, allowFullIndex: false) is { } systemFace
                    && systemFace.TryGetGlyph(codePoint, out _))
                {
                    result = systemFace;
                    break;
                }
            }
            if (result is null)
                foreach (var family in _familyNames)
                {
                    result = BestWithGlyph(_byFamily[family], codePoint, baseQuery, candidates, visited)?.Face;
                    if (result is not null) break;
                }
            if (result is null) result = SystemFallback(codePoint, baseQuery, locale, visited, candidates);

            if (_fallbackCache.Count >= MaxFallbackCache) _fallbackCache.Clear();
            _fallbackCache[key.Detach()] = result;
        }
        // 缺字：让应用有机会按需下载并注册字体（design/19「Web 平台没有系统字体」）；在锁外通知
        if (result is null) RaiseMissingGlyph(codePoint, locale);
        return result;
    }

    /// <summary>顺序与 <see cref="Fallback"/> 相同，但只接受表现形式相符的字型；系统字体只查 emoji / 符号字体族，不做全量扫描。</summary>
    internal override FontFace? FallbackPresentation(int codePoint, in FontQuery baseQuery, string? locale, bool emoji)
    {
        lock (_lock)
        {
            var key = new FallbackKey(codePoint | (emoji ? EmojiPresentationKey : TextPresentationKey), baseQuery, locale);
            if (_fallbackCache.TryGetValue(key, out var cached)) return cached;

            FontFace? result = null;
            var scratch = new List<Entry>();
            foreach (var family in ExpandFamilies(baseQuery.Families))
            {
                if (_byFamily.TryGetValue(family, out var list))
                {
                    result = BestWithPresentation(list, codePoint, baseQuery, scratch, emoji);
                    if (result is not null) break;
                    continue;
                }
                if (_systemFonts is not null
                    && !IsGenericFamily(family)
                    && ResolveSystemFamily(family, baseQuery, allowFullIndex: false) is { } systemFace
                    && IsColorFace(systemFace) == emoji && systemFace.TryGetGlyph(codePoint, out _))
                {
                    result = systemFace;
                    break;
                }
            }
            if (result is null)
                foreach (var family in _familyNames)
                {
                    result = BestWithPresentation(_byFamily[family], codePoint, baseQuery, scratch, emoji);
                    if (result is not null) break;
                }
            if (result is null && _systemFonts is { } provider)
            {
                // 先问操作系统原生回退（零目录枚举，且兼容非默认命名的彩色表情字体）；
                // 若原生接口返回的表现形式不符（例如 Windows DirectWrite 对裸 U+2B50 返回单色 Segoe UI Symbol），则丢弃并按 emoji / 符号族名继续查找。
                if (provider.TryMatchFallbackFont(codePoint, locale, baseQuery.Weight.Value, baseQuery.Style, out var native)
                    && !IsLastResortFile(native.Path)
                    && FindNativeEntry(native, family: null, baseQuery) is { } matched
                    && ToRenderableFace(matched, baseQuery) is { } nativeFace
                    && IsColorFace(nativeFace) == emoji && nativeFace.TryGetGlyph(codePoint, out _))
                {
                    result = nativeFace;
                }
                else
                {
                    var families = emoji ? provider.GetFallbackFamilies(EmojiProbe, locale) : s_textSymbolFamilies;
                    for (int pass = 0; pass < 2 && result is null; pass++)
                    {
                        if (pass == 1 && provider.FontFiles.Count == 0) break;
                        foreach (var family in families)
                            if (ResolveSystemFamily(family, baseQuery, allowFullIndex: pass == 1) is { } face
                                && IsColorFace(face) == emoji && face.TryGetGlyph(codePoint, out _))
                            {
                                result = face;
                                break;
                            }
                    }
                }
            }

            if (_fallbackCache.Count >= MaxFallbackCache) _fallbackCache.Clear();
            _fallbackCache[key.Detach()] = result;
            return result;
        }
    }

    static FontFace? BestWithPresentation(List<Entry> family, int codePoint, in FontQuery query, List<Entry> scratch, bool emoji)
    {
        scratch.Clear();
        foreach (var e in family)
            if (e.Face.TryGetGlyph(codePoint, out _) && IsColorFace(e.Face) == emoji) scratch.Add(e);
        return scratch.Count == 0 ? null : SelectBest(scratch, query)?.Face;
    }

    /// <summary>字型是否带有彩色字形表（COLR、sbix、CBDT）。</summary>
    internal static bool IsColorFace(FontFace face) =>
        !face.GetTable(OpenTypeTag.Colr).IsEmpty || !face.GetTable(OpenTypeTag.Sbix).IsEmpty || !face.GetTable(OpenTypeTag.Cbdt).IsEmpty;

    /// <summary>系统字体回退：语言环境 / 文字的回退族名 → 平台默认族 → 全量扫描。</summary>
    FontFace? SystemFallback(int codePoint, in FontQuery query, string? locale, HashSet<Entry> visited, List<Entry> candidates)
    {
        var provider = _systemFonts;
        if (provider is null) return null;
        // 先问操作系统（在读取 FontFiles 之前：命中时不需要枚举字体目录）
        if (provider.TryMatchFallbackFont(codePoint, locale, query.Weight.Value, query.Style, out var native)
            && !IsLastResortFile(native.Path)
            && FindNativeEntry(native, family: null, query) is { } matched
            && ToRenderableFace(matched, query) is { } nativeFace && Covers(nativeFace, codePoint))
            return nativeFace;
        if (provider.FontFiles.Count == 0) return null;
        foreach (var family in ExpandFamilies(query.Families))
        {
            if (_byFamily.ContainsKey(family) || IsGenericFamily(family)) continue;
            if (ResolveSystemFamily(family, query, allowFullIndex: true) is { } namedFace && Covers(namedFace, codePoint))
                return namedFace;
        }
        var fallbackFamilies = provider.GetFallbackFamilies(codePoint, locale);
        foreach (var family in fallbackFamilies)
            if (ResolveSystemFamily(family, query, allowFullIndex: false) is { } fast && Covers(fast, codePoint))
                return fast;
        foreach (var family in fallbackFamilies)
            if (ResolveSystemFamily(family, query, allowFullIndex: true) is { } face && Covers(face, codePoint))
                return face;
        if (provider.DefaultFamilyName is { } defaultFamily && ResolveSystemFamily(defaultFamily, query, allowFullIndex: true) is { } fallback
            && Covers(fallback, codePoint))
            return fallback;

        // 回退族名都不存在（例如精简的容器镜像）：逐个文件扫描 cmap。
        // 文件以内存映射打开，只触及 cmap 所在的页；没有命中的文件立即解除映射，
        // 不会为了报告缺字而把整个字体目录留在内存中。
        foreach (var path in provider.FontFiles)
        {
            if (IsLastResortFile(path)) continue;
            bool cached = _systemFaces.TryGetValue(path, out var faces);
            IDisposable? owner = null;
            if (!cached) faces = ReadSystemFaces(path, out owner);
            var entries = new List<Entry>(faces!.Length);
            foreach (var face in faces) entries.Add(CreateEntry(face, _entries.Count + entries.Count, path));
            var hit = entries.Count > 0 && BestWithGlyph(entries, codePoint, query, candidates, visited) is { } entry ? ToRenderableFace(entry, query) : null;
            if (hit is null)
            {
                owner?.Dispose();
                continue;
            }
            if (!cached) _systemFaces[path] = faces;
            // 同一个族的其他风格可能在别的文件里（arial.ttf / arialbd.ttf）：按族名解析出风格最接近的字型
            return ResolveSystemFamily(hit.Descriptor.FamilyName, query, allowFullIndex: true) is { } best && Covers(best, codePoint)
                ? best
                : hit;
        }
        return null;

        static bool Covers(FontFace face, int cp) => face.TryGetGlyph(cp, out _);
    }

    /// <summary>
    /// Apple 的 LastResort 字体：收录全部码点，但字形只是标示所属区块的占位框（显示为 [?]）。
    /// 选中它既显示不出文字，又会让 <see cref="FontManager.MissingGlyphs"/> 不再触发，因此不参与回退。
    /// </summary>
    static bool IsLastResortFile(string path) =>
        Path.GetFileName(path).StartsWith("LastResort", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 系统字型中引擎不能解析的（见 <see cref="OpenTypeFace.NeedsPlatformGlyphs"/>）换成由平台字形源绘制的版本，按字重绑定并缓存。
    /// 两者都画不出内容时返回 null，让调用方继续查找其他字体，而不是选中一个空白的字型。
    /// </summary>
    FontFace? ToRenderableFace(Entry entry, in FontQuery query)
    {
        if (entry.Path is not { } path || entry.Face is not OpenTypeFace face
            || (!face.NeedsPlatformGlyphs && !entry.PlatformOutlines)) return entry.Face;
        // 字重取 50 的倍数：常用字重不受影响，font-weight 动画也只产生有限个平台字体对象
        int weight = face.HasWeightAxis ? Math.Clamp((query.Weight.Value + 25) / 50 * 50, 50, 1000) : face.Descriptor.Weight.Value;
        if (!_platformFaces.TryGetValue((face, weight), out var bound))
        {
            // 引擎能画、但要由平台实例化的字型：换一份隐藏了轮廓表的副本，让轮廓与步进都来自平台字形源
            var target = face.NeedsPlatformGlyphs ? face : LoadWithoutOutlines(path, face.FaceIndex);
            var source = target is not null && face.Names.PostScriptName is { Length: > 0 } name
                ? _systemFonts!.TryCreateGlyphSource(path, name, face.GlyphCount, weight)
                : null;
            _platformFaces[(face, weight)] = bound = source is null ? null : target!.WithPlatformGlyphs(source);
        }
        return bound ?? (face.HasRenderableGlyphs ? face : null);
    }

    OpenTypeFace? LoadWithoutOutlines(string path, int faceIndex)
    {
        if (_outlineFreeFaces.TryGetValue((path, faceIndex), out var face)) return face;
        try
        {
            var data = FontFileData.OpenWithoutOutlines(path, faceIndex);
            face = OpenTypeFace.Load(data, faceIndex);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidFontException
            or NotSupportedException or ArgumentOutOfRangeException)
        {
            face = null;
        }
        return _outlineFreeFaces[(path, faceIndex)] = face;
    }

    /// <summary>
    /// 操作系统选定的字型。按族名查询时，文件里同名的多个字型仍按 CSS 算法选择；
    /// 文件中的族名与查询不一致（通用族名、系统别名）或缺字回退时，采用系统指定的那一个。
    /// </summary>
    Entry? FindNativeEntry(in SystemFontFile file, string? family, in FontQuery query)
    {
        var faces = LoadSystemFaces(file.Path);
        if (faces.Length == 0) return null;
        if (family is not null && !file.PlatformOutlines)
        {
            var matches = new List<Entry>(faces.Length);
            for (int i = 0; i < faces.Length; i++)
                if (MatchesFamily(faces[i], family)) matches.Add(CreateEntry(faces[i], _entries.Count + faces.Length - i, file.Path));
            if (SelectBest(matches, query) is { } best) return best;
        }

        int index = -1;
        if (file.PostScriptName is { Length: > 0 } postScriptName)
            for (int i = 0; i < faces.Length && index < 0; i++)
                if (faces[i] is OpenTypeFace ot && string.Equals(ot.Names.PostScriptName, postScriptName, StringComparison.Ordinal))
                    index = i;
        // 可变字体的命名实例有自己的 PostScript 名称，name 表 ID 6 只记默认实例的（苹方 UI：-Regular 与 -Default），按连字符前的部分对应
        if (index < 0 && file.PostScriptName is { } instance && instance.LastIndexOf('-') is var dash && dash > 0)
            for (int i = 0; i < faces.Length && index < 0; i++)
                if (faces[i] is OpenTypeFace ot && ot.Names.PostScriptName is { } other
                    && other.Length > dash && other[dash] == '-' && string.CompareOrdinal(other, 0, instance, 0, dash) == 0)
                    index = i;
        if (index < 0) index = (uint)file.FaceIndex < (uint)faces.Length ? file.FaceIndex : faces.Length == 1 ? 0 : -1;
        return index < 0 ? null : CreateEntry(faces[index], _entries.Count, file.Path, file.PlatformOutlines);
    }

    /// <summary><see cref="FindSystemFamily"/> 的结果换成可绘制的字型；没有该族或该族画不出内容时返回 null。</summary>
    FontFace? ResolveSystemFamily(string family, in FontQuery query, bool allowFullIndex) =>
        FindSystemFamily(family, query, allowFullIndex) is { } entry ? ToRenderableFace(entry, query) : null;

    /// <summary>
    /// 解析一个族名对应的系统字型：Windows 常见字体先按（族名、字重、斜体）零枚举直探单文件，
    /// 再按文件名猜测（少数文件），最后按需查全量索引。返回风格最接近 <paramref name="query"/> 的字型；没有该族时返回 null。
    /// </summary>
    Entry? FindSystemFamily(string family, in FontQuery query, bool allowFullIndex)
    {
        if (_systemFonts is null || string.IsNullOrWhiteSpace(family)) return null;
        if (!_systemFamilies.TryGetValue(family, out var entries))
        {
            // 0. 平台零枚举直探（Windows / Android / iOS CoreText）：只加载当前请求的单个字体文件，
            //    跳过全盘目录枚举与未使用字重变体的 mmap。索引建立后同样先直探：provider 给出的索引
            //    （Android fonts.xml）以别名为键，不含 Roboto 这样的真实族名，只查索引会让默认字体从此找不到。
            // 操作系统字体服务优先：它认识通用族名与系统别名，且不需要枚举字体目录
            if (_systemFonts.TryMatchFont(family, query.Weight.Value, query.Style, out var native)
                && FindNativeEntry(native, family, query) is { } matched)
                return matched;
            string effective = family;
            if (!_generic.ContainsKey(effective) && IsGenericFamily(effective))
                effective = ResolveGenericDefaultFamily(effective) ?? _systemFonts.DefaultFamilyName ?? effective;
            // 系统没有映射的通用族（cursive、fantasy）落到默认族：同样经字体服务解析，拿到可实例化的字型
            if (!ReferenceEquals(effective, family)
                && _systemFonts.TryMatchFont(effective, query.Weight.Value, query.Style, out native)
                && FindNativeEntry(native, effective, query) is { } substituted)
                return substituted;
            if (_systemFonts.TryFindFontFile(effective, query.Weight.Value, query.Style) is { Length: > 0 } directPath)
            {
                var faces = LoadSystemFaces(directPath);
                var matches = new List<Entry>(faces.Length);
                // 序号递减：描述符完全相同时取文件中靠前的面（SelectBest 取序号较大者）
                for (int i = 0; i < faces.Length; i++)
                    if (MatchesFamily(faces[i], effective)) matches.Add(CreateEntry(faces[i], _entries.Count + faces.Length - i, directPath));
                // 若系统直探给出了有效文件（如 iOS 私有系统族名或 Android 静态别名），且文件内只有一个族，仍可安全使用其中的面
                if (matches.Count == 0 && faces.Length <= 4)
                    for (int i = 0; i < faces.Length; i++) matches.Add(CreateEntry(faces[i], _entries.Count + faces.Length - i, directPath));
                if (SelectBest(matches, query) is { } best) return best;
            }

            entries = LookupSystemFamily(family, allowFullIndex);
            // 只有在命中或全量索引已建立时才写入缓存（避免快速遍把需要全量索引才能发现的字族永久记为 null）
            if (entries is not null || _systemIndexBuilt)
                _systemFamilies[family] = entries;
        }
        return entries is { Length: > 0 } ? SelectBest(entries, query) : null;
    }

    Entry[]? LookupSystemFamily(string family, bool allowFullIndex)
    {
        // 通用族名没有映射时使用平台对应默认族
        if (!_generic.ContainsKey(family) && IsGenericFamily(family))
            family = ResolveGenericDefaultFamily(family) ?? _systemFonts!.DefaultFamilyName ?? family;
        var normalized = NormalizeFamily(family);
        if (normalized.Length == 0) return null;

        // 1. 文件名提示：族名与文件名（去掉风格后缀）互相包含时只加载少数文件
        if (!_systemIndexHasAllNames)
        {
            var hints = new List<Entry>();
            foreach (var path in _systemFonts!.FontFiles)
            {
                var file = NormalizeFamily(Path.GetFileNameWithoutExtension(path));
                if (!IsFileNameHint(file, normalized, family)) continue;
                foreach (var face in LoadSystemFaces(path))
                    if (MatchesFamily(face, family)) hints.Add(CreateEntry(face, _entries.Count + hints.Count, path));
            }
            if (hints.Count > 0) return hints.ToArray();
        }

        if (!allowFullIndex && !_systemIndexBuilt) return null;

        // 2. 全量索引（Windows 的系统字体文件名与族名无关，例如 msyh.ttc → Microsoft YaHei）。
        //    索引只记录位置，命中后再加载该族的字型。
        BuildSystemIndex();
        return _systemIndex.TryGetValue(family, out var refs) ? LoadSystemEntries(refs) : null;
    }

    /// <summary>加载索引中某个族的全部字型（文件按路径缓存，只会加载真正用到的族）。</summary>
    Entry[]? LoadSystemEntries(List<SystemFaceRef> refs)
    {
        var entries = new List<Entry>(refs.Count);
        foreach (var r in refs)
        {
            var faces = LoadSystemFaces(r.Path);
            if ((uint)r.FaceIndex >= (uint)faces.Length) continue;
            entries.Add(CreateEntry(faces[r.FaceIndex], _entries.Count + entries.Count, r.Path));
        }
        return entries.Count > 0 ? entries.ToArray() : null;
    }

    static bool IsFileNameHint(string file, string normalized, string family)
    {
        if (file.Length < 4 || normalized.Length < 3) return false;
        if (file.Contains(normalized, StringComparison.Ordinal) || normalized.Contains(file, StringComparison.Ordinal)) return true;
        // 常见缩写：msyh.ttc → Microsoft YaHei，simsun.ttf → SimSun，malgun.ttf → Malgun Gothic
        return s_shortFileNames.TryGetValue(file, out var full)
            && NormalizeFamily(full).Equals(normalized, StringComparison.Ordinal);
    }

    static readonly Dictionary<string, string> s_shortFileNames = new(StringComparer.Ordinal)
    {
        ["msyh"] = "Microsoft YaHei", ["msyhbd"] = "Microsoft YaHei", ["msyhl"] = "Microsoft YaHei",
        ["msjh"] = "Microsoft JhengHei", ["msjhbd"] = "Microsoft JhengHei",
        ["simsun"] = "SimSun", ["simhei"] = "SimHei", ["simkai"] = "KaiTi", ["simfang"] = "FangSong",
        ["mingliu"] = "MingLiU", ["malgun"] = "Malgun Gothic", ["gulim"] = "Gulim", ["batang"] = "Batang",
        ["meiryo"] = "Meiryo", ["msgothic"] = "MS Gothic", ["yugoth"] = "Yu Gothic",
        ["segoeui"] = "Segoe UI", ["segoeuib"] = "Segoe UI", ["segoeuii"] = "Segoe UI",
        ["segoeuil"] = "Segoe UI", ["segoeuisl"] = "Segoe UI", ["segoeuiz"] = "Segoe UI",
        ["seguisb"] = "Segoe UI", ["seguibl"] = "Segoe UI", ["seguivar"] = "Segoe UI Variable",
        ["seguiemj"] = "Segoe UI Emoji", ["seguisym"] = "Segoe UI Symbol",
        ["cascadiamono"] = "Cascadia Mono", ["cascadiacode"] = "Cascadia Code",
        ["pingfang"] = "PingFang SC", ["hiraginosans"] = "Hiragino Sans",
        ["hiraginosansgb"] = "Hiragino Sans GB", ["applesdgothicneo"] = "Apple SD Gothic Neo",
        ["applegothic"] = "AppleGothic", ["arialunicode"] = "Arial Unicode MS",
        ["consola"] = "Consolas", ["consolab"] = "Consolas", ["consolai"] = "Consolas", ["consolaz"] = "Consolas",
    };

    void BuildSystemIndex()
    {
        if (_systemIndexBuilt || _systemFonts is null) return;
        _systemIndexBuilt = true;
        // 平台快路径 1：provider 提供的结构化家族索引（例如 Android /system/etc/fonts.xml）
        if (_systemFonts.TryBuildFamilyIndex() is { Count: > 0 } providerMap)
        {
            var ttcVisited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in providerMap)
            {
                var paths = pair.Value;
                for (int p = 0; p < paths.Count; p++)
                {
                    string path = paths[p];
                    if (path.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".otc", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!ttcVisited.Add(path)) continue;
                        var faces = OpenTypeNameIndex.ReadFamilyNames(path);
                        for (int i = 0; i < faces.Count; i++)
                            foreach (var name in faces[i])
                            {
                                if (!_systemIndex.TryGetValue(name, out var ttcList))
                                    _systemIndex.Add(name, ttcList = new List<SystemFaceRef>());
                                ttcList.Add(new SystemFaceRef(path, i));
                            }
                        continue;
                    }
                    if (!_systemIndex.TryGetValue(pair.Key, out var list))
                        _systemIndex.Add(pair.Key, list = new List<SystemFaceRef>());
                    list.Add(new SystemFaceRef(path, 0));
                }
            }
            return;
        }
        _systemIndexHasAllNames = true;
        // 平台快路径 2：Windows 从注册表直接建表，避免打开数百个 .ttf 文件读 name 表；仅 .ttc/.otc 集合文件按需读面序号。
        if (_systemFonts is DirectorySystemFontProvider dirProvider
            && dirProvider.TryReadWindowsRegistryFontMap() is { Count: > 0 } regMap)
        {
            var ttcVisited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in regMap)
            {
                var paths = pair.Value;
                for (int p = 0; p < paths.Count; p++)
                {
                    string path = paths[p];
                    if (path.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".otc", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!ttcVisited.Add(path)) continue;
                        var faces = OpenTypeNameIndex.ReadFamilyNames(path);
                        for (int i = 0; i < faces.Count; i++)
                            foreach (var name in faces[i])
                            {
                                if (!_systemIndex.TryGetValue(name, out var ttcList))
                                    _systemIndex.Add(name, ttcList = new List<SystemFaceRef>());
                                ttcList.Add(new SystemFaceRef(path, i));
                            }
                        continue;
                    }
                    if (!_systemIndex.TryGetValue(pair.Key, out var list))
                        _systemIndex.Add(pair.Key, list = new List<SystemFaceRef>());
                    list.Add(new SystemFaceRef(path, 0));
                }
            }
            return;
        }
        foreach (var path in _systemFonts.FontFiles)
        {
            var faces = OpenTypeNameIndex.ReadFamilyNames(path);
            for (int i = 0; i < faces.Count; i++)
                foreach (var name in faces[i])
                {
                    if (!_systemIndex.TryGetValue(name, out var list)) _systemIndex.Add(name, list = new List<SystemFaceRef>());
                    list.Add(new SystemFaceRef(path, i));
                }
        }
    }

    FontFace[] LoadSystemFaces(string path)
    {
        if (_systemFaces.TryGetValue(path, out var cached)) return cached;
        return _systemFaces[path] = ReadSystemFaces(path, out _);
    }

    /// <summary>
    /// 读取一个系统字体文件中的全部字型（内存映射，见 <see cref="FontFileData"/>）。
    /// <paramref name="owner"/> 非 null 时释放它即解除映射；字型被保留时不要释放。无法解析的文件返回空数组。
    /// </summary>
    static FontFace[] ReadSystemFaces(string path, out IDisposable? owner)
    {
        owner = null;
        try
        {
            var loaded = OpenTypeFace.LoadAll(FontFileData.Open(path, out owner));
            var faces = new FontFace[loaded.Count];
            for (int i = 0; i < faces.Length; i++) faces[i] = loaded[i];
            return faces;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidFontException
            or NotSupportedException or ArgumentOutOfRangeException)
        {
            owner?.Dispose();
            owner = null;
            return Array.Empty<FontFace>();
        }
    }

    static Entry CreateEntry(FontFace face, int order, string path, bool platformOutlines = false)
    {
        var d = face.Descriptor;
        var names = new List<string>(2);
        if (d.FamilyName.Length > 0) names.Add(d.FamilyName);
        if (face is OpenTypeFace ot && ot.Names.Family is { Length: > 0 } legacy
            && !names.Exists(n => string.Equals(n, legacy, StringComparison.OrdinalIgnoreCase)))
            names.Add(legacy);
        return new Entry(face, d, names.ToArray(), order, path, platformOutlines);
    }

    static bool MatchesFamily(FontFace face, string family)
    {
        if (face.Descriptor.FamilyName.Equals(family, StringComparison.OrdinalIgnoreCase)) return true;
        return face is OpenTypeFace ot && ot.Names.Family is { Length: > 0 } legacy
            && legacy.Equals(family, StringComparison.OrdinalIgnoreCase);
    }

    static bool IsGenericFamily(string name) => name.Equals("sans-serif", StringComparison.OrdinalIgnoreCase)
        || name.Equals("system-ui", StringComparison.OrdinalIgnoreCase)
        || name.Equals("-apple-system", StringComparison.OrdinalIgnoreCase)
        || name.Equals("BlinkMacSystemFont", StringComparison.OrdinalIgnoreCase)
        || name.Equals("ui-sans-serif", StringComparison.OrdinalIgnoreCase)
        || name.Equals("serif", StringComparison.OrdinalIgnoreCase)
        || name.Equals("ui-serif", StringComparison.OrdinalIgnoreCase)
        || name.Equals("monospace", StringComparison.OrdinalIgnoreCase)
        || name.Equals("ui-monospace", StringComparison.OrdinalIgnoreCase)
        || name.Equals("cursive", StringComparison.OrdinalIgnoreCase)
        || name.Equals("fantasy", StringComparison.OrdinalIgnoreCase);

    string? ResolveGenericDefaultFamily(string genericName)
    {
        if (genericName.Equals("monospace", StringComparison.OrdinalIgnoreCase)
            || genericName.Equals("ui-monospace", StringComparison.OrdinalIgnoreCase))
        {
            string mono = AwAUI.Text.SystemFonts.IsMacOsPlatform() || AwAUI.Text.SystemFonts.IsIosPlatform() ? "Menlo"
                : AwAUI.Text.SystemFonts.IsAndroidPlatform() ? "Droid Sans Mono"
                : System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows) ? "Consolas"
                : "DejaVu Sans Mono";
            if (_systemFonts?.TryFindFontFile(mono, 400, FontStyle.Normal) is { Length: > 0 }) return mono;
            if (LookupSystemFamily(mono, allowFullIndex: false) is { Length: > 0 } entries)
            {
                _systemFamilies[mono] = entries;
                return mono;
            }
        }
        return _systemFonts?.DefaultFamilyName;
    }

    /// <summary>族名 / 文件名归一化：只保留字母与数字并转小写，忽略空格、连字符与风格后缀。</summary>
    static string NormalizeFamily(string name)
    {
        var buffer = new char[name.Length];
        int n = 0;
        foreach (var c in name)
            if (char.IsLetterOrDigit(c)) buffer[n++] = char.ToLowerInvariant(c);
        return new string(buffer, 0, n);
    }


    static Entry? BestWithGlyph(List<Entry> family, int codePoint, in FontQuery query, List<Entry> scratch, HashSet<Entry> visited)
    {
        scratch.Clear();
        foreach (var e in family)
            if (visited.Add(e) && e.Face.TryGetGlyph(codePoint, out _))   // 已检查过的字型不再重复检查
                scratch.Add(e);
        return scratch.Count == 0 ? null : SelectBest(scratch, query);
    }

    IEnumerable<string> ExpandFamilies(IReadOnlyList<string> families)
    {
        foreach (var f in families)
        {
            if (f is null) continue;
            var name = f.Trim();
            if (_generic.TryGetValue(name, out var mapped))
                foreach (var m in mapped) yield return m;
            else yield return name;
        }
    }

    /// <summary>
    /// 字体匹配查询的缓存键：族名列表按内容比较。查找时引用调用方的列表（不分配）；
    /// 入表前 <see cref="Detach"/> 复制一份，避免调用方之后修改列表让缓存键与自身哈希不一致。
    /// </summary>
    readonly struct MatchKey : IEquatable<MatchKey>
    {
        readonly IReadOnlyList<string> _families;
        readonly int _hash;

        public MatchKey(in FontQuery query)
        {
            _families = query.Families;
            Weight = query.Weight.Value;
            Style = query.Style;
            Stretch = query.Stretch;
            int h = HashCodeCompat.Combine(Weight, (int)Style, (int)Stretch);
            h = HashCodeCompat.Combine(h, _families.Count);
            for (int i = 0; i < _families.Count; i++)
            {
                var f = _families[i];
                h = HashCodeCompat.Combine(h, f is null ? 0 : StringComparer.Ordinal.GetHashCode(f));
            }
            _hash = h;
        }

        MatchKey(in MatchKey key, IReadOnlyList<string> families)
        {
            this = key;
            _families = families;
        }

        public int Weight { get; }
        public FontStyle Style { get; }
        public FontStretch Stretch { get; }

        public MatchKey Detach()
        {
            int count = _families.Count;
            var copy = new string[count];
            for (int i = 0; i < count; i++) copy[i] = _families[i];
            return new MatchKey(this, copy);
        }

        public bool Equals(MatchKey other)
        {
            if (_hash != other._hash || Weight != other.Weight || Style != other.Style || Stretch != other.Stretch
                || _families.Count != other._families.Count) return false;
            for (int i = 0; i < _families.Count; i++)
                if (!string.Equals(_families[i], other._families[i], StringComparison.Ordinal)) return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is MatchKey key && Equals(key);
        public override int GetHashCode() => _hash;
    }

    readonly struct FallbackKey : IEquatable<FallbackKey>
    {
        readonly IReadOnlyList<string> _families;
        readonly string _locale;
        readonly int _codePoint;
        readonly int _weight;
        readonly FontStyle _style;
        readonly FontStretch _stretch;
        readonly int _hash;

        public FallbackKey(int codePoint, in FontQuery query, string? locale)
        {
            _codePoint = codePoint;
            _families = query.Families;
            _locale = locale ?? string.Empty;
            _weight = query.Weight.Value;
            _style = query.Style;
            _stretch = query.Stretch;
            int h = HashCodeCompat.Combine(codePoint, _weight, (int)_style, (int)_stretch);
            h = HashCodeCompat.Combine(h, StringComparer.Ordinal.GetHashCode(_locale), _families.Count);
            for (int i = 0; i < _families.Count; i++)
            {
                var f = _families[i];
                h = HashCodeCompat.Combine(h, f is null ? 0 : StringComparer.Ordinal.GetHashCode(f));
            }
            _hash = h;
        }

        FallbackKey(in FallbackKey key, IReadOnlyList<string> families)
        {
            this = key;
            _families = families;
        }

        public FallbackKey Detach()
        {
            int count = _families.Count;
            var copy = new string[count];
            for (int i = 0; i < count; i++) copy[i] = _families[i];
            return new FallbackKey(this, copy);
        }

        public bool Equals(FallbackKey other)
        {
            if (_hash != other._hash || _codePoint != other._codePoint || _weight != other._weight
                || _style != other._style || _stretch != other._stretch
                || !string.Equals(_locale, other._locale, StringComparison.Ordinal)
                || _families.Count != other._families.Count) return false;
            for (int i = 0; i < _families.Count; i++)
                if (!string.Equals(_families[i], other._families[i], StringComparison.Ordinal)) return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is FallbackKey other && Equals(other);
        public override int GetHashCode() => _hash;
    }

    // ---------------------------------------------------------------- CSS Fonts 4 §5.2 字体匹配（零堆分配单遍扫描）

    static Entry? SelectBest(IReadOnlyList<Entry> faces, in FontQuery query)
    {
        int count = faces.Count;
        if (count == 0) return null;
        if (count == 1) return faces[0];

        // 1. 字宽
        float desired = query.Stretch.ToPercentage();
        float chosenStretch = faces[0].Descriptor.Stretch.ToPercentage();
        for (int i = 1; i < count; i++)
        {
            float s = faces[i].Descriptor.Stretch.ToPercentage();
            if (StretchBetter(s, chosenStretch, desired)) chosenStretch = s;
        }

        // 2. 风格优先级（0 最优，1 次优，2 兜底）
        FontStyle s0, s1;
        switch (query.Style)
        {
            case FontStyle.Italic:
                s0 = FontStyle.Italic; s1 = FontStyle.Oblique;
                break;
            case FontStyle.Oblique:
                s0 = FontStyle.Oblique; s1 = FontStyle.Italic;
                break;
            default:
                s0 = FontStyle.Normal; s1 = FontStyle.Oblique;
                break;
        }

        int bestStyleRank = 3;
        for (int i = 0; i < count; i++)
        {
            var e = faces[i];
            if (e.Descriptor.Stretch.ToPercentage() != chosenStretch) continue;
            int rank = e.Descriptor.Style == s0 ? 0 : e.Descriptor.Style == s1 ? 1 : 2;
            if (rank < bestStyleRank)
            {
                bestStyleRank = rank;
                if (rank == 0) break;
            }
        }

        // 3. 字重；完全相同的描述符取最后注册的（与 @font-face 一致）
        int w = query.Weight.Value;
        Entry? best = null;
        for (int i = 0; i < count; i++)
        {
            var e = faces[i];
            if (e.Descriptor.Stretch.ToPercentage() != chosenStretch) continue;
            int rank = e.Descriptor.Style == s0 ? 0 : e.Descriptor.Style == s1 ? 1 : 2;
            if (rank != bestStyleRank) continue;

            if (best is null) best = e;
            else
            {
                int a = e.Descriptor.Weight.Value, b = best.Descriptor.Weight.Value;
                if (a == b ? e.Order > best.Order : WeightBetter(a, b, w)) best = e;
            }
        }
        return best;
    }

    /// <summary>字宽 <paramref name="a"/> 是否比 <paramref name="b"/> 更接近期望值（按 CSS 的方向优先规则）。</summary>
    static bool StretchBetter(float a, float b, float desired)
    {
        if (a == b) return false;
        return Rank(a) < Rank(b);

        float Rank(float s)
        {
            // 期望 ≤ 100%：先更窄（由近到远），再更宽；期望 > 100%：先更宽，再更窄
            if (desired <= 100) return s <= desired ? desired - s : 1000 + s - desired;
            return s >= desired ? s - desired : 1000 + desired - s;
        }
    }

    /// <summary>字重 <paramref name="a"/> 是否比 <paramref name="b"/> 更接近期望值 <paramref name="w"/>。</summary>
    static bool WeightBetter(int a, int b, int w) => WeightRank(a, w) < WeightRank(b, w);

    static int WeightRank(int x, int w)
    {
        if (w >= 400 && w <= 500)
        {
            // 先 [w, 500] 升序，再 < w 降序，再 > 500 升序
            if (x >= w && x <= 500) return x - w;
            if (x < w) return 2000 + (w - x);
            return 4000 + (x - 500);
        }
        if (w < 400)
            // 先 ≤ w 降序，再 > w 升序
            return x <= w ? w - x : 2000 + (x - w);
        // w > 500：先 ≥ w 升序，再 < w 降序
        return x >= w ? x - w : 2000 + (w - x);
    }
}
