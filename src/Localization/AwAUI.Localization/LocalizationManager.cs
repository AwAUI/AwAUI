using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.UI;

namespace AwAUI.Localization;

/// <summary>
/// 本地化管理器：响应式当前文化、文化回退链、多源叠加与缺键策略。
/// <para>
/// <b>响应式</b>：<see cref="CurrentCulture"/> 与 <see cref="Version"/> 是 <see cref="State{T}"/>；在组件 <c>Build()</c> 中调用
/// <see cref="T(string)"/> 等方法会自动登记依赖，切换文化或来源热重载时只有读过翻译的组件重建。
/// </para>
/// <para>
/// <b>回退链</b>：<c>zh-Hans-CN → zh-Hans → zh → FallbackCulture（默认 en）</c>，再到不变文化（<c>""</c>）。
/// 链上每种文化依次查找，先命中者生效。
/// </para>
/// <para>
/// <b>多源叠加</b>：同一文化下，后注册的 <see cref="LocalizationSource"/> 覆盖先注册者（基础语言包 + 业务 / 插件覆盖包）；
/// 文化的具体程度优先于来源顺序（<c>zh-Hans</c> 中的条目优先于覆盖包 <c>zh</c> 中的同名条目）。
/// </para>
/// <para>
/// <b>线程</b>：查询可在任意线程进行（内部缓存加锁）；来源的 <see cref="LocalizationSource.Changed"/> 可在后台线程触发，
/// 对 <see cref="Version"/> 的写入由 <see cref="State{T}"/> 自动封送到 UI 线程。
/// </para>
/// </summary>
public sealed class LocalizationManager : IDisposable
{
    static LocalizationManager? s_default;

    readonly object _gate = new();
    readonly List<LocalizationSource> _sources = new();
    readonly Dictionary<LocalizationSource, Action> _handlers = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<LoadKey, LocalizationCatalog?> _loaded = new();
    readonly Dictionary<string, ResolvedCulture> _resolved = new(StringComparer.Ordinal);
    CultureInfo _fallbackCulture;
    LocalizationFormatter _formatter = DefaultLocalizationFormatter.Instance;
    MissingKeyBehavior _missingKeyBehavior;
    MissingKeyHandler? _missingKeyHandler;
    int _generation;
    bool _disposed;

    /// <summary>
    /// 创建管理器。<paramref name="culture"/> 默认为 <see cref="CultureInfo.CurrentUICulture"/>，
    /// <paramref name="fallbackCulture"/> 默认为 <c>en</c>。
    /// </summary>
    public LocalizationManager(CultureInfo? culture = null, CultureInfo? fallbackCulture = null)
    {
        _fallbackCulture = fallbackCulture ?? TryGetCulture("en") ?? CultureInfo.InvariantCulture;
        CurrentCulture = new State<CultureInfo>(culture ?? CultureInfo.CurrentUICulture);
        IsRightToLeft = new Computed<bool>(() => CurrentCulture.Value.TextInfo.IsRightToLeft);
        Version = new State<int>(0);
    }

    /// <summary>
    /// 进程级默认管理器：组件树中没有 <see cref="LocalizationProvider"/> 时，<c>this.T(...)</c> 与 <see cref="LocalizedText"/> 使用它。
    /// 首次访问时以当前 UI 文化创建；应用可在启动时替换。
    /// </summary>
    public static LocalizationManager Default
    {
        get
        {
            var d = Volatile.Read(ref s_default);
            if (d is not null) return d;
            Interlocked.CompareExchange(ref s_default, new LocalizationManager(), null);
            return s_default!;
        }
        set => Volatile.Write(ref s_default, value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>
    /// 当前文化（响应式）。可直接写入 <c>CurrentCulture.Value</c>，也可调用 <see cref="SetCulture(CultureInfo)"/>
    /// （后者还会按 <see cref="ApplyToThreadCulture"/> 同步线程文化）。
    /// </summary>
    public State<CultureInfo> CurrentCulture { get; }

    /// <summary>当前文化是否从右向左书写（由 <see cref="CultureInfo.TextInfo"/> 的 <c>IsRightToLeft</c> 派生，响应式）。</summary>
    public Computed<bool> IsRightToLeft { get; }

    /// <summary>翻译数据版本（响应式）：来源增删、热重载、格式化器 / 回退文化 / 缺键策略变化时递增。</summary>
    public State<int> Version { get; }

    /// <summary>当前文化（读取会登记响应式依赖）。</summary>
    public CultureInfo Culture => CurrentCulture.Value;

    /// <summary>回退文化（默认 <c>en</c>），位于回退链末尾、不变文化之前。</summary>
    public CultureInfo FallbackCulture
    {
        get => _fallbackCulture;
        set
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            if (value.Equals(_fallbackCulture)) return;
            _fallbackCulture = value;
            Invalidate(null);
        }
    }

    /// <summary>插值引擎（默认 <see cref="DefaultLocalizationFormatter.Instance"/>）。</summary>
    public LocalizationFormatter Formatter
    {
        get => _formatter;
        set
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            if (ReferenceEquals(value, _formatter)) return;
            _formatter = value;
            BumpVersion();
        }
    }

    /// <summary>缺键策略（默认 <see cref="MissingKeyBehavior.ReturnKey"/>）。</summary>
    public MissingKeyBehavior MissingKeyBehavior
    {
        get => _missingKeyBehavior;
        set
        {
            if (value == _missingKeyBehavior) return;
            _missingKeyBehavior = value;
            BumpVersion();
        }
    }

    /// <summary><see cref="MissingKeyBehavior.Custom"/> 时调用的回调。</summary>
    public MissingKeyHandler? MissingKeyHandler
    {
        get => _missingKeyHandler;
        set
        {
            if (ReferenceEquals(value, _missingKeyHandler)) return;
            _missingKeyHandler = value;
            BumpVersion();
        }
    }

    /// <summary>
    /// 为 true 时 <see cref="SetCulture(CultureInfo)"/> 同时设置 <see cref="CultureInfo.CurrentCulture"/> / <see cref="CultureInfo.CurrentUICulture"/>
    /// 及其线程默认值，使应用内其他 <c>ToString()</c> 的数字 / 日期格式一并切换。默认 false。
    /// </summary>
    public bool ApplyToThreadCulture { get; set; }

    /// <summary>
    /// 来源加载失败（文件格式错误、IO 异常）时触发；该来源在该文化下视为没有数据。
    /// 没有订阅者时异常向调用方抛出（便于开发期及早发现问题）。
    /// </summary>
    public event Action<LocalizationSource, CultureInfo, Exception>? LoadFailed;

    /// <summary>已注册的来源（按注册顺序，后者优先）。</summary>
    public IReadOnlyList<LocalizationSource> Sources
    {
        get
        {
            lock (_gate) return _sources.ToArray();
        }
    }

    /// <summary>注册来源（覆盖先注册的来源中的同名条目），并订阅其变化通知。</summary>
    public LocalizationManager AddSource(LocalizationSource source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        ThrowIfDisposed();
        lock (_gate)
        {
            if (_handlers.ContainsKey(source)) throw new InvalidOperationException("该来源已注册。");
            Action handler = () => Invalidate(source);
            _handlers[source] = handler;
            _sources.Add(source);
            source.Changed += handler;
        }
        Invalidate(null);
        return this;
    }

    /// <summary>移除来源（不释放它）。</summary>
    public bool RemoveSource(LocalizationSource source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        lock (_gate)
        {
            if (!_handlers.Remove(source, out var handler)) return false;
            source.Changed -= handler;
            _sources.Remove(source);
        }
        Invalidate(null);
        return true;
    }

    /// <summary>切换当前文化。</summary>
    public void SetCulture(CultureInfo culture)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        if (ApplyToThreadCulture)
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
        }
        CurrentCulture.Value = culture;
    }

    /// <summary>按名称切换当前文化（<c>"zh-CN"</c>、<c>"ar"</c>；下划线形式亦可）。</summary>
    public void SetCulture(string cultureName) =>
        SetCulture(CultureInfo.GetCultureInfo(LocalizationSource.NormalizeCultureName(cultureName)));

    /// <summary>先异步预加载 <paramref name="culture"/> 整条回退链的数据（使用 <see cref="LocalizationSource.LoadAsync"/>），再切换文化。</summary>
    public async Task SetCultureAsync(CultureInfo culture, CancellationToken cancellationToken = default)
    {
        await PreloadAsync(culture, cancellationToken).ConfigureAwait(true);
        SetCulture(culture);
    }

    /// <summary>异步预加载 <paramref name="culture"/> 整条回退链在所有来源中的数据（远程 / 数据库来源在切换前调用，避免 UI 线程阻塞）。</summary>
    public async Task PreloadAsync(CultureInfo culture, CancellationToken cancellationToken = default)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        ThrowIfDisposed();
        var chain = GetFallbackChain(culture);
        LocalizationSource[] sources;
        int generation;
        lock (_gate)
        {
            sources = _sources.ToArray();
            generation = _generation;
        }
        foreach (var source in sources)
        {
            foreach (var c in chain)
            {
                var key = new LoadKey(source, c.Name);
                lock (_gate)
                {
                    if (_loaded.ContainsKey(key)) continue;
                }
                LocalizationCatalog? catalog;
                try
                {
                    catalog = await source.LoadAsync(c, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException && LoadFailed is not null)
                {
                    LoadFailed?.Invoke(source, c, e);
                    catalog = null;
                }
                lock (_gate)
                {
                    // 预加载期间来源发生变化：丢弃可能过期的结果，交给下一次同步查询重新加载
                    if (_generation != generation) return;
                    _loaded[key] = catalog;
                    _resolved.Clear();
                }
            }
        }
    }

    /// <summary>丢弃全部缓存并重新加载（界面随之更新）。</summary>
    public void Reload() => Invalidate(null);

    /// <summary>
    /// 计算 <paramref name="culture"/> 的回退链：沿 <see cref="CultureInfo.Parent"/> 与名称截断
    /// （<c>zh-Hans-CN → zh-Hans → zh</c>），再接 <see cref="FallbackCulture"/> 的链，最后是不变文化。
    /// </summary>
    public IReadOnlyList<CultureInfo> GetFallbackChain(CultureInfo culture)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        var names = new List<string>();
        AppendChain(names, culture);
        AppendChain(names, _fallbackCulture);
        var result = new List<CultureInfo>(names.Count + 1);
        foreach (var n in names)
        {
            var c = n == culture.Name ? culture : TryGetCulture(n);
            if (c is not null) result.Add(c);
        }
        result.Add(CultureInfo.InvariantCulture);
        return result;
    }

    static void AppendChain(List<string> names, CultureInfo culture)
    {
        // 先沿 Parent 链（ICU 下 zh-CN 的父文化是 zh-Hans），再补名称截断（zh-Hans-CN → zh-Hans → zh）
        var local = new List<string>();
        for (var c = culture; c is not null && c.Name.Length > 0; c = c.Parent)
        {
            if (local.Contains(c.Name)) break;
            local.Add(c.Name);
        }
        int count = local.Count;
        for (int k = 0; k < count; k++)
        {
            var n = local[k];
            for (int dash = n.LastIndexOf('-'); dash > 0; dash = n.LastIndexOf('-'))
            {
                n = n.Substring(0, dash);
                if (!local.Contains(n)) local.Add(n);
            }
        }
        foreach (var n in local)
            if (!names.Contains(n)) names.Add(n);
    }

    /// <summary>所有来源可提供的文化（去重，按首次出现顺序）。</summary>
    public IReadOnlyList<CultureInfo> GetAvailableCultures()
    {
        var names = new List<string>();
        foreach (var s in Sources)
            foreach (var n in s.GetAvailableCultures())
            {
                var norm = LocalizationSource.NormalizeCultureName(n);
                if (!names.Exists(x => string.Equals(x, norm, StringComparison.OrdinalIgnoreCase))) names.Add(norm);
            }
        var result = new List<CultureInfo>(names.Count);
        foreach (var n in names)
            if (TryGetCulture(n) is { } c) result.Add(c);
        return result;
    }

    // ---------------- 查询 ----------------

    /// <summary>翻译 <paramref name="key"/>（无参数）。在 <c>Build()</c> 中调用会登记响应式依赖。</summary>
    public string T(string key) => Format(key, null, default);

    /// <summary>翻译并以位置参数插值（<c>{0}</c>、<c>{1}</c> ...）。</summary>
    public string T(string key, params object?[] args) => Format(key, null, new LocalizationArguments(args));

    /// <summary>翻译并以命名参数插值：<c>T("hello", ("name", user))</c>。</summary>
    public string T(string key, params (string Name, object? Value)[] args) => Format(key, null, LocalizationArguments.FromNamed(args));

    /// <summary>翻译并以命名参数插值。</summary>
    public string T(string key, IReadOnlyDictionary<string, object?> args) => Format(key, null, new LocalizationArguments(null, args));

    /// <summary>
    /// 复数翻译：目录中的复数条目按 <paramref name="count"/> 选择形式（顶层 <c>#</c> 替换为数量）；
    /// 普通条目照常插值，模板中的 <c>{count}</c>（及 ICU <c>{count, plural, ...}</c>）解析为数量。
    /// </summary>
    public string Plural(string key, long count, params object?[] args) => Format(key, null, new LocalizationArguments(args, null, count));

    /// <inheritdoc cref="Plural(string, long, object?[])" />
    public string Plural(string key, double count, params object?[] args) => Format(key, null, new LocalizationArguments(args, null, count));

    /// <inheritdoc cref="Plural(string, long, object?[])" />
    public string Plural(string key, decimal count, params object?[] args) => Format(key, null, new LocalizationArguments(args, null, count));

    /// <summary>以完整参数翻译。</summary>
    public string Format(string key, in LocalizationArguments arguments) => Format(key, null, arguments);

    /// <summary>
    /// 以完整参数翻译；找不到 <paramref name="key"/> 时若 <paramref name="defaultPattern"/> 非 null，则以它为模板格式化
    /// （代码内置默认文案），否则按 <see cref="MissingKeyBehavior"/> 处理。
    /// </summary>
    public string Format(string key, string? defaultPattern, in LocalizationArguments arguments)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        var current = CurrentCulture.Value;
        _ = Version.Value;
        string pattern;
        CultureInfo formatCulture;
        var args = arguments;
        if (TryFind(key, current, out var entry, out var matched))
        {
            formatCulture = ChooseFormatCulture(matched, current);
            if (arguments.PluralCount is { } count && entry.IsPlural && PluralOperands.TryFrom(count, out var operands))
            {
                pattern = entry.SelectForm(operands, formatCulture);
                args = arguments.WithPluralCount(count, isPluralBranch: true);
            }
            else
            {
                pattern = entry.Value;
            }
        }
        else if (defaultPattern is not null)
        {
            pattern = defaultPattern;
            formatCulture = current;
        }
        else
        {
            return HandleMissing(key, current);
        }
        return _formatter.Format(pattern, formatCulture, args);
    }

    /// <summary>当前文化回退链上是否存在 <paramref name="key"/>（登记响应式依赖）。</summary>
    public bool ContainsKey(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        var current = CurrentCulture.Value;
        _ = Version.Value;
        return TryFind(key, current, out _, out _);
    }

    /// <summary>取得原始条目（未插值）及命中的文化（登记响应式依赖）。</summary>
    public bool TryGetEntry(string key, out LocalizationEntry entry, out CultureInfo culture)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        var current = CurrentCulture.Value;
        _ = Version.Value;
        return TryFind(key, current, out entry, out culture);
    }

    /// <summary>尝试翻译：找不到键时返回 false，不应用缺键策略。</summary>
    public bool TryTranslate(string key, in LocalizationArguments arguments, out string text)
    {
        if (!ContainsKey(key))
        {
            text = string.Empty;
            return false;
        }
        text = Format(key, null, arguments);
        return true;
    }

    string HandleMissing(string key, CultureInfo culture) => _missingKeyBehavior switch
    {
        MissingKeyBehavior.ReturnMarkedKey => "[" + key + "]",
        MissingKeyBehavior.Custom when _missingKeyHandler is { } h => h(key, culture),
        _ => key,
    };

    static CultureInfo ChooseFormatCulture(CultureInfo matched, CultureInfo current)
    {
        // 同语言（或命中不变文化）时用更具体的当前文化格式化数字 / 日期；跨语言回退时用消息自身的语言，保证复数规则与文本一致
        if (matched.Name.Length == 0) return current;
        if (string.Equals(PluralRule.LanguageOf(matched.Name), PluralRule.LanguageOf(current.Name), StringComparison.OrdinalIgnoreCase))
            return current;
        return matched;
    }

    bool TryFind(string key, CultureInfo culture, out LocalizationEntry entry, out CultureInfo matched)
    {
        var resolved = GetResolved(culture);
        var layers = resolved.Layers;
        for (int k = 0; k < layers.Length; k++)
        {
            if (layers[k].Catalog.TryGetEntry(key, out entry))
            {
                matched = layers[k].Culture;
                return true;
            }
        }
        entry = null!;
        matched = culture;
        return false;
    }

    ResolvedCulture GetResolved(CultureInfo culture)
    {
        lock (_gate)
        {
            if (_resolved.TryGetValue(culture.Name, out var r)) return r;
            var chain = GetFallbackChain(culture);
            var layers = new List<(CultureInfo, LocalizationCatalog)>(chain.Count);
            foreach (var c in chain)
            {
                LocalizationCatalog? merged = null;
                bool owned = false;
                foreach (var source in _sources)
                {
                    var cat = LoadCached(source, c);
                    if (cat is null || cat.Count == 0) continue;
                    if (merged is null)
                    {
                        merged = cat;
                    }
                    else
                    {
                        if (!owned)
                        {
                            var copy = new LocalizationCatalog(c);
                            copy.Merge(merged);
                            merged = copy;
                            owned = true;
                        }
                        merged.Merge(cat);
                    }
                }
                if (merged is not null) layers.Add((c, merged));
            }
            r = new ResolvedCulture(layers.ToArray());
            _resolved[culture.Name] = r;
            return r;
        }
    }

    LocalizationCatalog? LoadCached(LocalizationSource source, CultureInfo culture)
    {
        var key = new LoadKey(source, culture.Name);
        if (_loaded.TryGetValue(key, out var cat)) return cat;
        try
        {
            cat = source.Load(culture);
        }
        catch (Exception e) when (LoadFailed is not null)
        {
            LoadFailed?.Invoke(source, culture, e);
            cat = null;
        }
        _loaded[key] = cat;
        return cat;
    }

    void Invalidate(LocalizationSource? source)
    {
        lock (_gate)
        {
            _generation++;
            if (source is null)
            {
                _loaded.Clear();
            }
            else
            {
                var stale = new List<LoadKey>();
                foreach (var k in _loaded.Keys)
                    if (ReferenceEquals(k.Source, source)) stale.Add(k);
                foreach (var k in stale) _loaded.Remove(k);
            }
            _resolved.Clear();
        }
        BumpVersion();
    }

    void BumpVersion() => Version.Update(static v => unchecked(v + 1));

    static CultureInfo? TryGetCulture(string name)
    {
        try
        {
            return CultureInfo.GetCultureInfo(name);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(LocalizationManager));
    }

    /// <summary>取消对所有来源的订阅（不释放来源本身）。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var kv in _handlers) kv.Key.Changed -= kv.Value;
            _handlers.Clear();
            _sources.Clear();
            _loaded.Clear();
            _resolved.Clear();
        }
    }

    readonly record struct LoadKey(LocalizationSource Source, string Culture)
    {
        public bool Equals(LoadKey other) => ReferenceEquals(Source, other.Source) && string.Equals(Culture, other.Culture, StringComparison.Ordinal);

        public override int GetHashCode() => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Source), Culture);
    }

    sealed class ResolvedCulture
    {
        public ResolvedCulture((CultureInfo Culture, LocalizationCatalog Catalog)[] layers) => Layers = layers;

        public (CultureInfo Culture, LocalizationCatalog Catalog)[] Layers { get; }
    }
}
