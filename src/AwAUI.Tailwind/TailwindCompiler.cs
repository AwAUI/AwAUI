using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Tailwind.Ast;
using AwAUI.Tailwind.Candidates;
using AwAUI.Tailwind.Compilation;
using AwAUI.Tailwind.Internal;
using AwAUI.Tailwind.Theming;

namespace AwAUI.Tailwind;

/// <summary><c>@source "pattern"</c> 声明的扫描路径（由构建集成解释，引擎本身不访问文件系统）。</summary>
public sealed class TailwindSource
{
    internal TailwindSource(string baseDirectory, string pattern, bool negated)
    {
        BaseDirectory = baseDirectory;
        Pattern = pattern;
        Negated = negated;
    }

    /// <summary>声明所在样式表的目录。</summary>
    public string BaseDirectory { get; }

    /// <summary>glob 模式（相对 <see cref="BaseDirectory"/>）。</summary>
    public string Pattern { get; }

    /// <summary><c>@source not "..."</c>：排除。</summary>
    public bool Negated { get; }
}

/// <summary>增量生成的一条工具类规则。</summary>
public sealed class TailwindGeneratedRule
{
    internal TailwindGeneratedRule(string candidate, string css, int index)
    {
        Candidate = candidate;
        Css = css;
        Index = index;
    }

    /// <summary>产生该规则的类名。</summary>
    public string Candidate { get; }

    /// <summary>规则的 CSS 文本（已展开嵌套；不含 <c>@layer utilities</c> 包裹）。</summary>
    public string Css { get; }

    /// <summary>
    /// 在当前全部工具规则（每个候选的每条规则各占一项，按 v4 顺序排序）中的位置，运行时据此插入以保持层叠顺序。
    /// 注意：<see cref="TailwindCompiler.Build"/> 的输出会合并相邻的同条件 at 规则（如多个 <c>hover:</c> 规则共用一个
    /// <c>@media (hover: hover)</c>），其中的规则数与这里的下标不对应；运行时应维护由增量结果组成的规则列表
    /// （先 <c>Build([])</c> 输出主题与基础样式，再用 <see cref="TailwindCompiler.AddCandidates"/> 加入构建期候选得到基线规则）。
    /// </summary>
    public int Index { get; }
}

/// <summary><see cref="TailwindCompiler.AddCandidates"/> 的结果：只含此前未输出过的内容。</summary>
public sealed class TailwindDelta
{
    internal TailwindDelta(IReadOnlyList<TailwindGeneratedRule> rules, string themeCss, string globalCss)
    {
        Rules = rules;
        ThemeCss = themeCss;
        GlobalCss = globalCss;
    }

    /// <summary>新的工具规则，按 v4 顺序排列。</summary>
    public IReadOnlyList<TailwindGeneratedRule> Rules { get; }

    /// <summary>新用到的主题变量（<see cref="TailwindOptions.ThemeRootSelector"/> 规则，属于 <c>@layer theme</c>）；没有时为空串。</summary>
    public string ThemeCss { get; }

    /// <summary>新的 <c>@property</c> 与 <c>@keyframes</c>（不分层）；没有时为空串。</summary>
    public string GlobalCss { get; }

    /// <summary>是否没有任何新内容。</summary>
    public bool IsEmpty => Rules.Count == 0 && ThemeCss.Length == 0 && GlobalCss.Length == 0;
}

/// <summary>
/// Tailwind CSS v4 兼容的工具类编译器：解析输入样式表（<c>@import "tailwindcss"</c>、<c>@theme</c>、<c>@utility</c>、<c>@custom-variant</c> ...），
/// 再把候选类名编译成 CSS 文本。输出与 Tailwind CSS v4.3.5 一致（规则顺序、选择器转义、声明顺序）。
/// </summary>
/// <remarks>
/// <para>线程安全：所有公开成员内部加锁，可以从多个线程调用；同一实例上的调用串行执行。</para>
/// <para>构建期用 <see cref="Build"/> 生成完整样式表。运行时 JIT 先调用一次 <c>Build([])</c>（主题、preflight 与不依赖候选的样式），
/// 再用 <see cref="AddCandidates"/> 加入构建期的候选得到逐条的基线规则，之后对新类名调用 <see cref="AddCandidates"/> 只得到增量规则
/// （<see cref="TailwindGeneratedRule.Index"/> 指向逐条规则列表中的位置，与 <see cref="Build"/> 合并后的输出不对应）。</para>
/// </remarks>
public sealed class TailwindCompiler
{
    readonly object _gate = new();
    readonly CompiledStylesheet _sheet;
    readonly TailwindOptions _options;
    readonly List<string> _candidates = new();
    readonly HashSet<string> _candidateSet = new(StringComparer.Ordinal);
    readonly HashSet<string> _emittedProperties = new(StringComparer.Ordinal);
    readonly HashSet<string> _emittedThemeVariables = new(StringComparer.Ordinal);
    readonly HashSet<string> _emittedKeyframes = new(StringComparer.Ordinal);
    // AddCandidates 增量维护的已排序规则列表：旧排名保序时只编译新候选并稳定合并，避免每次全量 O(N log N) 重排
    List<SortedCandidateEntry>? _sortedEntries;
    Dictionary<Variant, int>? _sortedVariantOrder;
    int _sortedCacheEpoch = -1;

    TailwindCompiler(CompiledStylesheet sheet, TailwindOptions options)
    {
        _sheet = sheet;
        _options = options;
        foreach (var c in sheet.InlineCandidates) AddCandidate(c);
#if !AWAUI_TAILWIND_BUILD_ONLY
        Introspection = new TailwindIntrospection(this, sheet.DesignSystem);
#endif
    }

#if !AWAUI_TAILWIND_BUILD_ONLY
    /// <summary>
    /// IDE 语言服务用的内省门面：候选补全、生成 CSS 解释、冲突检测与规范化排序。
    /// 与编译器共享同一套已加载的样式表（含用户 <c>@theme</c> / <c>@utility</c> / <c>@custom-variant</c>）。
    /// </summary>
    public TailwindIntrospection Introspection { get; }

    /// <summary>内部同步对象：内省需要与编译共用同一把锁，保证主题/缓存视图一致。</summary>
    internal object SyncRoot => _gate;

    // 仅 Runtime 在持有实例锁、独占其私有编译器时使用。无效 inline 候选仍应走诊断路径。
    internal bool HasCompiledCandidate(string candidate) =>
        _candidateSet.Contains(candidate) && !_sheet.DesignSystem.InvalidCandidates.Contains(candidate);

    internal bool HasInlineCandidates => _sheet.InlineCandidates.Count != 0;

    // @source inline 已输出在固定基线内，仍须去重，但不能计入可回收的增量规则下标。
    // 历史版本把二者一起排序。只有显式启用有限历史的 Runtime 才切换，既有项目保持原层叠顺序。
    internal void ExcludeInlineFromRuntimeSort()
    {
        lock (_gate)
        {
            var inline = new HashSet<string>(_sheet.InlineCandidates, StringComparer.Ordinal);
            _candidates.RemoveAll(inline.Contains);
            _sortedEntries?.RemoveAll(entry => inline.Contains(entry.Sorting.Candidate));
        }
    }

    internal void ForgetRemovedCandidates(ICollection<string> removed)
    {
        lock (_gate)
        {
            _candidateSet.ExceptWith(removed);
            _candidates.RemoveAll(removed.Contains);
            _sortedEntries?.RemoveAll(entry => removed.Contains(entry.Sorting.Candidate));
            bool shrink = removed.Count > 4096 && removed.Count > _candidateSet.Count;
            if (shrink)
            {
                _candidateSet.TrimExcess();
                _candidates.TrimExcess();
                _sortedEntries?.TrimExcess();
            }
            // 不动 Theme 的 Used 标记及 _emitted*：已输出的共享块在撤销后仍然有效。
            _sheet.DesignSystem.ForgetRemovedCandidates(removed, shrink);
            if (_sortedCacheEpoch != _sheet.DesignSystem.CacheEpoch) _sortedVariantOrder = null;
        }
    }
#endif

    /// <summary>编译输入样式表。输入错误抛出 <see cref="TailwindException"/>。</summary>
    public static TailwindCompiler Create(string css, TailwindOptions? options = null)
    {
        if (css == null) throw new ArgumentNullException(nameof(css));
        options ??= new TailwindOptions();
        return new TailwindCompiler(StylesheetCompiler.Compile(css, options), options);
    }

    /// <summary>等价于 <c>Create("@import \"tailwindcss\";")</c>：默认主题 + preflight + 工具类。</summary>
    public static TailwindCompiler CreateDefault(TailwindOptions? options = null) => Create("@import \"tailwindcss\";", options);

    /// <summary><c>@source</c> 声明的扫描路径。</summary>
    public IReadOnlyList<TailwindSource> Sources => _sheet.Sources;

    /// <summary>
    /// 主题与工具 / 变体注册表（只供以源码链接方式编入本引擎的构建集成使用，例如判断未知类名是否「像」工具类）。
    /// 不加锁：只应读取创建后不再变化的部分（工具与变体注册表）。
    /// </summary>
    internal DesignSystem Design => _sheet.DesignSystem;

    /// <summary><c>@tailwind utilities</c> 的参数（含 <c>@import "tailwindcss" source(...)</c> 带来的 <c>source(...)</c>）；没有该指令时为 null。</summary>
    internal string? UtilitiesParams => _sheet.UtilitiesNode?.Params;

    /// <summary>当前已加入的候选类名（含 <c>@source inline(...)</c>）。</summary>
    public IReadOnlyList<string> Candidates
    {
        get
        {
            lock (_gate) return _candidates.ToArray();
        }
    }

#if AWAUI_TAILWIND_BUILD_ONLY
    /// <summary>只供生成器：复用本入口的候选 / AST 缓存，但绝不累积本轮输入、主题引用或发射记录。</summary>
    internal string BuildSnapshot(IEnumerable<string> candidates, System.Threading.CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ds = _sheet.DesignSystem;
            ds.TrimCaches();
            var utilities = _sheet.UtilitiesNode;
            var original = utilities?.Nodes;
            var active = new List<string>(_candidates); // 入口的 @source inline
            var uses = new List<ThemeEntry>();
            ds.Theme.SnapshotUses = uses;
            try
            {
                foreach (string c in candidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (ds.InvalidCandidates.Contains(c)) continue;
                    if (c.StartsWith("--", StringComparison.Ordinal)) ds.Theme.MarkUsedVariable(c);
                    else if (c.Length > 0 && c.Length <= Limits.MaxCandidateLength) active.Add(c);
                }
                var compiled = CandidateCompiler.CompileCandidates(active, ds);
                cancellationToken.ThrowIfCancellationRequested();
                if (utilities != null) utilities.Nodes = compiled.AstNodes;
                var optimized = Optimizer.Optimize(_sheet.Ast, ds, Polyfills.None);
                cancellationToken.ThrowIfCancellationRequested();
                return CssPrinter.Print(optimized, _options.Minify);
            }
            finally
            {
                if (utilities != null) utilities.Nodes = original!;
                foreach (var entry in uses) entry.Options &= ~ThemeOptions.Used;
                ds.Theme.SnapshotUses = null;
                ds.ResetTrackedVariables();
            }
        }
    }
#endif

    /// <summary>把候选加入集合并生成完整样式表（与 Tailwind <c>compile().build()</c> 相同：候选在多次调用之间累积）。</summary>
    public string Build(IEnumerable<string> candidates)
    {
        if (candidates == null) throw new ArgumentNullException(nameof(candidates));
        lock (_gate)
        {
            _sheet.DesignSystem.TrimCaches();
            _sortedEntries = null;
            _sortedVariantOrder = null;
            foreach (var c in candidates) AddCandidate(c);
            var ds = _sheet.DesignSystem;
            var compiled = CandidateCompiler.CompileCandidates(_candidates, ds, c => ds.InvalidCandidates.Add(c));
            if (_sheet.UtilitiesNode != null) _sheet.UtilitiesNode.Nodes = compiled.AstNodes;
            var optimized = Optimizer.Optimize(_sheet.Ast, ds, Polyfills.None);
            RecordEmitted(optimized);
            return CssPrinter.Print(optimized, _options.Minify);
        }
    }

    /// <summary>
    /// 增量加入候选：只返回此前（上一次 <see cref="Build"/> 或 <see cref="AddCandidates"/> 之后）没有输出过的规则、主题变量、<c>@property</c> 与 <c>@keyframes</c>。
    /// 运行时 JIT 用它在遇到构建期未生成的类名时补全样式。
    /// </summary>
    public TailwindDelta AddCandidates(IEnumerable<string> candidates)
    {
        if (candidates == null) throw new ArgumentNullException(nameof(candidates));
        lock (_gate)
        {
            var ds = _sheet.DesignSystem;
            ds.TrimCaches();
            var fresh = new List<string>();
            foreach (var c in candidates)
            {
                if (_candidateSet.Contains(c) || ds.InvalidCandidates.Contains(c)) continue;
                if (c.Length > 1 && c[0] == '-' && c[1] == '-')
                {
                    ds.Theme.MarkUsedVariable(c);
                    continue;
                }
                var parsed = ds.ParseCandidate(c);
                bool valid = false;
                foreach (var p in parsed)
                {
                    if (ds.CompileAstNodes(p, 1).Count > 0)
                    {
                        valid = true;
                        break;
                    }
                }
                if (!valid)
                {
                    ds.InvalidCandidates.Add(c);
                    continue;
                }
                AddCandidate(c);
                fresh.Add(c);
            }
            if (fresh.Count == 0)
            {
                string onlyTheme = CollectNewThemeVariables(ds);
                return new TailwindDelta(Array.Empty<TailwindGeneratedRule>(), onlyTheme, "");
            }

            var rules = new List<TailwindGeneratedRule>();
            var globals = new List<AstNode>();
            // animation 声明里直接写出的 keyframes 名（@theme inline 的 --animate-* 被内联时不会标记主题变量为已用）
            var animationNames = new HashSet<string>(StringComparer.Ordinal);

            if (_sortedEntries != null && _sortedCacheEpoch == ds.CacheEpoch && TryRefreshRanks(ds, _sortedEntries))
            {
                // 旧排名的相对顺序仍然有效，只需编译并稳定插入新候选。
                var freshEntries = CandidateCompiler.CompileEntries(fresh, ds, _sortedVariantOrder!);
                if (freshEntries.Count > 1)
                    Sorting.StableSort(freshEntries, (a, z) => CandidateCompiler.Compare(a.Sorting, z.Sorting));

                if (freshEntries.Count <= 64)
                {
                    var insertedIndices = new int[freshEntries.Count];
                    for (int f = 0; f < freshEntries.Count; f++)
                    {
                        var entry = freshEntries[f];
                        int pos = UpperBound(_sortedEntries, entry.Sorting);
                        _sortedEntries.Insert(pos, entry);
                        insertedIndices[f] = pos;
                    }
                    for (int f = 0; f < freshEntries.Count; f++)
                    {
                        EmitGeneratedRule(freshEntries[f].Node, freshEntries[f].Sorting.Candidate, insertedIndices[f], ds, rules, globals, animationNames);
                    }
                }
                else
                {
                    // 批量增量：线性双指针归并（稳定，同序时已有条目在前、新条目在后）
                    var merged = new List<SortedCandidateEntry>(_sortedEntries.Count + freshEntries.Count);
                    var insertedIndices = new int[freshEntries.Count];
                    int a = 0, b = 0;
                    while (a < _sortedEntries.Count && b < freshEntries.Count)
                    {
                        if (CandidateCompiler.Compare(_sortedEntries[a].Sorting, freshEntries[b].Sorting) <= 0)
                            merged.Add(_sortedEntries[a++]);
                        else
                        {
                            insertedIndices[b] = merged.Count;
                            merged.Add(freshEntries[b++]);
                        }
                    }
                    while (a < _sortedEntries.Count) merged.Add(_sortedEntries[a++]);
                    while (b < freshEntries.Count)
                    {
                        insertedIndices[b] = merged.Count;
                        merged.Add(freshEntries[b++]);
                    }
                    _sortedEntries = merged;
                    for (int f = 0; f < freshEntries.Count; f++)
                    {
                        EmitGeneratedRule(freshEntries[f].Node, freshEntries[f].Sorting.Candidate, insertedIndices[f], ds, rules, globals, animationNames);
                    }
                }
            }
            else
            {
                // 首次调用、旧排名不再保序或缓存被清空：全量编译并建立排序列表，供后续增量调用走快路径
                var all = CandidateCompiler.CompileSortedEntries(_candidates, ds, out var order);
                _sortedEntries = all;
                _sortedVariantOrder = order;
                _sortedCacheEpoch = ds.CacheEpoch;
                var freshSet = new HashSet<string>(fresh, StringComparer.Ordinal);
                for (int i = 0; i < all.Count; i++)
                {
                    var entry = all[i];
                    if (!freshSet.Contains(entry.Sorting.Candidate)) continue;
                    EmitGeneratedRule(entry.Node, entry.Sorting.Candidate, i, ds, rules, globals, animationNames);
                }
            }
            string themeCss = CollectNewThemeVariables(ds);
            foreach (var kf in ds.Theme.GetKeyframes())
            {
                if (_emittedKeyframes.Contains(kf.Params)) continue;
                if (!animationNames.Contains(kf.Params) && !IsKeyframesUsed(kf.Params, ds)) continue;
                _emittedKeyframes.Add(kf.Params);
                globals.Add(kf);
            }
            return new TailwindDelta(rules, themeCss, globals.Count == 0 ? "" : CssPrinter.Print(globals, _options.Minify));
        }
    }

    // 新变体可能插入任意位置，也可能由内省或未通过校验的类名引入。仍用注册表的稳定
    // 排名；只有旧的同名次组不拆分且形成严格递增映射时，已有规则的 BigInt 顺序才不变。
    bool TryRefreshRanks(DesignSystem ds, List<SortedCandidateEntry> entries)
    {
        var previous = _sortedVariantOrder;
        if (previous == null) return false;
        var current = ds.GetVariantOrder();
        if (ReferenceEquals(previous, current)) return true;
        Span<int> ranks = previous.Count <= 128 ? stackalloc int[previous.Count] : new int[previous.Count];
        ranks.Fill(-1);
        int last = -1;
        foreach (var item in previous)
        {
            int old = item.Value;
            if (!current.TryGetValue(item.Key, out int rank) || (ranks[old] >= 0 && ranks[old] != rank)) return false;
            ranks[old] = rank;
            if (old > last) last = old;
        }
        for (int i = 1; i <= last; i++) if (ranks[i] <= ranks[i - 1]) return false;
        // 仅在所有检查通过后才改位图；末尾追加无需触碰任何旧规则。
        if (last >= 0 && ranks[last] != last)
            foreach (var entry in entries) entry.Sorting.Variants.Remap(ranks);
        _sortedVariantOrder = current;
        return true;
    }

    /// <summary>单个候选的 CSS（不含主题变量与 preflight；含它需要的 <c>@property</c>）；无效类名返回 null。对应 Tailwind 的 <c>candidatesToCss</c>。</summary>
    public string? CandidateToCss(string candidate)
    {
        lock (_gate)
        {
            _sheet.DesignSystem.TrimCaches();
            return _sheet.DesignSystem.CandidatesToCss(new[] { candidate }, _options.Minify)[0];
        }
    }

    /// <summary>批量版本的 <see cref="CandidateToCss"/>。</summary>
    public IReadOnlyList<string?> CandidatesToCss(IReadOnlyList<string> candidates)
    {
        if (candidates == null) throw new ArgumentNullException(nameof(candidates));
        lock (_gate)
        {
            _sheet.DesignSystem.TrimCaches();
            return _sheet.DesignSystem.CandidatesToCss(candidates, _options.Minify);
        }
    }

    /// <summary>类名能否生成样式（用于诊断：构建集成对无法识别的类名报告 AW5xxx 警告）。</summary>
    public bool IsValidCandidate(string candidate)
    {
        if (candidate == null) throw new ArgumentNullException(nameof(candidate));
        lock (_gate)
        {
            var ds = _sheet.DesignSystem;
            ds.TrimCaches();
            if (ds.InvalidCandidates.Contains(candidate)) return false;
            foreach (var p in ds.ParseCandidate(candidate))
            {
                if (ds.CompileAstNodes(p, 1).Count > 0) return true;
            }
            return false;
        }
    }

    void AddCandidate(string c)
    {
        var ds = _sheet.DesignSystem;
        if (ds.InvalidCandidates.Contains(c)) return;
        if (c.Length > 1 && c[0] == '-' && c[1] == '-')
        {
            ds.Theme.MarkUsedVariable(c);
            return;
        }
        if (c.Length == 0 || c.Length > Limits.MaxCandidateLength) return;
        if (_candidateSet.Add(c)) _candidates.Add(c);
    }

    void RecordEmitted(List<AstNode> optimized)
    {
        AstNode.Walk(optimized, (n, _) =>
        {
            if (n.Kind == AstKind.AtRule && n.Name == "@property") _emittedProperties.Add(n.Params);
            if (n.Kind == AstKind.AtRule && n.Name == "@keyframes") _emittedKeyframes.Add(n.Params);
            return WalkAction<AstNode>.Continue;
        });
        foreach (var e in _sheet.DesignSystem.Theme.Entries())
        {
            if ((e.Options & (ThemeOptions.Used | ThemeOptions.Static)) != 0 && (e.Options & ThemeOptions.Reference) == 0) _emittedThemeVariables.Add(e.Key);
        }
    }

    static int UpperBound(List<SortedCandidateEntry> list, NodeSorting target)
    {
        int lo = 0, hi = list.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (CandidateCompiler.Compare(list[mid].Sorting, target) <= 0) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    void EmitGeneratedRule(AstNode node, string candidate, int index, DesignSystem ds,
        List<TailwindGeneratedRule> rules, List<AstNode> globals, HashSet<string> animationNames)
    {
        var optimized = Optimizer.Optimize(new List<AstNode> { node }, ds, Polyfills.None);
        var ruleNodes = new List<AstNode>();
        AstNode.Walk(optimized, (n, _) =>
        {
            if (n.Kind == AstKind.Declaration && n.Property == "animation" && n.Value != null)
            {
                foreach (var name in n.Value.Split(s_keyframeSeparators, StringSplitOptions.RemoveEmptyEntries)) animationNames.Add(name);
            }
            return WalkAction<AstNode>.Continue;
        });
        foreach (var n in optimized)
        {
            if (n.Kind == AstKind.AtRule && n.Name == "@property")
            {
                if (_emittedProperties.Add(n.Params)) globals.Add(n);
            }
            else ruleNodes.Add(n);
        }
        rules.Add(new TailwindGeneratedRule(candidate, CssPrinter.Print(ruleNodes, _options.Minify), index));
    }

    static readonly char[] s_keyframeSeparators = { ' ', '\t', '\n', '\r', '\f', ',' };

    bool IsKeyframesUsed(string name, DesignSystem ds)
    {
        foreach (var e in ds.Theme.Entries())
        {
            if ((e.Options & ThemeOptions.Used) == 0) continue;
            if (!e.Key.StartsWith("--animate-", StringComparison.Ordinal)) continue;
            foreach (var part in e.Value.Split(' ', ','))
            {
                if (part == name) return true;
            }
        }
        return false;
    }

    string CollectNewThemeVariables(DesignSystem ds)
    {
        var theme = ds.Theme;
        // 被新用到的变量引用的主题变量也要输出（例如 --default-font-family: var(--font-sans)）
        var queue = new Queue<ThemeEntry>();
        foreach (var e in theme.Entries())
        {
            if ((e.Options & ThemeOptions.Used) != 0 && (e.Options & ThemeOptions.Reference) == 0 && !_emittedThemeVariables.Contains(e.Key)) queue.Enqueue(e);
        }
        var decls = new List<AstNode>();
        while (queue.Count > 0)
        {
            var e = queue.Dequeue();
            if (!_emittedThemeVariables.Add(e.Key)) continue;
            decls.Add(AstNode.Decl(Js.Escape(theme.PrefixKey(e.Key)), e.Value));
            foreach (var name in VariableNames.Extract(e.Value))
            {
                var dep = theme.GetEntry(Js.Unescape(name));
                if (dep != null && (dep.Options & ThemeOptions.Reference) == 0 && !_emittedThemeVariables.Contains(dep.Key)) queue.Enqueue(dep);
            }
        }
        if (decls.Count == 0) return "";
        return CssPrinter.Print(new List<AstNode> { AstNode.Rule(_options.ThemeRootSelector, decls) }, _options.Minify);
    }
}
