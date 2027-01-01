using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Css.Animation;
using AwAUI.Css.Media;
using AwAUI.Css.Selectors;
using AwAUI.Css.Syntax;
using AwAUI.Css.Values;

namespace AwAUI.Css.Cascade;

/// <summary>
/// 级联引擎（design/08「级联」）：配置一组有序的样式表（各带来源）与环境，为元素解析计算样式。
/// <para>
/// 排序（CSS Cascade 5，从低到高）：普通 UA → 表现提示（<see cref="StyleElement.PresentationalHints"/>，特异性 0）→
/// 普通作者（层按声明顺序，未分层最后）→ 普通内联 → 动画（空槽）→
/// <c>!important</c> 作者（层逆序，未分层最先）→ <c>!important</c> 内联 → <c>!important</c> UA → 过渡（空槽）→
/// DevTools 覆盖（普通、<c>!important</c>）。同一层级内依次比较特异性与出现顺序。
/// </para>
/// <para>
/// 条件规则：<c>@media</c> 按环境求值（<see cref="EnvironmentChanged"/>）；<c>@supports</c> 在解析时按本引擎的支持情况求值；
/// <c>@container</c> 按元素求值（查询容器的尺寸来自 <see cref="StyleElement.TryGetContainerSize"/>）；<c>@starting-style</c> 中的规则
/// 只在 <see cref="ResolveStartingStyle"/> 中生效。<c>@property</c> 注册的自定义属性见 <see cref="Registry"/>。
/// </para>
/// <para>
/// 规则按最右侧复合选择器分桶（<see cref="SelectorIndex{T}"/>），声明在加入样式表时解析一次并缓存。
/// 解析过程复用内部缓冲，实例不是线程安全的。
/// </para>
/// </summary>
public sealed partial class StyleEngine
{
    // 级联层级（数值越大优先级越高）。4 = 动画、8 = 过渡：动画引擎（AwAUI.Css.Animation.CssAnimator）把动画值叠加在
    // 胜出层级低于它们的属性上（见 CascadeLevelSink）
    const int LevelUserAgent = 0, LevelPresentationalHint = 1, LevelAuthor = 2, LevelInline = 3, LevelAuthorImportant = 5, LevelInlineImportant = 6,
        LevelUserAgentImportant = 7, LevelDevTools = 9, LevelDevToolsImportant = 10;
    internal const int LevelAnimation = 4, LevelTransition = 8;
    static readonly FontSizeValue s_mediumFontSize = new(FontSizeValue.SizeKind.Absolute, 1.0, null);

    readonly List<CascadeStyleSheet> _sheets = new();
    readonly List<MediaGate> _gates = new();
    readonly LayerNode[] _layerRoots = new LayerNode[3];
    SelectorIndex<CompiledRule> _index = new();
    SelectorIndex<CompiledRule> _startingIndex = new();
    readonly Dictionary<string, List<KeyframesCandidate>> _keyframes = new(StringComparer.Ordinal);
    CustomPropertyRegistry _registry = CustomPropertyRegistry.Empty;
    HasInvalidationSet _hasInvalidation = HasInvalidationSet.Empty;
    bool _hasContainerRules;
    bool _dirty = true;
    int _mediaGeneration;
    int _inputGeneration;

    /// <summary>
    /// 全局样式输入的代号：样式表增删替换、<see cref="EnvironmentChanged"/> 等会让所有元素的计算样式可能变化，
    /// 每次这样的变化加一。宿主可据此跳过没有输入变化时的全量重算（见 RenderPipeline.InvalidateAll）。
    /// </summary>
    public int InputGeneration => _inputGeneration;

    void MarkGlobalDirty()
    {
        _utilityEdit = null; // 尚未编译又发生增删时，原槽位不再有效
        _dirty = true;
        _inputGeneration++;
    }

    // :has() 的结果缓存：批次内共享，批次外每次解析前清空
    readonly HasMatchCache _hasCache = new();
    // 祖先布隆过滤器：批次内按 LCA 增量维护，批次外按次构建并在解析末尾清空（不持有元素引用）
    readonly AncestorBloomFilter _ancestorBloom = new();
    int _batchDepth;

    /// <summary>测试用：关闭祖先布隆过滤器（对照）。</summary>
    internal bool AncestorBloomEnabled { get; set; } = true;

    /// <summary>祖先布隆过滤器检验次数（测试与诊断）。</summary>
    internal long BloomChecks => _ancestorBloom.BloomChecks;

    /// <summary>祖先布隆过滤器快速拒绝次数（测试与诊断）。</summary>
    internal long BloomRejections => _ancestorBloom.BloomRejections;

    /// <summary>重置祖先布隆过滤器诊断计数。</summary>
    internal void ResetBloomStats() => _ancestorBloom.ResetStats();
    // 容器查询：一次解析内按门控缓存结果
    readonly Dictionary<ContainerGate, bool> _containerResults = new();
    readonly EngineContainerSource _containerSource;
    bool _usedContainer;

    // 每次解析复用的缓冲
    readonly List<SelectorIndex<CompiledRule>.Entry> _entries = new();
    // 命中的声明块：_blockBuf[0.._blockCount) 按加入顺序存放，_blockOrder[0.._blockCount) 是按优先级从高到低排列的下标
    Block[] _blockBuf = new Block[32];
    BlockRecord[] _blockRecords = Array.Empty<BlockRecord>();
    int[] _blockOrder = new int[32];
    ulong[] _blockKeys = new ulong[32];
    int _blockCount;
    bool _recordingBlocks;
    /// <summary>有块的排序键不能打包成 64 位（作用域近似度、超出范围的层号 / 特异性 / 出现顺序）：改用逐字段比较。</summary>
    bool _blocksNeedCompare;
    /// <summary>每次收集加一：规则上的戳与它相同表示本次已为该规则建过块（同一规则的多个选择器命中时合并）。</summary>
    long _matchStamp;
    readonly Slot[] _slots = new Slot[CssProperties.LonghandCount];
    readonly List<int> _touched = new();
    readonly Dictionary<string, Slot> _customSlots = new(StringComparer.Ordinal);
    readonly StyleComputer _computer;
    readonly VariableResolver _vars = new();
    readonly StyleBuilder _builder = new();
    readonly List<PropertyValue> _pendingValues = new();
    readonly HashSet<MatchedRule> _recordedRules = new(); // MatchedRule 按引用比较
    PendingSubstitutionValue? _pendingKey;
    int _explicitBorderWidths;
    bool _inheritsNonInherited;
    bool _pendingValid;

    public StyleEngine(CssEnvironment? environment = null)
    {
        Environment = environment ?? new CssEnvironment();
        _computer = new StyleComputer(Environment);
        _containerSource = new EngineContainerSource();
    }

    /// <summary>由 <c>@property</c> 注册的自定义属性（编译后有效）。</summary>
    public CustomPropertyRegistry Registry
    {
        get
        {
            EnsureCompiled();
            return _registry;
        }
    }

    /// <summary><c>:has()</c> 的失效特征（编译后有效），供宿主决定元素变化时哪些祖先 / 兄弟需要重算样式。</summary>
    public HasInvalidationSet HasInvalidation
    {
        get
        {
            EnsureCompiled();
            return _hasInvalidation;
        }
    }

    /// <summary>
    /// 计数器样式（CSS Counter Styles 3）：预定义样式加上各样式表中的 <c>@counter-style</c>（同名按来源、层与出现顺序取最后一条，
    /// <c>@media</c> 中的规则按当前环境）。没有 <c>@counter-style</c> 时为 <see cref="CssCounterStyleRegistry.Predefined"/>；
    /// 样式表变化后是新的实例（宿主可按引用判断计数器文字是否需要重新生成）。
    /// </summary>
    public CssCounterStyleRegistry CounterStyles
    {
        get
        {
            EnsureCompiled();
            return _counterStyles;
        }
    }

    CssCounterStyleRegistry _counterStyles = CssCounterStyleRegistry.Predefined;
    CounterStyleRules? _counterStyleRules;

    /// <summary>样式表中是否有 <c>@container</c> 规则（宿主据此决定布局后是否需要第二遍样式计算）。</summary>
    public bool HasContainerQueries
    {
        get
        {
            EnsureCompiled();
            return _hasContainerRules;
        }
    }

    /// <summary>
    /// 开始一次样式重算批次：批次内 <c>:has()</c> 的结果按 (选择器, 元素) 缓存，宿主保证批次期间元素树与状态不变。
    /// 可嵌套；返回的对象 Dispose 时结束批次（最外层结束时清空缓存）。不调用时每次 <see cref="Resolve(StyleElement, ComputedStyle?)"/> 各自缓存，
    /// 结果同样正确，只是 <c>:has()</c> 可能被重复求值。
    /// </summary>
    public IDisposable BeginRecalcBatch()
    {
        if (_batchDepth++ == 0)
        {
            _inlineSamples = 0;
            _replays?.Clear();
            _hasCache.BatchActive = true;
            _hasCache.Clear();
            ClearScopeRoots();
            _ancestorBloom.Reset();
            ResetStyleSharing();
        }
        return new BatchScope(this);
    }

    sealed class BatchScope : IDisposable
    {
        StyleEngine? _engine;

        public BatchScope(StyleEngine engine) => _engine = engine;

        public void Dispose()
        {
            var e = _engine;
            if (e is null) return;
            _engine = null;
            if (--e._batchDepth == 0)
            {
                e._hasCache.BatchActive = false;
                e._hasCache.Clear();
                e.ClearScopeRoots();
                e._ancestorBloom.Reset();
                e._replays?.Clear();
                e.ResetStyleSharing();
            }
        }
    }

    /// <summary>媒体查询、视口单位与 env() 所用的环境。修改后调用 <see cref="EnvironmentChanged"/>。</summary>
    public CssEnvironment Environment { get; }

    /// <summary>已注册的样式表，按级联中的出现顺序。</summary>
    public IReadOnlyList<CascadeStyleSheet> StyleSheets => _sheets;

    /// <summary>
    /// 追加一个样式表。同一来源内，后加入的样式表中的规则出现顺序更晚。值层诊断见返回对象的 <see cref="CascadeStyleSheet.Diagnostics"/>。
    /// </summary>
    public CascadeStyleSheet AddStyleSheet(StyleSheet sheet, CascadeOrigin origin = CascadeOrigin.Author)
    {
        if (sheet is null) throw new ArgumentNullException(nameof(sheet));
        var cs = new CascadeStyleSheet(sheet, origin);
        _sheets.Add(cs);
        ParseDeclarations(cs);
        MarkGlobalDirty();
        return cs;
    }

    /// <summary>移除样式表（DevTools 编辑、热重载时先移除旧表再加入新表）。</summary>
    public bool RemoveStyleSheet(CascadeStyleSheet sheet)
    {
        if (!_sheets.Remove(sheet)) return false;
        MarkGlobalDirty();
        return true;
    }

    /// <summary>
    /// 原位替换一个样式表（DevTools 编辑、热重载）：新样式表沿用旧样式表的来源与在级联中的位置（出现顺序不变）。
    /// <paramref name="sheet"/> 未注册时返回 null。
    /// </summary>
    public CascadeStyleSheet? ReplaceStyleSheet(CascadeStyleSheet sheet, StyleSheet replacement)
        => ReplaceStyleSheet(sheet, replacement, out _);

    internal CascadeStyleSheet? ReplaceStyleSheet(CascadeStyleSheet sheet, StyleSheet replacement, out bool sameFeatures)
    {
        sameFeatures = false;
        if (sheet is null) throw new ArgumentNullException(nameof(sheet));
        if (replacement is null) throw new ArgumentNullException(nameof(replacement));
        int i = _sheets.IndexOf(sheet);
        if (i < 0) return null;
        var cs = new CascadeStyleSheet(replacement, sheet.Origin);
        ParseDeclarations(cs);
        if (!TryRebindDeclarations(sheet, cs, out sameFeatures))
        {
            var edit = PlanUtilityEdit(sheet, cs);
            MarkGlobalDirty();
            _utilityEdit = edit;
        }
        _sheets[i] = cs;
        return cs;
    }

    /// <summary>
    /// 通知环境（视口、媒体特性、安全区）已变化：重新求值全部 @media 条件。
    /// 返回是否有 @media 条件的结果改变（改变时调用方应重算全部样式）；
    /// 视口单位与 env() 的依赖见 <see cref="ComputedStyle.Flags"/>。
    /// </summary>
    public bool EnvironmentChanged()
    {
        // 尚未编译（新加入/移除了样式表，或上次环境变化改变了层的排序）：编译本身就按当前环境求值，
        // 无从与旧结果比较，保守地报告「已变化」
        // 视口单位与 env() 可能影响任意元素：无论 @media 结果是否变化都记一次输入变化
        _inputGeneration++;
        if (_dirty)
        {
            EnsureCompiled();
            return true;
        }
        _mediaGeneration++;
        bool changed = false;
        foreach (var g in _gates)
        {
            bool old = g.Value;
            if (g.Evaluate(_mediaGeneration, Environment.Media) != old)
            {
                changed = true;
                // 条件中含 @layer：层的排序随条件变化，下次解析前重新编译
                if (g.AffectsLayerOrder) _dirty = true;
            }
        }
        return changed;
    }

    // ================= 编译 =================

    readonly List<CompiledRule> _compiledRules = new();
    internal int IndexBuilds { get; private set; }

    bool TryRebindDeclarations(CascadeStyleSheet previous, CascadeStyleSheet next, out bool sameFeatures)
    {
        sameFeatures = false;
        var a = previous.Sheet;
        var b = next.Sheet;
        int count = a.Rules.Count;
        int start = previous.CompiledStart;
        if (_dirty || _batchDepth != 0 || a.SourceName != b.SourceName || count != b.Rules.Count
            || count > _compiledRules.Count - start || a.Diagnostics.Count != 0 || b.Diagnostics.Count != 0
            || previous.Diagnostics.Count != 0 || next.Diagnostics.Count != 0) return false;

        // 先校验整张表，禁止半途修改正在使用的索引。只接受一条源规则对应一条索引规则的普通表。
        bool stable = true;
        for (int i = 0; i < count; i++)
        {
            var compiled = _compiledRules[start + i];
            if (a.Rules[i] is not CssStyleRule { ChildRules.Count: 0 } oldRule
                || b.Rules[i] is not CssStyleRule { ChildRules.Count: 0 } newRule
                || !ReferenceEquals(compiled.Sheet, previous) || !ReferenceEquals(compiled.Source, oldRule)
                || oldRule.SelectorText != newRule.SelectorText
                || !next.TryGetBlock(newRule, out var block) || block.IsEmpty) return false;
            if (stable && !ReferenceEquals(oldRule, newRule))
                stable = !HasInvalidationInputs(oldRule) && !HasInvalidationInputs(newRule);
        }

        next.CompiledStart = start;
        for (int i = 0; i < count; i++) _compiledRules[start + i].Rebind(next, b.Rules[i]);
        sameFeatures = stable;
        _inputGeneration++;
        _compileGeneration++; // 保持动画和 var() 替换缓存的编译代号契约
        _vars.ResetMapCache();
        return true;
    }

    // 与 UI 的样式失效特征保持一致：content 可能生成伪元素，attr() 会登记反射属性名。
    static bool HasInvalidationInputs(CssStyleRule rule)
    {
        var declarations = rule.Declarations;
        for (int i = 0; i < declarations.Count; i++)
        {
            var d = declarations[i];
            if (d.Name == "content" || d.ValueText.IndexOf("attr(", StringComparison.OrdinalIgnoreCase) >= 0
                || d.ValueText.IndexOf('\\') >= 0) return true;
        }
        return false;
    }

    void ParseDeclarations(CascadeStyleSheet cs)
    {
        if (cs.Parsed) return;
        cs.Parsed = true;
        if (cs.Sheet.DeclarationBlocksReady) return;
        foreach (var rule in cs.Sheet.EnumerateRules())
        {
            if (rule is CssStyleRule s)
            {
                if (s.CachedBlock is not null) continue;
                var decls = s.Declarations;
                if (decls.Count == 0) continue;
                int before = cs._diagnostics.Count;
                var block = PropertyDeclarationBlock.ParseCore(decls, cs._diagnostics, releaseParsedTokens: true);
                if (cs._diagnostics.Count == before) s.CachedBlock = block;
                else cs.SetBlock(rule, block);
            }
            else if (rule is CssNestedDeclarationsRule n)
            {
                if (n.CachedBlock is not null) continue;
                var decls = n.Declarations;
                if (decls.Count == 0) continue;
                int before = cs._diagnostics.Count;
                var block = PropertyDeclarationBlock.ParseCore(decls, cs._diagnostics, releaseParsedTokens: true);
                if (cs._diagnostics.Count == before) n.CachedBlock = block;
                else cs.SetBlock(rule, block);
            }
        }
        if (cs._diagnostics.Count == 0) cs.Sheet.DeclarationBlocksReady = true;
    }

    void EnsureCompiled()
    {
        if (!_dirty) return;
        _dirty = false;
        _inlineVariants = null;
        if (_utilityEdit is { } edit)
        {
            for (int i = 0; i < edit.Removed; i++)
            {
                var old = _compiledRules[edit.First + i];
                _index.RemoveSimpleClass(old.Selectors[0], old);
            }
            _compiledRules.RemoveRange(edit.First, edit.Removed);
        }
        else
        {
            _compiledRules.Clear();
            IndexBuilds++;
            _index = new SelectorIndex<CompiledRule>();
            _startingIndex = new SelectorIndex<CompiledRule>();
            _scopedIndex = new SelectorIndex<CompiledRule>();
            _startingScopedIndex = new SelectorIndex<CompiledRule>();
        }
        ClearScopeRoots();
        _counterStyleRules = null;
        _gates.Clear();
        _keyframes.Clear();
        _compileGeneration++;
        _vars.ResetMapCache();   // 注册表可能变了：按父映射缓存的子映射与声明捷径作废
        _hasContainerRules = false;
        _hasCache.Clear();
        _ancestorBloom.Reset();
        for (int i = 0; i < _layerRoots.Length; i++) _layerRoots[i] = new LayerNode(null, null);
        // 编译时就要知道 @media 是否成立：不成立的条件中的 @layer 不参与层排序（CSS Cascade 5 §6.4.3）
        _mediaGeneration++;
        var registry = new CustomPropertyRegistry();
        var has = new HasInvalidationSet.Builder();
        int order = 0;
        foreach (var sheet in _sheets)
        {
            var root = _layerRoots[(int)sheet.Origin];
            sheet.CompiledStart = _utilityEdit?.Cursor ?? _compiledRules.Count;
            CompileRules(sheet.Sheet.Rules, sheet, root, null, null, null, starting: false, registry, has, ref order);
        }
        foreach (var root in _layerRoots) root.AssignRanks();
        _index.Freeze();
        _startingIndex.Freeze();
        _scopedIndex.Freeze();
        _startingScopedIndex.Freeze();
        _counterStyles = _counterStyleRules is null ? CssCounterStyleRegistry.Predefined : CssCounterStyleRegistry.WithRules(_counterStyleRules);
        registry.Seal();
        _registry = registry;
        if (_utilityEdit == null) _hasInvalidation = has.Build();
        _utilityEdit = null;
    }

    void CompileRules(IReadOnlyList<CssRule> rules, CascadeStyleSheet sheet, LayerNode layer, MediaGate? media, ContainerGate? container, ScopeGate? scope,
        bool starting, CustomPropertyRegistry registry, HasInvalidationSet.Builder has, ref int order)
    {
        for (int i = 0; i < rules.Count; i++)
        {
            switch (rules[i])
            {
                case CssStyleRule s:
                    AddRule(s, s.Selectors, sheet, layer, media, container, scope, starting, has, ref order);
                    if (s.ChildRules.Count > 0) CompileRules(s.ChildRules, sheet, layer, media, container, scope, starting, registry, has, ref order);
                    break;
                case CssNestedDeclarationsRule n:
                    AddRule(n, n.Selectors, sheet, layer, media, container, scope, starting, has, ref order);
                    break;
                case CssMediaRule m:
                {
                    var gate = new MediaGate(m.Media, media);
                    // 编译时按父子顺序初始化，之后 EnvironmentChanged 会按相同顺序更新所有条件。
                    // 首次切换环境时，尚未命中过的规则也需要正确的旧值。
                    gate.Evaluate(_mediaGeneration, Environment.Media);
                    _gates.Add(gate);
                    CompileRules(m.Rules, sheet, layer, gate, container, scope, starting, registry, has, ref order);
                    break;
                }
                case CssSupportsRule sup:
                    // 条件在解析时已按本引擎的支持情况求值，运行期不变
                    if (sup.Matches) CompileRules(sup.Rules, sheet, layer, media, container, scope, starting, registry, has, ref order);
                    break;
                case CssContainerRule cr:
                    _hasContainerRules = true;
                    CompileRules(cr.Rules, sheet, layer, media, new ContainerGate(cr, container), scope, starting, registry, has, ref order);
                    break;
                case CssStartingStyleRule ss:
                    CompileRules(ss.Rules, sheet, layer, media, container, scope, starting: true, registry, has, ref order);
                    break;
                case CssScopeRule sc:
                    if (sc.Start is { } start) has.Add(start);
                    if (sc.End is { } end) has.Add(end);
                    CompileRules(sc.Rules, sheet, layer, media, container, new ScopeGate(sc, scope), starting, registry, has, ref order);
                    break;
                case CssCounterStyleRule csr when csr.Style is { } counterStyle:
                    (_counterStyleRules ??= new CounterStyleRules(g => g.Evaluate(_mediaGeneration, Environment.Media), () => _mediaGeneration))
                        .Add(new CounterStyleRules.Candidate(counterStyle, sheet.Origin, layer, media, order++));
                    break;
                case CssKeyframesRule kf:
                {
                    if (!_keyframes.TryGetValue(kf.Name, out var list)) _keyframes[kf.Name] = list = new List<KeyframesCandidate>(1);
                    list.Add(new KeyframesCandidate(kf, sheet, layer, media, order++));
                    break;
                }
                case CssPropertyRule pr:
                    registry.Register(new RegisteredCustomProperty(pr.Name, pr.Syntax, pr.Inherits,
                        pr.InitialValue is null ? null : new CustomPropertyValue(pr.InitialValue, hasReferences: false)));
                    break;
                case CssLayerBlockRule l:
                {
                    // 条件不成立时层不被声明：其中的规则挂在不参与排序的游离节点上（反正不会命中），
                    // 条件变化时 EnvironmentChanged 会触发重新编译
                    bool active = IsActive(media);
                    var node = !active ? layer.CreateDetached(l.Name)
                        : l.Name is null ? layer.CreateAnonymous() : layer.GetOrCreate(l.Name);
                    CompileRules(l.Rules, sheet, node, media, container, scope, starting, registry, has, ref order);
                    break;
                }
                case CssLayerStatementRule ls:
                    if (IsActive(media)) foreach (var name in ls.Names) layer.GetOrCreate(name);
                    break;
                case CssImportRule imp when imp.HasLayer && imp.SupportsMatches:
                    // 导入的样式表由上层加载；这里只按规范在此处登记层的顺序
                    if (!IsActive(media)) break;
                    if (imp.LayerName is null) layer.CreateAnonymous();
                    else layer.GetOrCreate(imp.LayerName);
                    break;
            }
        }
    }

    /// <summary>当前 @media 条件是否成立；同时标记该条件链影响层排序。</summary>
    bool IsActive(MediaGate? media)
    {
        if (media is null) return true;
        for (var g = media; g is not null; g = g.Parent) g.AffectsLayerOrder = true;
        return media.Evaluate(_mediaGeneration, Environment.Media);
    }

    void AddRule(CssRule rule, SelectorList selectors, CascadeStyleSheet sheet, LayerNode layer, MediaGate? media, ContainerGate? container,
        ScopeGate? scope, bool starting, HasInvalidationSet.Builder has, ref int order)
    {
        if (!sheet.TryGetBlock(rule, out var block) || block.IsEmpty)
        {
            // 只有无效声明、仅含被 DevTools 注释掉的声明，或来自 DevTools 样式表的空规则不参与级联，
            // 但 DevTools 仍需要看到它们以便保留未勾选声明并重新启用：保留空块规则
            bool keepForDevTools = (block is not null && block.RejectedDeclarations.Count > 0)
                || sheet.Origin == CascadeOrigin.DevTools
                || HasCommentedDeclaration(sheet.Sheet.Text, rule);
            if (!keepForDevTools) return;
            block ??= PropertyDeclarationBlock.Empty;
        }
        if (_utilityEdit is { } edit)
        {
            int slot = edit.Cursor++;
            if (slot >= edit.First && slot < edit.End)
            {
                var added = new CompiledRule(rule, selectors, block, sheet, layer, null) { Order = order++ };
                _compiledRules.Insert(slot, added);
                _index.AddSimpleClass(selectors[0], added);
            }
            else
            {
                _compiledRules[slot].RebindContext(sheet, rule, block, layer, media, container, scope, order++);
            }
            return;
        }
        var compiled = new CompiledRule(rule, selectors, block, sheet, layer, media) { Order = order++, Container = container, Scope = scope };
        _compiledRules.Add(compiled);
        // 作用域中的规则单独索引：匹配时还要求作用域根（见 StyleEngine.Scope）
        var index = scope is null ? (starting ? _startingIndex : _index) : (starting ? _startingScopedIndex : _scopedIndex);
        // 索引项已标明是否含 :has()，普通规则无需再扫描一遍选择器列表。
        bool containsHas = false;
        for (int i = 0; i < selectors.Count; i++)
            containsHas |= index.Add(selectors[i], compiled).ContainsHas;
        if (containsHas) has.Add(selectors);
    }

    /// <summary>
    /// 规则自身的声明块区间（花括号之内、第一条嵌套规则之前）是否包含形如 <c>/* name: value */</c> 的注释声明。
    /// 仅在规则有 0 条有效声明时调用，避免给普通空规则或纯嵌套容器增加索引项。
    /// </summary>
    static bool HasCommentedDeclaration(string text, CssRule rule)
    {
        if (text.Length == 0) return false;
        int start, end;
        if (rule is CssStyleRule style)
        {
            int from = style.PreludeRange.End.Offset;
            if (from < 0) from = 0;
            if (from >= text.Length) return false;
            int open = text.IndexOf('{', from);
            if (open < 0) return false;
            start = open + 1;
            end = Math.Min(style.Range.End.Offset, text.Length);
            if (end > start && text[end - 1] == '}') end--;
            if (style.ChildRules.Count > 0)
                end = Math.Min(end, Math.Max(start, style.ChildRules[0].Range.Start.Offset));
        }
        else if (rule is CssNestedDeclarationsRule)
        {
            start = Math.Clamp(rule.Range.Start.Offset, 0, text.Length);
            end = Math.Clamp(rule.Range.End.Offset, start, text.Length);
        }
        else
        {
            return false;
        }
        if (end - start < 5) return false;
        var span = text.AsSpan(start, end - start);
        int i = 0;
        while (i < span.Length - 1)
        {
            int openComment = span.Slice(i).IndexOf("/*".AsSpan());
            if (openComment < 0) return false;
            int bodyStart = i + openComment + 2;
            int closeComment = span.Slice(bodyStart).IndexOf("*/".AsSpan());
            int bodyEnd = closeComment < 0 ? span.Length : bodyStart + closeComment;
            if (span.Slice(bodyStart, bodyEnd - bodyStart).IndexOf(':') > 0) return true;
            if (closeComment < 0) return false;
            i = bodyEnd + 2;
        }
        return false;
    }

    // ================= 解析 =================

    /// <summary>
    /// 一次解析中命中的声明块（级联的排序单位）。存放在可复用的缓冲 <see cref="_blockBuf"/> 里，位置固定：
    /// 排序只移动下标（<see cref="_blockOrder"/>），不搬动带引用的结构体。只在 DevTools 记录模式下用到的字段在平行的 <see cref="BlockRecord"/> 里。
    /// </summary>
    struct Block
    {
        public ParsedDeclaration[] Declarations;
        public LayerNode? Layer;
        public int LayerKey;
        public Specificity Specificity;
        /// <summary>作用域近似度（到 @scope 根的代数，越小越优先）；不在作用域中的为 int.MaxValue。</summary>
        public int Proximity;
        public int Order;
        public byte Level;
        public byte OriginRank;
    }

    /// <summary>记录模式（DevTools）下与 <see cref="Block"/> 平行的附加信息。</summary>
    struct BlockRecord
    {
        public RejectedDeclaration[] Rejected;
        public ComplexSelector? Selector;
        public MatchedRule? Record;
    }

    static class BlockComparer
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int CompareDesc(in Block a, in Block b)
        {
            if (a.Level != b.Level) return b.Level.CompareTo(a.Level);
            if (a.LayerKey != b.LayerKey) return b.LayerKey.CompareTo(a.LayerKey);
            int s = b.Specificity.CompareTo(a.Specificity);
            if (s != 0) return s;
            // 作用域近似度（CSS Cascade 6）：特异性之后、出现顺序之前，越近越优先
            if (a.Proximity != b.Proximity) return a.Proximity.CompareTo(b.Proximity);
            return b.Order.CompareTo(a.Order);
        }
    }

    readonly struct MediaFilter(bool checkMedia) : IEntryFilter<CompiledRule>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Accept(CompiledRule rule) => rule.Media is null || !checkMedia || rule.Media.Value;
    }

    enum SlotState : byte { Free, Decided, RevertingOrigin, RevertingLayer }

    struct Slot
    {
        public CssValue? Value;
        public SlotState State;
        /// <summary>胜出声明的级联层级（State 为 Decided 时有效）。</summary>
        public byte Level;
        public byte RevertOrigin;
        public int RevertLevel;
        public LayerNode? RevertLayer;
        public DeclarationMatch? Record;
    }

    /// <summary>解析元素的计算样式。<paramref name="parentStyle"/> 为 null 表示根元素。</summary>
    public ComputedStyle Resolve(StyleElement element, ComputedStyle? parentStyle)
        => Resolve(element, parentStyle, PseudoElementKind.None, null);

    /// <summary>解析元素并收集 DevTools 匹配记录。</summary>
    public ComputedStyle Resolve(StyleElement element, ComputedStyle? parentStyle, StyleMatchRecord record)
        => Resolve(element, parentStyle, PseudoElementKind.None, record);

    /// <summary>
    /// 解析元素或其伪元素（<c>::before</c> / <c>::after</c> 等）的计算样式。解析伪元素时 <paramref name="parentStyle"/>
    /// 应为原始元素的计算样式，内联样式不参与。<paramref name="record"/> 非空时收集匹配记录（较慢）。
    /// </summary>
    public ComputedStyle Resolve(StyleElement element, ComputedStyle? parentStyle, PseudoElementKind pseudoElement, StyleMatchRecord? record)
        => ResolveCore(element, parentStyle, pseudoElement, record, startingStyle: false, null, null);

    /// <summary>
    /// 计算元素的起始样式（CSS Transitions 2 §3）：与 <see cref="Resolve(StyleElement, ComputedStyle?, PseudoElementKind, StyleMatchRecord?)"/>
    /// 相同，但 <c>@starting-style</c> 中的规则也按其原有的级联位置参与。用于元素首次得到样式、或从 <c>display: none</c> 变为显示时
    /// 作为过渡的起点（由动画引擎调用；<paramref name="parentStyle"/> 应为父元素的起始样式或计算样式）。
    /// </summary>
    public ComputedStyle ResolveStartingStyle(StyleElement element, ComputedStyle? parentStyle, PseudoElementKind pseudoElement = PseudoElementKind.None)
        => ResolveCore(element, parentStyle, pseudoElement, null, startingStyle: true, null, null);

    /// <summary>是否有 <c>@starting-style</c> 规则可能匹配该元素（没有时起始样式等于计算样式）。</summary>
    public bool HasStartingStyle(StyleElement element, PseudoElementKind pseudoElement = PseudoElementKind.None)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        EnsureCompiled();
        if (_startingIndex.Count == 0 && _startingScopedIndex.Count == 0) return false;
        // 在级联缓冲的末尾临时追加，已有的匹配项不参与本次判断。
        int start = _entries.Count;
        AncestorBloomFilter? bloom = null;
        bool resetBloom = false;
        if (AncestorBloomEnabled && _startingIndex.HasAncestorHashes)
        {
            bloom = _ancestorBloom;
            if (_batchDepth > 0) bloom.SyncToParentOf(element);
            else { bloom.BuildFromAncestors(element); resetBloom = true; }
        }
        try
        {
            // 这里只判断是否可能匹配，不排序，也不提前排除媒体条件。默认过滤器接受所有规则，
            // 与实际级联共用同一份泛型匹配代码，避免 NativeAOT 为起始样式再生成一份。
            var allMedia = default(MediaFilter);
            _startingIndex.CollectMatchesUnordered(element, _entries, pseudoElement, _batchDepth > 0 ? _hasCache : null,
                bloom, ref allMedia, out _);
            // 作用域中的 @starting-style 规则只按索引保守判断。
            if (_entries.Count == start && _startingScopedIndex.Count > 0)
                _startingScopedIndex.CollectCandidates(element, _entries, pseudoElement);
            return _entries.Count > start;
        }
        finally
        {
            if (_entries.Count > start) _entries.RemoveRange(start, _entries.Count - start);
            if (resetBloom) _ancestorBloom.Reset();
        }
    }

    internal bool TryApplySimpleInlineFast(ComputedStyle baseStyle, string inlineText, out ComputedStyle result)
    {
        // 大批同构元素（进度条等）重复使用离散尺寸。按基础样式身份和完整声明核验，
        // 冲突直接替换；小批次不分配表，避免普通页面为动态面板承担常驻成本。
        if (inlineText.Length > 64 || _batchDepth == 0 || (_inlineVariants is null && ++_inlineSamples < 128))
            return CssInlineStyle.TryApplySimpleFast(baseStyle, inlineText, _inlineDeltaBuilder, out result);

        var cache = _inlineVariants ??= new InlineVariant[4096];
        int hash = inlineText.GetHashCode() ^ RuntimeHelpers.GetHashCode(baseStyle);
        int first = hash & (cache.Length - 1);
        int index = first;
        // 有界双散列：高频离散值不因单槽冲突反复构造同一分组。步长为奇数。
        for (int i = 0; ; i++)
        {
            ref var hit = ref cache[index];
            if (hit.Base is null) break;
            if (ReferenceEquals(hit.Base, baseStyle) && hit.Text == inlineText)
            {
                result = hit.Result!;
                return true;
            }
            if (i == 7) { index = first; break; }
            index = (index + ((hash >> 16) | 1)) & (cache.Length - 1);
        }
        if (!CssInlineStyle.TryApplySimpleFast(baseStyle, inlineText, _inlineDeltaBuilder, out result)) return false;
        cache[index] = new InlineVariant { Base = baseStyle, Text = inlineText, Result = result };
        return true;
    }

    struct InlineVariant
    {
        public ComputedStyle? Base, Result;
        public string? Text;
    }

    InlineVariant[]? _inlineVariants;
    int _inlineSamples;

    readonly StyleBuilder _inlineDeltaBuilder = new();

    /// <summary>
    /// 忽略元素内联样式解析基础计算样式（供高频动态内联样式的增量直用快路径缓存）。
    /// 仅当不含高于内联层级的 <c>!important</c> 规则、无容器查询/元素属性依赖/变量计划且非动画采样时返回有效结果，否则返回 null 回退完整级联。
    /// </summary>
    internal ComputedStyle? ResolveBaseWithoutInline(StyleElement element, ComputedStyle? parentStyle)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        EnsureCompiled();
        bool isRoot = parentStyle is null;
        var parent = parentStyle ?? ComputedStyle.Initial;
        try
        {
            CollectBlocks(element, parentStyle, PseudoElementKind.None, record: null, startingStyle: false, skipInline: true);
            if (_usedContainer || (_blockCount > 0 && _blockBuf[_blockOrder[0]].Level > LevelInline))
                return null;
            _previous = null;
            sbyte dirHint = -1;
            int slot = MatchedCacheSlot(element, parent, isRoot, out dirHint);
            if (slot >= 0 && MatchedCacheLookup(slot, parent, isRoot, (byte)dirHint) is { } cached)
            {
                if (_lastHit is { Plan: not null }
                    || cached.IsAnimatedSample
                    || (cached.Flags & (ComputedStyleFlags.DependsOnContainer | ComputedStyleFlags.DependsOnHas)) != 0)
                    return null;
                if (isRoot) SetRootFont(cached.FontFamily, cached.FontWeight, cached.FontStyle);
                return cached;
            }
            RunCascade(null, parent, element, PseudoElementKind.None);
            _early = null;
            var result = Compute(element, PseudoElementKind.None, parent, isRoot, null, dirHint);
            var plan = TrackVariablePlans ? CaptureVariablePlan(result, parent, isRoot) : null;
            if (slot >= 0) MatchedCacheStore(slot, parent, isRoot, (byte)dirHint, result);
            if (plan is not null || _computer.UsedElement || result.IsAnimatedSample
                || (result.Flags & (ComputedStyleFlags.DependsOnContainer | ComputedStyleFlags.DependsOnHas)) != 0)
                return null;
            return result;
        }
        finally
        {
            _previous = null;
            _containerSource.End();
            if (_batchDepth == 0) _ancestorBloom.Reset();
            ResetSlots();
        }
    }

    /// <summary>
    /// 动画引擎用：解析基础样式（不含动画），并在 <paramref name="levels"/> 中报告胜出声明层级高于动画 / 过渡槽的属性；
    /// <paramref name="early"/> 非空时把其中的动画值（font-size、line-height、自定义属性）在级联中替换，使依赖它们的值（em、lh、var()）随之变化。
    /// </summary>
    internal ComputedStyle ResolveForAnimation(StyleElement element, ComputedStyle? parentStyle, PseudoElementKind pseudoElement, bool startingStyle,
        CascadeLevelSink? levels, EarlyAnimatedValues? early)
        => ResolveCore(element, parentStyle, pseudoElement, null, startingStyle, levels, early);

    ComputedStyle ResolveCore(StyleElement element, ComputedStyle? parentStyle, PseudoElementKind pseudoElement, StyleMatchRecord? record, bool startingStyle,
        CascadeLevelSink? levels, EarlyAnimatedValues? early)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        EnsureCompiled();
        record?.Clear();
        bool isRoot = parentStyle is null;
        var parent = parentStyle ?? ComputedStyle.Initial;

        // 批处理内预匹配样式共享（Blink / Servo Stylo）：同构兄弟与同构父节点下的堂兄弟直接跳过选择器匹配与级联
        int shareSlot = -1;
        int shareParentEquivId = 0;
        if (!isRoot && pseudoElement == PseudoElementKind.None && !startingStyle && record is null && early is null)
        {
            if (TryPreMatchShare(element, parent, levels, out shareSlot, out shareParentEquivId) is { } shared)
                return shared;
        }

        try
        {
            var inline = CollectBlocks(element, parentStyle, pseudoElement, record, startingStyle);
            // 与元素当前的样式对齐（见 Compute 的末尾）。按内容比较，所以动画的基础样式解析（levels / early）同样适用；
            // 伪元素（当前样式属于原始元素）、起始样式（过渡起点，单独的实例）与 DevTools 记录不参与
            _previous = pseudoElement == PseudoElementKind.None && !startingStyle && record is null ? element.CurrentStyle : null;
            // 匹配结果缓存（见 StyleEngine.MatchedCache）：普通解析才查（含根元素与 dir 提示，跳过过渡/动画中间帧）
            sbyte dirHint = -1;
            // 坐标变体的声明数组仅由单个元素持有，不作为长寿命匹配缓存的键。
            int slot = inline is not { IsOffsetVariant: true } && pseudoElement == PseudoElementKind.None && !startingStyle && record is null && early is null
                ? MatchedCacheSlot(element, parent, isRoot, out dirHint) : -1;
            if (slot >= 0 && MatchedCacheLookup(slot, parent, isRoot, (byte)dirHint) is { } cached)
            {
                if (isRoot) SetRootFont(cached.FontFamily, cached.FontWeight, cached.FontStyle);
                var reused = MatchedCacheReuse(cached, parent, levels);
                if (shareSlot >= 0) StorePreMatchShare(shareSlot, shareParentEquivId, element, parent, reused, _lastHit?.AboveAnimation, _lastHit?.AboveTransition);
                return reused;
            }
            RunCascade(record, parent, element, pseudoElement);
            if (levels is not null) ReportLevels(levels);
            _early = early;
            var result = Compute(element, pseudoElement, parent, isRoot, record, dirHint);
            if (TrackVariablePlans && pseudoElement == PseudoElementKind.None && !startingStyle && record is null && early is null)
                LastVariablePlan = CaptureVariablePlan(result, parent, isRoot);
            if (slot >= 0)
            {
                MatchedCacheStore(slot, parent, isRoot, (byte)dirHint, result);
                if (shareSlot >= 0 && _lastStoredEntry is { } stored)
                    StorePreMatchShare(shareSlot, shareParentEquivId, element, parent, result, stored.AboveAnimation, stored.AboveTransition);
            }
            return result;
        }
        finally
        {
            _previous = null;
            _containerSource.End();
            if (_batchDepth == 0) _ancestorBloom.Reset();
            // 即使元素适配器抛出异常，也不能把半途的状态留给下一次解析
            ResetSlots();
        }
    }

    bool _evaluatedHas;
    bool _blocksHaveLogicalInline;

    CssInlineStyle? CollectBlocks(StyleElement element, ComputedStyle? parentStyle, PseudoElementKind pseudo, StyleMatchRecord? record, bool startingStyle, bool skipInline = false)
    {
        MatchPasses++;
        _entries.Clear();
        _blockCount = 0;
        _blocksNeedCompare = false;
        _recordingBlocks = record is not null;
        _blocksHaveLogicalInline = false;
        if (_containerResults.Count > 0) _containerResults.Clear();
        _usedContainer = false;
        if (_batchDepth == 0)
        {
            _hasCache.Clear();
            ClearScopeRoots();
        }
        else _hasCache.ResetBudget();
        AncestorBloomFilter? bloom = null;
        if (AncestorBloomEnabled && (_index.HasAncestorHashes || _scopedIndex.HasAncestorHashes
            || (startingStyle && (_startingIndex.HasAncestorHashes || _startingScopedIndex.HasAncestorHashes))))
        {
            bloom = _ancestorBloom;
            if (_batchDepth > 0) bloom.SyncToParentOf(element);
            else bloom.BuildFromAncestors(element);
        }
        var mediaFilter = new MediaFilter(checkMedia: true);
        bool recording = record is not null;
        _index.CollectMatchesUnordered(element, _entries, pseudo, _hasCache, bloom, ref mediaFilter, out _evaluatedHas);
        if (startingStyle && _startingIndex.Count > 0)
        {
            _startingIndex.CollectMatchesUnordered(element, _entries, pseudo, _hasCache, bloom, ref mediaFilter, out bool h2);
            _evaluatedHas |= h2;
        }
        // 局部插入后物理桶顺序不代表 CSS 顺序。DevTools 按本轮规则顺序排列，
        // 同一规则的多个选择器仍按其原始顺序打破平局。普通匹配最终按级联键排序。
        if (recording && _entries.Count > 1)
            _entries.Sort(static (a, b) => a.Value.Order != b.Value.Order ? a.Value.Order.CompareTo(b.Value.Order) : a.Order.CompareTo(b.Order));
        long stamp = ++_matchStamp;
        var entries = CollectionsMarshal.AsSpan(_entries);
        for (int ei = 0; ei < entries.Length; ei++)
        {
            var e = entries[ei];
            var rule = e.Value;
            if (rule.Container is { } cg && !EvaluateContainer(cg, element, pseudo, parentStyle)) continue;
            if (rule.MatchStamp == stamp)
            {
                // 同一规则的多个选择器都命中：取特异性最高的那个
                MergeRuleSpecificity(rule, e.Specificity, e.Selector);
                continue;
            }
            rule.MatchStamp = stamp;
            rule.MatchBlock = _blockCount;
            AddRuleBlocks(rule, e.Specificity, e.Selector, recording, int.MaxValue);
        }
        // @scope 中的规则（没有时不进入）
        if (_scopedIndex.Count > 0 || (startingStyle && _startingScopedIndex.Count > 0)) CollectScopedBlocks(element, parentStyle, pseudo, record, startingStyle, bloom);

        // 表现提示：作者来源、特异性 0、出现在所有作者规则之前；其中的 !important 被忽略
        if (pseudo == PseudoElementKind.None && element.PresentationalHints is { } hints)
        {
            var block = hints.Block;
            if (block.Normal.Length > 0)
            {
                MatchedRule? rec = record is null ? null
                    : new MatchedRule(null, "presentational hints", null, default, CascadeOrigin.Author, isInline: false, null, Array.Empty<MediaQueryList>(), null, -1);
                AddBlock(block.Normal, Array.Empty<RejectedDeclaration>(), LevelPresentationalHint, 0, default, int.MaxValue, -1, null, (byte)CascadeOrigin.Author, null, rec, block.NormalHasLogicalInline);
            }
        }

        var inline = !skipInline && pseudo == PseudoElementKind.None ? element.InlineStyle : null;
        if (inline is not null)
        {
            var block = inline.Block;
            if (!block.IsEmpty || (record is not null && block.Rejected.Length > 0))
            {
                MatchedRule? rec = record is null ? null
                    : new MatchedRule(null, string.Empty, null, default, CascadeOrigin.Author, isInline: true, null, Array.Empty<MediaQueryList>(), null, int.MaxValue);
                AddBlock(block.Normal, block.Rejected, LevelInline, 0, default, int.MaxValue, int.MaxValue, null, 1, null, rec, block.NormalHasLogicalInline);
                if (block.Important.Length > 0)
                    AddBlock(block.Important, Array.Empty<RejectedDeclaration>(), LevelInlineImportant, 0, default, int.MaxValue, int.MaxValue, null, 1, null, rec, block.ImportantHasLogicalInline);
            }
        }

        SortBlocksDescending();

        if (record is not null)
        {
            // 以普通声明的优先级给规则排序（每条规则只出现一次）
            _recordedRules.Clear();
            for (int i = 0; i < _blockCount; i++)
            {
                var rec = _blockRecords[_blockOrder[i]].Record;
                if (rec is not null && _recordedRules.Add(rec)) record.Rules.Add(rec);
            }
        }
        return inline;
    }

    /// <summary>同一规则又有一个选择器命中：其块（普通与 !important）取更高的特异性；记录模式下匹配记录也随之更新。</summary>
    void MergeRuleSpecificity(CompiledRule rule, Specificity specificity, ComplexSelector selector)
    {
        MatchedRule? better = null;
        int end = rule.MatchBlock + rule.MatchBlockCount;
        for (int i = rule.MatchBlock; i < end; i++)
        {
            ref var b = ref _blockBuf[i];
            if (!(specificity > b.Specificity)) continue;
            b.Specificity = specificity;
            if (!_blocksNeedCompare) PackBlockKey(i);
            if (_recordingBlocks)
            {
                ref var info = ref _blockRecords[i];
                info.Selector = selector;
                // 匹配记录也要反映实际参与级联的选择器与特异性
                if (info.Record is not null) info.Record = better ??= CreateRecord(rule, specificity, selector);
            }
        }
    }

    // 排序键（越大优先级越高）：层级 4 位 | 层序 16 位（带偏移）| 特异性 6 + 8 + 6 位 | 出现顺序 24 位。
    const int KeyLayerBias = 1 << 15, KeyMaxIds = 63, KeyMaxClasses = 255, KeyMaxTypes = 63, KeyMaxOrder = (1 << 24) - 3;

    /// <summary>为块 <paramref name="i"/> 计算打包的排序键；任一字段超出可打包的范围时改为逐字段比较（<see cref="_blocksNeedCompare"/>）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void PackBlockKey(int i)
    {
        ref readonly var b = ref _blockBuf[i];
        int layer = b.LayerKey + KeyLayerBias;
        var spec = b.Specificity;
        // 内联样式的出现顺序是 int.MaxValue：它独占自己的层级，顺序位取最大值即可；表现提示为 -1
        uint order = b.Order == int.MaxValue ? (uint)KeyMaxOrder + 2 : (uint)(b.Order + 1);
        if (b.Proximity != int.MaxValue || (uint)layer > 0xFFFF || (uint)spec.Ids > KeyMaxIds || (uint)spec.Classes > KeyMaxClasses
            || (uint)spec.Types > KeyMaxTypes || order > (uint)KeyMaxOrder + 2)
        {
            _blocksNeedCompare = true;
            return;
        }
        _blockKeys[i] = ((ulong)b.Level << 60) | ((ulong)(uint)layer << 44) | ((ulong)(uint)spec.Ids << 38) | ((ulong)(uint)spec.Classes << 30)
            | ((ulong)(uint)spec.Types << 24) | order;
    }

    /// <summary>
    /// 求出按优先级从高到低的块顺序（<see cref="_blockOrder"/>）。块本身不移动：常见情况下只对 64 位键与下标做插入排序。
    /// </summary>
    void SortBlocksDescending()
    {
        int n = _blockCount;
        var order = _blockOrder;
        if (n <= 1)
        {
            if (n == 1) order[0] = 0;
            return;
        }
        BlockSorts++;
        if (_blocksNeedCompare)
        {
            for (int i = 0; i < n; i++) order[i] = i;
            var blocks = _blockBuf;
            if (n <= 32)
            {
                for (int i = 1; i < n; i++)
                {
                    int cur = order[i];
                    int j = i - 1;
                    while (j >= 0 && BlockComparer.CompareDesc(in blocks[order[j]], in blocks[cur]) > 0)
                    {
                        order[j + 1] = order[j];
                        j--;
                    }
                    order[j + 1] = cur;
                }
                return;
            }
            Array.Sort(order, 0, n, _blockOrderComparer ??= new BlockOrderComparer(this));
            return;
        }
        var keys = _blockKeys;
        if (n <= 48)
        {
            // 就地把键排成降序，下标随键移动
            order[0] = 0;
            for (int i = 1; i < n; i++)
            {
                ulong key = keys[i];
                int j = i - 1;
                while (j >= 0 && keys[j] < key)
                {
                    keys[j + 1] = keys[j];
                    order[j + 1] = order[j];
                    j--;
                }
                keys[j + 1] = key;
                order[j + 1] = i;
            }
            return;
        }
        for (int i = 0; i < n; i++) order[i] = i;
        Array.Sort(keys, order, 0, n);
        Array.Reverse(order, 0, n);
    }

    BlockOrderComparer? _blockOrderComparer;

    /// <summary>按块的逐字段优先级比较下标（键不能打包且块很多时使用）。</summary>
    sealed class BlockOrderComparer : IComparer<int>
    {
        readonly StyleEngine _engine;

        public BlockOrderComparer(StyleEngine engine) => _engine = engine;

        public int Compare(int a, int b)
        {
            int c = BlockComparer.CompareDesc(in _engine._blockBuf[a], in _engine._blockBuf[b]);
            return c != 0 ? c : a.CompareTo(b);
        }
    }

    void AddRuleBlocks(CompiledRule rule, Specificity specificity, ComplexSelector selector, bool recording, int proximity)
    {
        var block = rule.Block;
        var layer = rule.Layer;
        byte originRank = (byte)rule.Origin;
        int normalLevel, importantLevel;
        switch (rule.Origin)
        {
            case CascadeOrigin.UserAgent: normalLevel = LevelUserAgent; importantLevel = LevelUserAgentImportant; break;
            case CascadeOrigin.DevTools: normalLevel = LevelDevTools; importantLevel = LevelDevToolsImportant; break;
            default: normalLevel = LevelAuthor; importantLevel = LevelAuthorImportant; break;
        }
        MatchedRule? rec = recording ? CreateRecord(rule, specificity, selector) : null;
        int first = _blockCount;
        // 普通层：层按后序编号（未分层的根最大）；!important 层逆序（未分层最小）
        // 记录模式（DevTools）下空块规则（仅含无效声明或被注释掉的声明）也要保留匹配记录，便于显示未勾选声明并重新启用
        if (block.Normal.Length > 0 || (recording && (block.Rejected.Length > 0 || block.Important.Length == 0)))
            AddBlock(block.Normal, block.Rejected, normalLevel, layer.Rank, specificity, proximity, rule.Order, layer, originRank, selector, rec, block.NormalHasLogicalInline);
        if (block.Important.Length > 0)
            AddBlock(block.Important, Array.Empty<RejectedDeclaration>(), importantLevel, -layer.Rank, specificity, proximity, rule.Order, layer, originRank, selector, rec, block.ImportantHasLogicalInline);
        rule.MatchBlockCount = (byte)(_blockCount - first);
    }

    /// <summary>为一次解析中命中的规则创建 DevTools 记录（只在记录模式下调用）。</summary>
    static MatchedRule CreateRecord(CompiledRule rule, Specificity specificity, ComplexSelector selector)
    {
        var current = rule.Source switch
        {
            CssStyleRule style => style.Selectors,
            CssNestedDeclarationsRule nested => nested.Selectors,
            _ => null,
        };
        if (current != null && !ReferenceEquals(current, rule.Selectors))
        {
            var indexed = rule.Selectors.Selectors;
            for (int i = 0; i < indexed.Count; i++)
                if (ReferenceEquals(indexed[i], selector)) { selector = current.Selectors[i]; break; }
        }
        var media = new List<MediaQueryList>();
        rule.Media?.CollectChain(media);
        string selectorText = rule.Source switch
        {
            CssStyleRule s => s.SelectorText,
            CssNestedDeclarationsRule n => n.ParentStyleRule.SelectorText,
            _ => string.Empty,
        };
        return new MatchedRule(rule.Source, selectorText, selector, specificity, rule.Origin, isInline: false,
            rule.Layer.IsRoot ? null : rule.Layer.DisplayName, media, rule.Sheet, rule.Order);
    }

    void AddBlock(ParsedDeclaration[] decls, RejectedDeclaration[] rejected, int level, int layerKey, Specificity specificity, int proximity, int order,
        LayerNode? layer, byte originRank, ComplexSelector? selector, MatchedRule? rec, bool hasLogicalInline = false)
    {
        if (hasLogicalInline) _blocksHaveLogicalInline = true;
        int i = _blockCount;
        if (i == _blockBuf.Length) GrowBlocks();
        _blockCount = i + 1;
        // 逐字段写入缓冲中的槽位（不构造再整体复制带引用的结构体）
        ref var b = ref _blockBuf[i];
        b.Declarations = decls;
        b.Layer = layer;
        b.LayerKey = layerKey;
        b.Specificity = specificity;
        b.Proximity = proximity;
        b.Order = order;
        b.Level = (byte)level;
        b.OriginRank = originRank;
        if (_recordingBlocks)
        {
            if (_blockRecords.Length < _blockBuf.Length) Array.Resize(ref _blockRecords, _blockBuf.Length);
            _blockRecords[i] = new BlockRecord { Rejected = rejected, Selector = selector, Record = rec };
        }
        if (!_blocksNeedCompare) PackBlockKey(i);
    }

    void GrowBlocks()
    {
        int size = _blockBuf.Length * 2;
        Array.Resize(ref _blockBuf, size);
        Array.Resize(ref _blockOrder, size);
        Array.Resize(ref _blockKeys, size);
    }

    /// <summary>
    /// 按优先级从高到低遍历声明，为每个属性选出胜出者；处理 revert / revert-layer。
    /// 行内起止方向的逻辑属性（<c>padding-inline-*</c> 等）在这里按其 <c>direction</c> 映射到物理长属性：
    /// 先只用 <c>direction</c> 声明与 <c>dir</c> 提示求出方向，再在真正的级联中逐条翻译，
    /// 因此与物理属性的先后 / 重要性比较仍按普通级联规则进行。
    /// </summary>
    void RunCascade(StyleMatchRecord? record, ComputedStyle parent, StyleElement element, PseudoElementKind pseudo)
    {
        _translateLogical = _blocksHaveLogicalInline;
        _cascadeDirection = _translateLogical ? ResolveDirection(parent, element, pseudo) : CssDirection.Ltr;

        var blocks = _blockBuf;
        var order = _blockOrder;
        int blockCount = _blockCount;
        for (int oi = 0; oi < blockCount; oi++)
        {
            int bi = order[oi];
            ref readonly var b = ref blocks[bi];
            var decls = b.Declarations;
            // 同一块内后出现的声明优先
            for (int i = decls.Length - 1; i >= 0; i--)
            {
                ref readonly var d = ref decls[i];
                DeclarationStatus status;
                if (d.IsCustom)
                {
                    ref var cs = ref CollectionsMarshal.GetValueRefOrAddDefault(_customSlots, d.CustomName!, out _);
                    status = Consider(ref cs, b, d.Value);
                    if (record is not null)
                    {
                        var m = Record(record, _blockRecords[bi].Record!, d, status);
                        if (status == DeclarationStatus.Active) cs.Record = m;
                    }
                }
                else
                {
                    // 逻辑行内属性只作为级联输入：翻译成物理长属性后参与比较、revert 与记录
                    var id = _translateLogical ? LogicalTarget(d.Id, _cascadeDirection) : d.Id;
                    // ::marker 只接受少数属性（见 MarkerProperties），其余声明不参与级联
                    if (pseudo == PseudoElementKind.Marker && !MarkerProperties.Applies(id)) continue;
                    ref var slot = ref _slots[(int)id];
                    if (slot.State == SlotState.Free) _touched.Add((int)id);
                    status = Consider(ref slot, b, d.Value);
                    if (record is not null)
                    {
                        var m = Record(record, _blockRecords[bi].Record!, d, status);
                        if (status == DeclarationStatus.Active) slot.Record = m;
                    }
                }
            }
            if (record is not null && _blockRecords[bi].Rejected.Length > 0)
            {
                var matched = _blockRecords[bi].Record!;
                foreach (var r in _blockRecords[bi].Rejected)
                {
                    CssPropertyId? id = CssProperties.TryGet(r.Source.Name, out var p) ? p.Id : null;
                    record.Decls.Add(new DeclarationMatch(matched, r.Source, r.Source.Name, id, r.Status, r.Reason));
                }
            }
        }
    }

    bool _translateLogical;
    CssDirection _cascadeDirection;

    /// <summary>是否存在行内起止方向的逻辑属性声明；没有时走单次级联（无需先求方向）。</summary>
    /// <summary>
    /// 逻辑行内属性 → 物理长属性：<c>start</c> 在 LTR / RTL 下分别是左 / 右，<c>end</c> 相反。
    /// 不在这几族中的属性原样返回。
    /// </summary>
    static CssPropertyId LogicalTarget(CssPropertyId id, CssDirection direction)
    {
        bool rtl = direction == CssDirection.Rtl;
        return id switch
        {
            CssPropertyId.MarginInlineStart => rtl ? CssPropertyId.MarginRight : CssPropertyId.MarginLeft,
            CssPropertyId.MarginInlineEnd => rtl ? CssPropertyId.MarginLeft : CssPropertyId.MarginRight,
            CssPropertyId.PaddingInlineStart => rtl ? CssPropertyId.PaddingRight : CssPropertyId.PaddingLeft,
            CssPropertyId.PaddingInlineEnd => rtl ? CssPropertyId.PaddingLeft : CssPropertyId.PaddingRight,
            CssPropertyId.InsetInlineStart => rtl ? CssPropertyId.Right : CssPropertyId.Left,
            CssPropertyId.InsetInlineEnd => rtl ? CssPropertyId.Left : CssPropertyId.Right,
            CssPropertyId.BorderInlineStartWidth => rtl ? CssPropertyId.BorderRightWidth : CssPropertyId.BorderLeftWidth,
            CssPropertyId.BorderInlineEndWidth => rtl ? CssPropertyId.BorderLeftWidth : CssPropertyId.BorderRightWidth,
            CssPropertyId.BorderInlineStartStyle => rtl ? CssPropertyId.BorderRightStyle : CssPropertyId.BorderLeftStyle,
            CssPropertyId.BorderInlineEndStyle => rtl ? CssPropertyId.BorderLeftStyle : CssPropertyId.BorderRightStyle,
            CssPropertyId.BorderInlineStartColor => rtl ? CssPropertyId.BorderRightColor : CssPropertyId.BorderLeftColor,
            CssPropertyId.BorderInlineEndColor => rtl ? CssPropertyId.BorderLeftColor : CssPropertyId.BorderRightColor,
            CssPropertyId.ScrollMarginInlineStart => rtl ? CssPropertyId.ScrollMarginRight : CssPropertyId.ScrollMarginLeft,
            CssPropertyId.ScrollMarginInlineEnd => rtl ? CssPropertyId.ScrollMarginLeft : CssPropertyId.ScrollMarginRight,
            CssPropertyId.ScrollPaddingInlineStart => rtl ? CssPropertyId.ScrollPaddingRight : CssPropertyId.ScrollPaddingLeft,
            CssPropertyId.ScrollPaddingInlineEnd => rtl ? CssPropertyId.ScrollPaddingLeft : CssPropertyId.ScrollPaddingRight,
            // 圆角：块起始在上（本引擎只支持 horizontal-tb），行内起始在 LTR / RTL 下是左 / 右
            CssPropertyId.BorderStartStartRadius => rtl ? CssPropertyId.BorderTopRightRadius : CssPropertyId.BorderTopLeftRadius,
            CssPropertyId.BorderStartEndRadius => rtl ? CssPropertyId.BorderTopLeftRadius : CssPropertyId.BorderTopRightRadius,
            CssPropertyId.BorderEndStartRadius => rtl ? CssPropertyId.BorderBottomRightRadius : CssPropertyId.BorderBottomLeftRadius,
            CssPropertyId.BorderEndEndRadius => rtl ? CssPropertyId.BorderBottomLeftRadius : CssPropertyId.BorderBottomRightRadius,
            _ => id,
        };
    }

    /// <summary>
    /// 只按 <c>direction</c> 声明求元素方向（作者 / UA / 表现提示、内联与 <c>!important</c> 均按正常级联），
    /// 未声明时取 <c>dir</c> 属性提示或父元素方向。逻辑属性不影响方向，所以这次轻量级联足够。
    /// </summary>
    CssDirection ResolveDirection(ComputedStyle parent, StyleElement element, PseudoElementKind pseudo)
    {
        Slot slot = default;
        for (int oi = 0; oi < _blockCount; oi++)
        {
            ref readonly var b = ref _blockBuf[_blockOrder[oi]];
            var decls = b.Declarations;
            for (int i = decls.Length - 1; i >= 0; i--)
            {
                ref readonly var d = ref decls[i];
                if (!d.IsCustom && d.Id == CssPropertyId.Direction) Consider(ref slot, b, d.Value);
            }
        }
        if (slot.State == SlotState.Decided && slot.Value is KeywordValue keyword)
            return (CssDirection)keyword.Value;
        if (slot.State == SlotState.Decided && slot.Value is CssWideKeywordValue wide)
        {
            // direction 继承：initial 为 ltr，inherit / unset 取父元素；revert 未决时也按父元素
            return wide.Keyword == CssWideKeyword.Initial ? CssDirection.Ltr : parent.Direction;
        }
        // dir 属性是 direction 的表现提示；伪元素不再读取，已由父样式（原始元素）体现
        if (pseudo == PseudoElementKind.None && element.GetAttribute("dir") is { } dir)
        {
            if (string.Equals(dir, "rtl", StringComparison.OrdinalIgnoreCase)) return CssDirection.Rtl;
            if (string.Equals(dir, "ltr", StringComparison.OrdinalIgnoreCase)) return CssDirection.Ltr;
        }
        return parent.Direction;
    }

    static DeclarationMatch Record(StyleMatchRecord record, MatchedRule rule, in ParsedDeclaration d, DeclarationStatus status)
    {
        var m = new DeclarationMatch(rule, d.Source, d.Name, d.IsCustom ? null : d.Id, status, null);
        record.Decls.Add(m);
        return m;
    }

    static DeclarationStatus Consider(ref Slot slot, in Block b, CssValue value)
    {
        switch (slot.State)
        {
            case SlotState.Decided:
                return DeclarationStatus.Overridden;
            case SlotState.RevertingOrigin:
                if (b.OriginRank >= slot.RevertOrigin) return DeclarationStatus.Overridden;
                break;
            case SlotState.RevertingLayer:
                if (b.Level == slot.RevertLevel && ReferenceEquals(b.Layer, slot.RevertLayer)) return DeclarationStatus.Overridden;
                break;
        }
        if (value is CssWideKeywordValue wide)
        {
            if (wide.Keyword == CssWideKeyword.Revert)
            {
                // 回退到上一个来源：跳过同一来源及更高来源的全部声明
                slot.State = SlotState.RevertingOrigin;
                slot.RevertOrigin = b.OriginRank;
                slot.Value = null;
                return DeclarationStatus.Active;
            }
            if (wide.Keyword == CssWideKeyword.RevertLayer)
            {
                // 回退到上一个层：跳过同一层级（来源与重要性）同一层中的声明
                slot.State = SlotState.RevertingLayer;
                slot.RevertLevel = b.Level;
                slot.RevertLayer = b.Layer;
                slot.Value = null;
                return DeclarationStatus.Active;
            }
        }
        slot.State = SlotState.Decided;
        slot.Value = value;
        slot.Level = (byte)b.Level;
        return DeclarationStatus.Active;
    }

    EarlyAnimatedValues? _early;

    void ReportLevels(CascadeLevelSink sink)
    {
        sink.Clear();
        if (_blockCount == 0 || _blockBuf[_blockOrder[0]].Level <= LevelAnimation) return;
        foreach (int id in _touched)
        {
            ref var slot = ref _slots[id];
            if (slot.State != SlotState.Decided) continue;
            if (slot.Level > LevelAnimation) sink.AboveAnimation.Add((CssPropertyId)id);
            if (slot.Level > LevelTransition) sink.AboveTransition.Add((CssPropertyId)id);
        }
    }

    void ResetSlots()
    {
        _early = null;
        var touched = CollectionsMarshal.AsSpan(_touched);
        for (int i = 0; i < touched.Length; i++) _slots[touched[i]] = default;
        _touched.Clear();
        if (_customSlots.Count > 0) _customSlots.Clear();
        _pendingKey = null;
        if (_pendingValues.Count > 0) _pendingValues.Clear();
    }

    // ================= 计算值 =================

    // 记录诊断的回调放在单独的方法里：lambda 捕获参数 record 时，C# 会在方法入口就分配闭包对象，
    // 即使 record 为 null（绝大多数调用）也一样
    CustomPropertyMap BuildCustomMap(StyleMatchRecord? record)
        => record is null ? _vars.BuildMap(null, _previous?.CustomProperties) : _vars.BuildMap(InvalidVariableReporter(record), _previous?.CustomProperties);

    static Action<string> InvalidVariableReporter(StyleMatchRecord record) => name =>
    {
        var w = record.GetWinner(name);
        if (w is not null)
        {
            w.Status = DeclarationStatus.Invalid;
            w.Reason = "var() 引用无效或存在循环，计算值时无效";
        }
    };

    ComputedStyle Compute(StyleElement element, PseudoElementKind pseudo, ComputedStyle parent, bool isRoot, StyleMatchRecord? record, sbyte dirHint)
    {
        var c = _computer;
        c.Begin(isRoot ? null : parent, isRoot);
        if (!isRoot) c.SetRootFont(_rootFamily, _rootWeight, _rootStyle);
        c.Element = element;
        _containerSource.Begin(element, pseudo);
        c.Containers = _containerSource;

        // 自定义属性：先登记声明，按需惰性解析（font-size 中的 var() 用父元素的字体大小换算已注册的长度）
        var parentMap = isRoot && _registry.Count > 0 ? _registry.InitialMap : parent.CustomProperties;
        _vars.Begin(parentMap, Environment, _registry, c);
        if (_customSlots.Count != 0)
        {
            foreach (var kv in _customSlots)
            {
                var s = kv.Value;
                if (s.State == SlotState.Decided && s.Value is not null) _vars.Declare(kv.Key, s.Value);
                // revert 到底：等同 unset（自定义属性可继承 → 取父值，无需记录）
            }
        }
        // 动画中的自定义属性（动画 / 过渡槽高于普通作者声明）
        if (_early?.Custom is { } earlyCustom)
            foreach (var kv in earlyCustom) _vars.Declare(kv.Key, kv.Value);

        _explicitBorderWidths = 0;
        _inheritsNonInherited = false;
        var b = _builder;
        b.ResetGroups(parent, ComputedStyle.Initial);

        // 映射不依赖字体度量时先构建（font-size / line-height 中的 var() 替换因此可以按映射缓存）
        CustomPropertyMap? customMap = _vars.NeedsMap && !_vars.MapDependsOnFont ? BuildCustomMap(record) : null;

        // font-size 先于其他属性（em 的基准），line-height 其次（lh 的基准）
        if (isRoot && Environment.DefaultFontSize != 16.0)
            b.Apply(CssPropertyId.FontSize, s_mediumFontSize, _computer);
        ApplySlot(CssPropertyId.FontSize, ref _slots[(int)CssPropertyId.FontSize], parent);
        if (_early is { FontSize: { } animatedFontSize } && b.Font.FontSize != animatedFontSize) b.MutableFont().FontSize = animatedFontSize;
        c.FontSize = b.Font.FontSize;
        if (isRoot) c.RootFontSize = b.Font.FontSize;
        // 字体族、字重与风格先于其余属性（ex / ch / cap / ic 按本元素的字体度量换算，line-height 也可能用到它们）
        ApplySlot(CssPropertyId.FontFamily, ref _slots[(int)CssPropertyId.FontFamily], parent);
        ApplySlot(CssPropertyId.FontWeight, ref _slots[(int)CssPropertyId.FontWeight], parent);
        ApplySlot(CssPropertyId.FontStyle, ref _slots[(int)CssPropertyId.FontStyle], parent);
        var font = b.Font;
        c.SetFont(font.FontFamily, font.FontWeight, font.FontStyle);
        if (isRoot)
        {
            // 根元素上非 font-size 属性的根单位按根元素自身的字体（与 rem 相同）
            c.SetRootFont(font.FontFamily, font.FontWeight, font.FontStyle);
            SetRootFont(font.FontFamily, font.FontWeight, font.FontStyle);
        }
        ApplySlot(CssPropertyId.LineHeight, ref _slots[(int)CssPropertyId.LineHeight], parent);
        if (_early is { LineHeight: { } animatedLineHeight } && !b.Font.LineHeight.Equals(animatedLineHeight)) b.MutableFont().LineHeight = animatedLineHeight;
        c.LineHeight = b.Font.LineHeight.Resolve(b.Font.FontSize);
        if (isRoot) c.RootLineHeight = c.LineHeight;

        customMap ??= _vars.NeedsMap ? BuildCustomMap(record) : parentMap;

        // color-scheme 先于颜色属性（light-dark() 按它选分支）；未声明时为继承值
        ApplySlot(CssPropertyId.ColorScheme, ref _slots[(int)CssPropertyId.ColorScheme], parent);
        c.ColorScheme = b.Text.ColorScheme;

        foreach (int i in _touched)
        {
            if (i is (int)CssPropertyId.FontSize or (int)CssPropertyId.LineHeight or (int)CssPropertyId.ColorScheme
                or (int)CssPropertyId.FontFamily or (int)CssPropertyId.FontWeight or (int)CssPropertyId.FontStyle) continue;
            ApplySlot((CssPropertyId)i, ref _slots[i], parent);
        }

        // HTML 的 dir 属性是 direction 的表现提示（特异性 0）：作者或 UA 声明了 direction 时以声明为准，
        // 否则按元素自身的 dir 取值；没有 dir 时继续继承父元素。
        if (_slots[(int)CssPropertyId.Direction].State != SlotState.Decided)
        {
            byte dh = dirHint >= 0 ? (byte)dirHint : DirHintOf(element);
            if (dh == 2) b.MutableText().Direction = CssDirection.Rtl;
            else if (dh == 1) b.MutableText().Direction = CssDirection.Ltr;
        }

        FixUp(b, parent, isRoot, _explicitBorderWidths);

        b.CustomProperties = customMap;
        b.RootFontSize = isRoot ? b.Font.FontSize : parent.RootFontSize;
        b.RootLineHeight = isRoot ? (float)c.LineHeight : parent.RootLineHeight;
        if ((c.Flags & ComputedStyleFlags.DependsOnFontMetrics) != 0)
        {
            _usedFontMetrics = true;
            if (c.UsedRootFontMetrics) _usedRootFontMetrics = true;
        }
        b.Flags = c.Flags | (_vars.UsedEnvironment ? ComputedStyleFlags.DependsOnEnvironment : ComputedStyleFlags.None)
                  | (_inheritsNonInherited ? ComputedStyleFlags.InheritsNonInherited : ComputedStyleFlags.None)
                  | (_usedContainer || _containerSource.Used ? ComputedStyleFlags.DependsOnContainer : ComputedStyleFlags.None)
                  | (_evaluatedHas ? ComputedStyleFlags.DependsOnHas : ComputedStyleFlags.None);
        c.Element = null;
        c.Containers = null;
        // 与上一次的结果对齐：内容不变的分组沿用旧实例；全部相同时直接返回旧样式（调用方的引用比较因此知道「没有变化」，
        // 不再触发 Diff、子树级联与按样式引用的缓存失效）
        if (_previous is { } previous && !ReferenceEquals(previous, parent) && b.ShareEqualGroups(previous)
            && ReferenceEquals(b.CustomProperties, previous.CustomProperties)
            && b.RootFontSize == previous.RootFontSize && b.RootLineHeight == previous.RootLineHeight && b.Flags == previous.Flags)
            return previous;
        var computed = new ComputedStyle(b);
        if (_early is not null || parent.IsAnimatedSample) computed.IsAnimatedSample = true;
        return computed;
    }

    /// <summary>当前解析的元素上一次的计算样式（只在普通解析时设置）。</summary>
    ComputedStyle? _previous;

    // ================= 字体度量 =================

    // 根元素的字体（rex / rch / rcap / ric 的基准）：解析根元素时记下，后代按它换算（不进入计算样式，避免每个样式多一个字段）
    FontFamilyList? _rootFamily;
    float _rootWeight = 400;
    CssFontStyle _rootStyle;

    void SetRootFont(FontFamilyList family, float weight, CssFontStyle style)
    {
        bool changed = (!ReferenceEquals(family, _rootFamily) && !family.Equals(_rootFamily)) || weight != _rootWeight || style != _rootStyle;
        _rootFamily = family;
        _rootWeight = weight;
        _rootStyle = style;
        // 根字体变了而有样式用到根字体度量：不随父样式变化的后代（以及缓存的匹配结果）可能过期，请宿主全量重算
        if (changed && _usedRootFontMetrics)
        {
            _usedRootFontMetrics = false;
            _matchedCacheGeneration = -1;
            _inputGeneration++;
        }
    }

    bool _usedRootFontMetrics;

    /// <summary>
    /// 通知字体度量可能已变化（字体加载、注册或回退变化，或更换了 <see cref="CssEnvironment.FontMetrics"/>）：清空度量缓存与匹配结果缓存。
    /// 返回是否有样式用到过字体度量单位（ex、ch、cap、ic 及其根单位）——为 true 时调用方应重算带
    /// <see cref="ComputedStyleFlags.DependsOnFontMetrics"/> 的元素。
    /// </summary>
    public bool FontMetricsChanged()
    {
        _computer.MetricsCache.Clear();
        if (!_usedFontMetrics) return false;
        _matchedCacheGeneration = -1;
        return true;
    }

    bool _usedFontMetrics;

    /// <summary>
    /// 是否有样式用到过系统颜色（<c>Canvas</c>、<c>AccentColor</c> …）：宿主在强制颜色模式、强调色或平台调色板变化时据此决定
    /// 是否需要重算（这些样式标记为 <see cref="ComputedStyleFlags.DependsOnEnvironment"/>）。
    /// </summary>
    public bool UsesSystemColors => _computer.UsedSystemColors;

    // ================= 容器查询 =================

    bool EvaluateContainer(ContainerGate gate, StyleElement element, PseudoElementKind pseudo, ComputedStyle? parentStyle)
    {
        _usedContainer = true;
        for (var g = gate; g is not null; g = g.Parent)
        {
            if (!_containerResults.TryGetValue(g, out bool ok))
            {
                ok = g.Evaluate(element, pseudo != PseudoElementKind.None, parentStyle, Environment, _registry);
                _containerResults[g] = ok;
            }
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>容器长度单位的来源：按元素惰性查找最近的、支持相应轴的查询容器。</summary>
    sealed class EngineContainerSource : ContainerLengthSource
    {
        StyleElement? _element;
        bool _includeSelf;
        bool _hasWidth, _hasHeight, _searchedWidth, _searchedHeight;
        double _width, _height;

        public bool Used { get; private set; }

        public void Begin(StyleElement element, PseudoElementKind pseudo)
        {
            _element = element;
            _includeSelf = pseudo != PseudoElementKind.None;
            _searchedWidth = _searchedHeight = false;
            Used = false;
        }

        /// <summary>解析结束：不再引用元素（匹配结果缓存命中时不会再次 Begin，否则会一直留着最后计算的元素）。</summary>
        public void End() => _element = null;

        public override bool TryGetWidth(out double width)
        {
            Used = true;
            if (!_searchedWidth)
            {
                _searchedWidth = true;
                _hasWidth = ContainerGate.TryFindContainer(_element, _includeSelf, null, null, needWidth: true, needHeight: false, needSize: true, out _, out _, out var w, out _)
                            && !double.IsNaN(w);
                _width = w;
            }
            width = _width;
            return _hasWidth;
        }

        public override bool TryGetHeight(out double height)
        {
            Used = true;
            if (!_searchedHeight)
            {
                _searchedHeight = true;
                _hasHeight = ContainerGate.TryFindContainer(_element, _includeSelf, null, null, needWidth: false, needHeight: true, needSize: true, out _, out _, out _, out var h)
                             && !double.IsNaN(h);
                _height = h;
            }
            height = _height;
            return _hasHeight;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ApplySlot(CssPropertyId id, ref Slot slot, ComputedStyle parent)
    {
        // 未决定（含 revert 到底）：保持继承值或初始值，即 unset
        if (slot.State == SlotState.Decided && slot.Value is { } value) ApplyDecided(id, ref slot, value, parent);
    }

    void ApplyDecided(CssPropertyId id, ref Slot slot, CssValue value, ComputedStyle parent)
    {
        var b = _builder;
        if (value is UnparsedValue u) value = Substitute(id, u, ref slot);
        else if (value is PendingSubstitutionValue p) value = SubstitutePending(id, p, ref slot);

        if (value is CssWideKeywordValue wide)
        {
            switch (wide.Keyword)
            {
                case CssWideKeyword.Initial:
                    if (id == CssPropertyId.FontSize && Environment.DefaultFontSize != 16.0)
                        b.Apply(id, s_mediumFontSize, _computer);
                    else
                        b.CopyFrom(id, ComputedStyle.Initial);
                    return;
                case CssWideKeyword.Inherit:
                    b.CopyFrom(id, parent);
                    _explicitBorderWidths |= BorderWidthBit(id);
                    if (!CssProperties.Get(id).Inherited) _inheritsNonInherited = true;
                    return;
                default:
                    if (id == CssPropertyId.FontSize && _computer.Parent is null && Environment.DefaultFontSize != 16.0)
                        b.Apply(id, s_mediumFontSize, _computer);
                    else
                        b.CopyFrom(id, CssProperties.Get(id).Inherited ? parent : ComputedStyle.Initial);
                    return;
            }
        }
        _explicitBorderWidths |= BorderWidthBit(id);
        // color: currentColor 等同 inherit；含 currentColor 的 color-mix() 按父元素的 color 求值（CSS Color 4 §4.4）。
        // light-dark() 先按本元素的 color-scheme 选定分支（选出的分支可能是 currentColor）
        if (id == CssPropertyId.Color && value is ColorValue { Color.DependsOnCurrentColor: true } colorValue)
        {
            var color = _computer.ResolveColorScheme(colorValue.Color);
            if (color.IsCurrentColor) b.CopyFrom(id, parent);
            else if (color.DependsOnCurrentColor) b.Apply(id, new ColorValue(new CssColor(color.Resolve(parent.Color.Value))), _computer);
            else b.Apply(id, new ColorValue(color), _computer);
            return;
        }
        b.Apply(id, value, _computer);
    }

    CssValue Substitute(CssPropertyId id, UnparsedValue u, ref Slot slot)
    {
        bool cacheable = SubstitutionCacheable(out var source);
        var key = new SubstitutionKey(u, source, id);
        if (cacheable && _substitutions.TryGetValue(key, out var cached))
        {
            if (cached.Value is { } hit) return hit;
            MarkInvalid(ref slot);
            return CssWideKeywordValue.Unset;
        }
        int budget = VariableResolver.MaxTokens;
        int reads = _vars.AttributeReads;
        var tokens = _vars.Substitute(u.Tokens, ref budget);
        CssValue? parsed = null;
        if (tokens is not null)
        {
            var single = SingleWideKeyword(tokens);
            parsed = single ?? PropertyParsers.ParseLonghand(id, tokens);
        }
        // 用到 attr() 的结果取决于元素本身，不按（声明, 映射）缓存
        if (cacheable && !_vars.UsedEnvironment && _vars.AttributeReads == reads) StoreSubstitution(key, new SubstitutionResult(parsed, null, false));
        if (parsed is null)
        {
            MarkInvalid(ref slot);
            return CssWideKeywordValue.Unset;
        }
        return parsed;
    }

    // ---------------- var() 替换结果缓存 ----------------
    // Tailwind v4 等样式表大量使用 padding: calc(var(--spacing) * 4)、color: var(--color-…)：这些值在每个元素每次重算时都要
    // 重新替换 token 并重新解析。替换只取决于声明本身、查找来源映射与注册表：没有自定义属性声明的元素查父元素的映射，
    // 有声明的元素查自己构建的映射（同一父映射上内容相同的映射共用实例，见 VariableResolver.BuildMap），
    // 没有用到 env() 的结果因此可以按（声明, 属性, 来源映射）复用（见 VariableResolver.CacheSource）。
    // 注册表只在编译时变化，缓存随编译代号清空；条目数有上限，满了整体清空。

    readonly struct SubstitutionKey : IEquatable<SubstitutionKey>
    {
        public SubstitutionKey(CssValue declared, CustomPropertyMap source, CssPropertyId id)
        {
            Declared = declared;
            Source = source;
            Id = id;
        }

        public readonly CssValue Declared;
        public readonly CustomPropertyMap Source;
        public readonly CssPropertyId Id;

        public bool Equals(SubstitutionKey o) => ReferenceEquals(Declared, o.Declared) && ReferenceEquals(Source, o.Source) && Id == o.Id;
        public override bool Equals(object? obj) => obj is SubstitutionKey k && Equals(k);
        public override int GetHashCode()
            => HashCodeCompat.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Declared),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Source), (int)Id);
    }

    /// <summary>长属性的解析结果（null 表示计算值时无效）；简写占位值则是展开后的全部长属性。</summary>
    readonly struct SubstitutionResult
    {
        public SubstitutionResult(CssValue? value, PropertyValue[]? expanded, bool valid)
        {
            Value = value;
            Expanded = expanded;
            Valid = valid;
        }

        public readonly CssValue? Value;
        public readonly PropertyValue[]? Expanded;
        public readonly bool Valid;
    }

    const int MaxSubstitutionEntries = 16384;
    readonly Dictionary<SubstitutionKey, SubstitutionResult> _substitutions = new();
    int _substitutionGeneration = -1;

    bool SubstitutionCacheable(out CustomPropertyMap source)
    {
        if (_substitutionGeneration != _compileGeneration)
        {
            _substitutions.Clear();
            _substitutionGeneration = _compileGeneration;
        }
        var cacheSource = _vars.CacheSource;
        source = cacheSource ?? _vars.Source;
        return cacheSource is not null;
    }

    void StoreSubstitution(SubstitutionKey key, SubstitutionResult result)
    {
        if (_substitutions.Count >= MaxSubstitutionEntries) _substitutions.Clear();
        _substitutions[key] = result;
    }

    CssValue SubstitutePending(CssPropertyId id, PendingSubstitutionValue p, ref Slot slot)
    {
        // 同一简写的各长属性共享同一个占位值：只替换与解析一次
        if (!ReferenceEquals(_pendingKey, p))
        {
            _pendingKey = p;
            _pendingValues.Clear();
            // 简写的展开结果与长属性无关：缓存键里的属性取简写本身
            bool cacheable = SubstitutionCacheable(out var source);
            var key = new SubstitutionKey(p, source, p.Shorthand);
            if (cacheable && _substitutions.TryGetValue(key, out var cached))
            {
                _pendingValid = cached.Valid;
                if (cached.Expanded is { } expanded) _pendingValues.AddRange(expanded);
            }
            else
            {
                int budget = VariableResolver.MaxTokens;
                int reads = _vars.AttributeReads;
                var tokens = _vars.Substitute(p.Value.Tokens, ref budget);
                _pendingValid = tokens is not null
                    && PropertyParsers.TryParseValue(CssProperties.Get(p.Shorthand), tokens, _pendingValues);
                if (cacheable && !_vars.UsedEnvironment && _vars.AttributeReads == reads)
                    StoreSubstitution(key, new SubstitutionResult(null, _pendingValid ? _pendingValues.ToArray() : null, _pendingValid));
            }
        }
        if (_pendingValid)
        {
            foreach (var pv in _pendingValues)
            {
                var target = _translateLogical ? LogicalTarget(pv.Id, _cascadeDirection) : pv.Id;
                if (target == id && pv.Value is not (UnparsedValue or PendingSubstitutionValue)) return pv.Value;
            }
        }
        MarkInvalid(ref slot);
        return CssWideKeywordValue.Unset;
    }

    static void MarkInvalid(ref Slot slot)
    {
        if (slot.Record is { } r)
        {
            r.Status = DeclarationStatus.Invalid;
            r.Reason = "var() 替换后的值无效，计算值时无效（按 unset 处理）";
        }
    }

    /// <summary>替换结果是单个全局关键字时按该关键字处理（revert 类在此处按 unset 处理）。</summary>
    static CssValue? SingleWideKeyword(IReadOnlyList<CssComponentValue> tokens)
    {
        var r = new ValueReader(tokens);
        if (r.Next() is CssToken { Type: CssTokenType.Ident } t && r.AtEnd && CssWideKeywordValue.TryParse(t.Value, out var k))
            return k is CssWideKeyword.Revert or CssWideKeyword.RevertLayer ? CssWideKeywordValue.Unset : CssWideKeywordValue.Of(k);
        return null;
    }

    /// <summary>计算值阶段的跨属性修正（CSS 规范规定的计算值规则）。</summary>
    /// <summary>
    /// 边框宽度的计算值：样式为 none/hidden 时为 0；否则未显式指定（初始值 medium）时为 3px。
    /// 初始样式的边框样式是 none，因此其计算宽度为 0，绝大多数元素直接共享初始的边框分组。
    /// </summary>
    internal static void FixUpBorderWidths(StyleBuilder b, int explicitMask)
    {
        var border = b.Border;
        if (explicitMask == 0 && ComputedStyle.Initial is { } init && ReferenceEquals(border, init.BorderGroup)) return;

        float target = NoBorder(border.BorderTopStyle) ? 0 : (explicitMask & 1) != 0 ? border.BorderTopWidth : MediumBorderWidth;
        if (target != border.BorderTopWidth) { border = b.MutableBorder(); border.BorderTopWidth = target; }

        target = NoBorder(border.BorderRightStyle) ? 0 : (explicitMask & 2) != 0 ? border.BorderRightWidth : MediumBorderWidth;
        if (target != border.BorderRightWidth) { border = b.MutableBorder(); border.BorderRightWidth = target; }

        target = NoBorder(border.BorderBottomStyle) ? 0 : (explicitMask & 4) != 0 ? border.BorderBottomWidth : MediumBorderWidth;
        if (target != border.BorderBottomWidth) { border = b.MutableBorder(); border.BorderBottomWidth = target; }

        target = NoBorder(border.BorderLeftStyle) ? 0 : (explicitMask & 8) != 0 ? border.BorderLeftWidth : MediumBorderWidth;
        if (target != border.BorderLeftWidth) { border = b.MutableBorder(); border.BorderLeftWidth = target; }
    }

    const float MediumBorderWidth = 3;

    static int BorderWidthBit(CssPropertyId id) => id switch
    {
        CssPropertyId.BorderTopWidth => 1,
        CssPropertyId.BorderRightWidth => 2,
        CssPropertyId.BorderBottomWidth => 4,
        CssPropertyId.BorderLeftWidth => 8,
        _ => 0,
    };

    static void FixUp(StyleBuilder b, ComputedStyle parent, bool isRoot, int explicitBorderWidths)
    {
        FixUpBorderWidths(b, explicitBorderWidths);

        // overflow：一轴为 visible/clip 而另一轴不是时，visible → auto，clip → hidden（CSS Overflow 3）
        var box = b.Box;
        var ox = box.OverflowX;
        var oy = box.OverflowY;
        bool xVis = ox is CssOverflow.Visible or CssOverflow.Clip, yVis = oy is CssOverflow.Visible or CssOverflow.Clip;
        if (xVis != yVis)
        {
            if (xVis) b.MutableBox().OverflowX = ox == CssOverflow.Visible ? CssOverflow.Auto : CssOverflow.Hidden;
            else b.MutableBox().OverflowY = oy == CssOverflow.Visible ? CssOverflow.Auto : CssOverflow.Hidden;
        }

        // 块级化（CSS Display 3 §2.7）：根元素、绝对/固定定位元素与 flex/grid（及 -webkit-box）容器的子元素
        var display = b.Box.Display;
        if (display is not (CssDisplay.None or CssDisplay.Block or CssDisplay.Flex or CssDisplay.Grid or CssDisplay.FlowRoot
            or CssDisplay.Table or CssDisplay.ListItem or CssDisplay.WebkitBox))
        {
            bool blockify = isRoot
                || b.Position.Position is CssPosition.Absolute or CssPosition.Fixed
                || parent.Display is CssDisplay.Flex or CssDisplay.InlineFlex or CssDisplay.Grid or CssDisplay.InlineGrid
                    or CssDisplay.WebkitBox or CssDisplay.WebkitInlineBox;
            if (blockify && !(display == CssDisplay.Contents && !isRoot))
            {
                b.MutableBox().Display = display switch
                {
                    CssDisplay.InlineFlex => CssDisplay.Flex,
                    CssDisplay.InlineGrid => CssDisplay.Grid,
                    CssDisplay.InlineTable => CssDisplay.Table,
                    CssDisplay.WebkitInlineBox => CssDisplay.WebkitBox,
                    _ => CssDisplay.Block,
                };
            }
        }
    }

    static bool NoBorder(CssLineStyle s) => s is CssLineStyle.None or CssLineStyle.Hidden;
}
