using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace AwAUI.Tailwind.Runtime;

/// <summary>
/// 运行时 Tailwind 补全（design/23 第 3 层机制 3、6）：用构建期同一份入口样式表创建 <see cref="TailwindCompiler"/>，
/// 先 <c>Build([])</c> 得到主题、preflight 等与候选无关的基线，再用构建期候选建立逐条规则，之后遇到构建期未生成的类名时即时补全。
/// </summary>
/// <remarks>
/// <para>
/// 组合方式：<see cref="Css"/> = <c>Build([])</c> 的基线 + 一个按 <see cref="TailwindGeneratedRule.Index"/> 排序的
/// <c>@layer utilities</c> 块 + 追加的 <c>@layer theme</c> 块（新用到的主题变量）+ 顶层追加的 <c>@property</c> / <c>@keyframes</c>。
/// <see cref="TailwindCompiler.Build"/> 的合并输出不能用来做插入：它把相邻的同条件 at 规则（例如多条 <c>hover:</c> 规则共用一个
/// <c>@media (hover: hover)</c>）合并，<see cref="TailwindGeneratedRule.Index"/> 与合并后输出中的规则数不对应；而
/// <see cref="TailwindCompiler.AddCandidates"/> 的增量结果逐条给出规则与下标，把它们按 <see cref="TailwindGeneratedRule.Index"/> 插入
/// 逐条规则列表即可保持 v4 的工具顺序。追加的 <c>@layer theme</c> 块不会打乱层序：基线里的
/// <c>@layer theme, base, components, utilities</c> 已经确定了层顺序，晚到的主题变量仍然属于 theme 层（在 utilities 之前）。
/// 规则和块按段维护，只有读取 <see cref="Css"/> 或消费延迟绑定的快照时才拼出整串。
/// <see cref="RemoveCandidates"/> 暂存撤回的规则，超过 <see cref="RemovedCandidateCacheSize"/> 时同步回收空槽和编译缓存。
/// </para>
/// <para>
/// 线程安全：所有公开成员内部加锁，可从多个线程调用。未知或无效的类名不会抛出，而是收集到 <see cref="InvalidCandidates"/>
/// （每个只记一次）；<see cref="AddCandidates"/> 返回样式表是否变化并触发 <see cref="Changed"/>。<see cref="TryAddCandidates"/>
/// 用于整树扫描得到的混合类名：未知类名直接忽略，不进入无效列表。
/// </para>
/// <para>
/// <see cref="Enabled"/> 默认只在 Debug 构建开启（Release 关闭）；关闭时 <see cref="AddCandidates"/> 不做事并返回 false。
/// </para>
/// <para>
/// 入口样式表里的本地 <c>@import</c> 需要 <see cref="TailwindOptions.Resolver"/>（构建期由源生成器读取附加文件，运行时可读取嵌入资源）；
/// 只使用内置包（<c>tailwindcss</c>、<c>tw-animate-css</c>）时不需要。
/// </para>
/// </remarks>
public sealed class TailwindRuntime
{
    const string UtilitiesHead = "@layer utilities {\n";
    const string UtilitiesTail = "}\n";

    readonly object _gate = new();
    readonly TailwindCompiler _compiler;
    readonly string _baseCss;
    readonly List<TailwindGeneratedRule> _rules = new();
    readonly List<string> _themeBlocks = new();
    readonly List<string> _globalBlocks = new();
    readonly HashSet<string> _invalidSet = new(StringComparer.Ordinal);
    readonly List<string> _invalid = new();
    readonly Dictionary<string, List<TailwindGeneratedRule>> _removed = new(StringComparer.Ordinal);

    int _removedCandidateCacheSize;
    bool _legacyInlineOrder;

    // utilities 始终紧跟规范化后的基线，即使撤回了最后一条规则也要保留空层。
    // 顶层变化通知只需要段边界，不再为每条规则移动后缀偏移或维护第二份完整可变文本。
    bool _hasUtilities;
    int _globalsStart;
    int _length;
    int _dirtyFrom = int.MaxValue; // 本次修改中第一个可能变化的顶层位置
    int _lastChangedFrom;       // 最近一次成功修改的 _dirtyFrom

#if DEBUG
    static volatile bool s_enabled = true;
#else
    static volatile bool s_enabled;
#endif

    string? _css;
    Lazy<string>? _snapshot;

    /// <summary>
    /// 创建运行时补全。构造时编译一次入口样式表（错误抛出 <see cref="TailwindException"/>），再建立构建期基线。
    /// </summary>
    /// <param name="entryCss">与构建期相同的入口样式表文本。</param>
    /// <param name="baselineCandidates">构建期已经生成样式的类名（生成代码里的 <c>TailwindStyles.Candidates</c>）；可为 null。</param>
    /// <param name="options">编译选项（应与构建期一致，例如 <see cref="TailwindOptions.ThemeRootSelector"/>）。</param>
    public TailwindRuntime(string entryCss, IEnumerable<string>? baselineCandidates = null, TailwindOptions? options = null)
    {
        if (entryCss is null) throw new ArgumentNullException(nameof(entryCss));
        _compiler = TailwindCompiler.Create(entryCss, options);
        _baseCss = _compiler.Build(Array.Empty<string>());
        if (_baseCss.Length != 0 && _baseCss[^1] != '\n') _baseCss += "\n";
        _globalsStart = _length = _baseCss.Length;
        _legacyInlineOrder = _compiler.HasInlineCandidates;
        _removedCandidateCacheSize = _legacyInlineOrder ? int.MaxValue : 1024;
        if (baselineCandidates is not null)
        {
            var list = new List<string>();
            foreach (var c in baselineCandidates)
                if (!string.IsNullOrEmpty(c)) list.Add(c);
            if (list.Count > 0) Apply(_compiler.AddCandidates(list));
        }
    }

    /// <summary>
    /// 是否启用运行时补全。默认值：Debug 构建为 true、Release 构建为 false；可在应用启动时覆盖。
    /// </summary>
    public static bool Enabled
    {
        get => s_enabled;
        set => s_enabled = value;
    }

    /// <summary>
    /// 暂存已移除候选的数量上限（默认 1024）。超出时整批回收，0 表示不暂存；再次加入已回收的候选时按原排序重新编译。
    /// 含 <c>@source inline</c> 候选的入口默认保留旧的插入顺序与无限历史（<see cref="int.MaxValue"/>）；
    /// 显式设置有限值时，后续插入仅对动态规则计算下标，不再计入固定基线内的候选。
    /// 不限制仍生效的候选、已输出的共享主题和全局块，也不清除 <see cref="InvalidCandidates"/> 的诊断历史。
    /// </summary>
    public int RemovedCandidateCacheSize
    {
        get { lock (_gate) return _removedCandidateCacheSize; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            lock (_gate)
            {
                if (_legacyInlineOrder && value != int.MaxValue)
                {
                    _compiler.ExcludeInlineFromRuntimeSort();
                    _legacyInlineOrder = false;
                }
                _removedCandidateCacheSize = value;
                TrimRemovedCandidates();
            }
        }
    }

    /// <summary>当前完整的样式表文本（原子读取）。可以直接交给 <c>AwAUI.UI.AppStyleSheet.Update</c> 或重新解析。</summary>
    public string Css
    {
        get
        {
            var css = Volatile.Read(ref _css);
            if (css != null) return css;
            lock (_gate)
            {
                if (_css != null) return _css;
                css = _snapshot?.Value ?? string.Create(_length, this, static (buffer, runtime) => runtime.CopyCss(buffer));
                Volatile.Write(ref _css, css);
                return css;
            }
        }
    }

    /// <summary>当前 CSS 的 UTF-16 长度；即使有尚未读取的变化，也不需要拼接字符串。</summary>
    public int CssLength { get { lock (_gate) return _length; } }

    /// <summary>无法生成样式的类名（按首次出现的顺序，每个只记一次）；不会抛出异常。</summary>
    public IReadOnlyList<string> InvalidCandidates
    {
        get
        {
            lock (_gate) return _invalid.ToArray();
        }
    }

    /// <summary>
    /// 查询 <see cref="InvalidCandidates"/> 中是否已经报告过此类名，不复制历史、不触发编译或诊断。
    /// 未提交过或仅被 <see cref="TryAddCandidates"/> 忽略的类名返回 false；这不是有效性校验。
    /// </summary>
    public bool IsInvalidCandidate(string candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        lock (_gate) return _invalidSet.Contains(candidate);
    }

    /// <summary>
    /// 无法生成样式的类名被首次发现时触发（每个类名只一次）。在锁外触发，参数是运行时与类名。
    /// 应用可以把它们转发为 UI 诊断（代码 <c>AW2001</c>，见 design/12），而不是只轮询 <see cref="InvalidCandidates"/>。
    /// </summary>
    public event Action<TailwindRuntime, string>? InvalidCandidate;

    /// <summary><see cref="Css"/> 发生变化（新增规则、主题变量或 <c>@property</c> / <c>@keyframes</c>）。在锁外触发。</summary>
    public event Action<TailwindRuntime>? Changed;

    /// <summary>
    /// <see cref="Css"/> 发生变化时报告第一个可能变化的顶层规则起点（<see cref="Css"/> 中的绝对偏移）。
    /// 偏移之前的新旧文本逐字符相同，可以直接交给 <c>AppStyleSheet.Update(css, changedAt)</c> 做增量解析。
    /// 规则都在同一个 <c>@layer utilities</c> 块里，所以插入 / 移除规则时偏移就是该块的开头（解析器可继续复用层内未变的叶子规则）；
    /// 追加主题块时是原全局块起点；追加 <c>@property</c> / <c>@keyframes</c> 时是原文本末尾。在锁外、<see cref="Changed"/> 之后触发。
    /// </summary>
    public event Action<TailwindRuntime, int>? ChangedFrom;

    /// <summary>最近一次变化报告的偏移（<see cref="ChangedFrom"/> 的参数）；从未变化时为 0。</summary>
    public int LastChangeOffset => Volatile.Read(ref _lastChangedFrom);

    /// <summary>
    /// 把当前与之后的 <see cref="Css"/> 交给 <paramref name="apply"/>：立即调用一次，之后每次 <see cref="Changed"/> 再调用。
    /// 典型用法是 <c>runtime.Bind(sheet.Update)</c>，把运行时补全接到 <c>AppStyleSheet</c>；返回的令牌取消订阅。
    /// </summary>
    public IDisposable Bind(Action<string> apply)
    {
        if (apply is null) throw new ArgumentNullException(nameof(apply));
        void OnChanged(TailwindRuntime runtime) => apply(runtime.Css);
        Changed += OnChanged;
        apply(Css);
        return new Unbind(this, OnChanged);
    }

    /// <summary>
    /// 与 <see cref="Bind"/> 相同，但同时给出变化的顶层起点：典型用法是 <c>runtime.BindIncremental(sheet.Update)</c>，
    /// 把 <see cref="Css"/> 与 <see cref="ChangedFrom"/> 的偏移一起交给 <c>AppStyleSheet.Update(string, int)</c>，只重新解析变化后的尾部。
    /// 首次调用使用偏移 0（整段解析）。返回的令牌取消订阅。
    /// </summary>
    public IDisposable BindIncremental(Action<string, int> apply)
    {
        if (apply is null) throw new ArgumentNullException(nameof(apply));
        void OnChanged(TailwindRuntime runtime) => apply(runtime.Css, runtime.LastChangeOffset);
        Changed += OnChanged;
        apply(Css, 0);
        return new Unbind(this, OnChanged);
    }

    /// <summary>
    /// 按需发布不可变的分段快照与顶层变化起点。首次以 0 通知，后续随 <see cref="Changed"/> 通知。
    /// 可用 <c>runtime.BindDeferred(sheet.UpdateDeferred)</c> 合并两次读取之间的多次编辑。保留的旧快照
    /// 仅引用当时的片段，稍后读取 <c>Value</c> 不受之后的增删影响，也不会保活 Runtime。
    /// </summary>
    public IDisposable BindDeferred(Action<Lazy<string>, int> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        void OnChanged(TailwindRuntime runtime)
        {
            Lazy<string> snapshot;
            int offset;
            lock (runtime._gate)
            {
                snapshot = runtime.Capture();
                offset = runtime._lastChangedFrom;
            }
            apply(snapshot, offset);
        }
        Lazy<string> initial;
        lock (_gate)
        {
            initial = Capture();
            Changed += OnChanged;
        }
        try { apply(initial, 0); }
        catch { Changed -= OnChanged; throw; }
        return new Unbind(this, OnChanged);
    }

    // 锁内只复制不可变片段引用。多个绑定和 Css 读取共享一个快照，求值后 Lazy 释放片段数组。
    Lazy<string> Capture()
    {
        if (_snapshot != null) return _snapshot;
        if (_css != null) return _snapshot = new Lazy<string>(_css);
        var parts = new string[1 + (_hasUtilities ? _rules.Count + 2 : 0) + _themeBlocks.Count + _globalBlocks.Count];
        int i = 0;
        parts[i++] = _baseCss;
        if (_hasUtilities)
        {
            parts[i++] = UtilitiesHead;
            foreach (var rule in _rules) parts[i++] = rule.Css;
            parts[i++] = UtilitiesTail;
        }
        _themeBlocks.CopyTo(parts, i);
        _globalBlocks.CopyTo(parts, i + _themeBlocks.Count);
        return _snapshot = new Lazy<string>(() => string.Concat(parts));
    }

    sealed class Unbind : IDisposable
    {
        TailwindRuntime? _runtime;
        readonly Action<TailwindRuntime> _handler;

        public Unbind(TailwindRuntime runtime, Action<TailwindRuntime> handler)
        {
            _runtime = runtime;
            _handler = handler;
        }

        public void Dispose()
        {
            var runtime = Interlocked.Exchange(ref _runtime, null);
            if (runtime is not null) runtime.Changed -= _handler;
        }
    }

    /// <summary>
    /// 加入候选类名：只为新出现的类名生成样式。返回样式表是否发生变化；变化时更新 <see cref="Css"/> 并触发 <see cref="Changed"/>。
    /// 未知或无效的类名收集到 <see cref="InvalidCandidates"/> 并触发 <see cref="InvalidCandidate"/>，不抛出。关闭 <see cref="Enabled"/> 时直接返回 false。
    /// </summary>
    public bool AddCandidates(IEnumerable<string> candidates) =>
        AddOnly(candidates, reportInvalid: true);

    /// <summary>
    /// 与 <see cref="AddCandidates"/> 相同，但未知类名直接忽略、不记入 <see cref="InvalidCandidates"/>。
    /// 适合把扫描整棵元素树得到的混合类名（其中包含应用自定义的非 Tailwind 类）喂进来，见 <c>UIDevToolsOptions.ClassCandidates</c>。
    /// </summary>
    public bool TryAddCandidates(IEnumerable<string> candidates) =>
        AddOnly(candidates, reportInvalid: false);

    /// <summary>
    /// 移除候选类名对应的工具规则（元素树里不再出现的类名）。被移除规则按候选缓存，之后再次
    /// <see cref="AddCandidates"/> 同一个类名时，尚在缓存内的规则原位恢复，已回收的重新编译。返回样式表是否发生变化。
    /// <para>
    /// 只撤回工具规则：已经追加的主题变量与 <c>@property</c> / <c>@keyframes</c> 保持不动（它们是共享的，
    /// 可能还被其他类使用，而且按 v4 的层序必须留在原处）。从未加入过或无效的类名不做事。
    /// </para>
    /// </summary>
    public bool RemoveCandidates(IEnumerable<string> candidates) =>
        ChangeCandidates(null, candidates ?? throw new ArgumentNullException(nameof(candidates)), reportInvalid: false);

    /// <summary>
    /// 合并一次更新中的新增与撤回（例如帧末的类名差集），最多发布一份新文本和一对变化事件。
    /// 同时出现在两个集合中的类名按新增处理。<paramref name="reportInvalid"/> 为 false 时忽略未知类名。
    /// </summary>
    public bool UpdateCandidates(IEnumerable<string> added, IEnumerable<string> removed, bool reportInvalid = true) =>
        ChangeCandidates(added ?? throw new ArgumentNullException(nameof(added)),
            removed ?? throw new ArgumentNullException(nameof(removed)), reportInvalid);

    bool IsActive(string candidate) => _compiler.HasCompiledCandidate(candidate) && !_removed.ContainsKey(candidate);

    // 单独保留只增不减的入口，让 NativeAOT 能在这种应用中裁掉撤回、压实和缓存回收路径。
    bool AddOnly(IEnumerable<string> candidates, bool reportInvalid)
    {
        if (candidates is null) throw new ArgumentNullException(nameof(candidates));
        if (!s_enabled) return false;
        int from;
        List<string>? invalid;
        lock (_gate)
        {
            var batch = CollectAdditions(candidates, null, reportInvalid);
            invalid = batch.Invalid;
            _dirtyFrom = int.MaxValue;
            from = Activate(batch.Fresh, batch.Seen) ? Publish() : -1;
        }
        return Notify(invalid, from);
    }

    bool ChangeCandidates(IEnumerable<string>? added, IEnumerable<string> removed, bool reportInvalid)
    {
        if (!s_enabled) return false;
        int from = -1;
        List<string>? invalid;
        lock (_gate)
        {
            // 先枚举完两侧再撤回文本；迭代器抛错不能留下已撤回但尚未发布的半份样式表。
            HashSet<string>? pending = null;
            foreach (var c in removed)
                if (!string.IsNullOrEmpty(c) && IsActive(c)) (pending ??= new(StringComparer.Ordinal)).Add(c);
            var batch = CollectAdditions(added, pending, reportInvalid);
            invalid = batch.Invalid;
            _dirtyFrom = int.MaxValue;
            bool changed = pending is { Count: > 0 } && Deactivate(pending);
            changed |= Activate(batch.Fresh, batch.Seen);
            if (changed)
            {
                TrimRemovedCandidates();
                from = Publish();
            }
        }
        return Notify(invalid, from);
    }

    (List<string>? Fresh, List<string>? Invalid, HashSet<string>? Seen) CollectAdditions(IEnumerable<string>? added, HashSet<string>? pending, bool reportInvalid)
    {
        List<string>? invalid = null;
        List<string>? fresh = null;
        HashSet<string>? seen = null;
        if (added is string[] array)
        {
            // Split / 构建期基线常直接传数组。全为活动类时连枚举器和去重集合也不分配。
            foreach (var c in array) Collect(c);
        }
        else if (added != null)
        {
            foreach (var c in added) Collect(c);
        }

        void Collect(string c)
        {
            if (string.IsNullOrEmpty(c)) return;
            pending?.Remove(c);
            if (IsActive(c) || _invalidSet.Contains(c)) return;
            if (!(seen ??= new(StringComparer.Ordinal)).Add(c)) return;
            if (!c.StartsWith("--", StringComparison.Ordinal) && !_removed.ContainsKey(c) && !_compiler.IsValidCandidate(c))
            {
                if (reportInvalid) (invalid ??= new()).Add(c);
                return;
            }
            (fresh ??= new()).Add(c);
        }

        if (invalid != null)
            foreach (var c in invalid)
                if (_invalidSet.Add(c)) _invalid.Add(c);

        return (fresh, invalid, seen);
    }

    bool Activate(List<string>? fresh, HashSet<string>? seen)
    {
        if (fresh == null) return false;
        // 大批恢复按槽位顺序合并一次。恢复和新编译分开，避免新规则移动旧槽位。
        bool restoredBatch = fresh.Count >= 16 && _removed.Count >= 16 && RestoreBatch(fresh, seen!);
        bool changed = false;
        // 就地筛掉可以直接恢复的候选，避免第二份临时列表。
        int count = 0;
        for (int i = 0; i < fresh.Count; i++)
        {
            string c = fresh[i];
            if (!_removed.Remove(c, out var cached))
            {
                fresh[count++] = c;
                continue;
            }
            if (!restoredBatch) RestoreCandidate(c, cached);
            changed = true;
        }
        if (count > 0)
        {
            fresh.RemoveRange(count, fresh.Count - count);
            var delta = _compiler.AddCandidates(fresh);
            if (!delta.IsEmpty)
            {
                Apply(delta);
                changed = true;
            }
        }
        return changed;
    }

    int Publish()
    {
        int from = _dirtyFrom == int.MaxValue ? 0 : _dirtyFrom;
        Volatile.Write(ref _lastChangedFrom, from);
        _snapshot = null;
        Volatile.Write(ref _css, null);
        return from;
    }

    bool Notify(List<string>? invalid, int from)
    {
        if (invalid != null)
            foreach (var c in invalid) InvalidCandidate?.Invoke(this, c);
        if (from >= 0)
        {
            Changed?.Invoke(this);
            ChangedFrom?.Invoke(this, from);
        }
        return from >= 0;
    }

    bool Deactivate(HashSet<string> pending)
    {
        // 一次顺序扫描，按原顺序缓存同一候选的多条规则。
        int shift = 0;
        for (int i = 0; i < _rules.Count; i++)
        {
            var rule = _rules[i];
            if (rule.Css.Length == 0 || !pending.Contains(rule.Candidate)) continue;
            if (!_removed.TryGetValue(rule.Candidate, out var cached))
                _removed.Add(rule.Candidate, cached = new(1));
            cached.Add(rule);
            shift += rule.Css.Length;
            // 负下标专指撤回的槽位，不能和优化后本就为空的同名规则混淆。
            _rules[i] = new TailwindGeneratedRule(rule.Candidate, "", -1);
        }
        if (shift == 0) return false;
        AdjustUtilities(-shift);
        return true;
    }

    void Apply(TailwindDelta delta)
    {
        foreach (var rule in delta.Rules)
        {
            int index = rule.Index;
            if (index < 0) index = 0;
            else if (index > _rules.Count) index = _rules.Count;
            InsertRule(index, rule);
        }
        if (delta.ThemeCss.Length > 0)
        {
            string block = ThemeBlock(delta.ThemeCss);
            MarkDirty(_globalsStart);
            _length += block.Length;
            _globalsStart += block.Length;
            _themeBlocks.Add(block);
        }
        if (delta.GlobalCss.Length > 0)
        {
            string block = GlobalBlock(delta.GlobalCss);
            MarkDirty(_length);
            _length += block.Length;
            _globalBlocks.Add(block);
        }
    }

    /// <summary>记录本次修改中可能变化的最早顶层位置（只在小值上更新）。</summary>
    void MarkDirty(int offset)
    {
        if (offset >= 0 && offset < _dirtyFrom) _dirtyFrom = offset;
    }

    void AdjustUtilities(int delta)
    {
        MarkDirty(_baseCss.Length);
        _globalsStart += delta;
        _length += delta;
    }

    void InsertRule(int index, TailwindGeneratedRule rule)
    {
        int added = rule.Css.Length;
        if (!_hasUtilities)
        {
            _hasUtilities = true;
            added += UtilitiesHead.Length + UtilitiesTail.Length;
        }
        _rules.Insert(index, rule);
        AdjustUtilities(added);
    }

    bool RestoreBatch(List<string> fresh, HashSet<string> seen)
    {
        // 仅在确有足够多缓存命中时走批量路径。保留未命中的相对顺序。
        int hits = 0;
        foreach (string name in fresh)
            if (_removed.ContainsKey(name)) hits++;
        if (hits < 16) return false;

        // 复用本批去重集合，不再复制一份撤回字典。seen 中可能含无效类，但它们不会有空槽。
        // 撤回时按顺序记录，倒序从尾部取，保留同一候选的多条规则和原本就是空的规则。
        int added = 0;
        for (int i = _rules.Count - 1; i >= 0; i--)
        {
            var rule = _rules[i];
            if (rule.Index >= 0 || !seen.Contains(rule.Candidate)) continue;
            var cached = _removed[rule.Candidate];
            int last = cached.Count - 1;
            _rules[i] = cached[last];
            added += _rules[i].Css.Length;
            cached.RemoveAt(last);
        }
        AdjustUtilities(added);
        return true;
    }

    /// <summary>把候选的规则文本放回它原来占据的空槽位（顺序因此与移除前完全一致）。</summary>
    void RestoreCandidate(string candidate, List<TailwindGeneratedRule> cached)
    {
        int k = 0;
        for (int i = 0; i < _rules.Count && k < cached.Count; i++)
        {
            if (_rules[i].Index >= 0 || !string.Equals(_rules[i].Candidate, candidate, StringComparison.Ordinal))
                continue;
            _rules[i] = cached[k++];
            AdjustUtilities(_rules[i].Css.Length);
        }
    }

    // 只压实索引，不重建入口或改写 CSS。即使所有槽位都回收，已输出的空 utilities 层仍然存在。
    void TrimRemovedCandidates()
    {
        if (_removed.Count <= _removedCandidateCacheSize) return;
        _compiler.ForgetRemovedCandidates(_removed.Keys);
        int kept = 0;
        for (int i = 0; i < _rules.Count; i++)
        {
            if (_removed.ContainsKey(_rules[i].Candidate)) continue;
            _rules[kept++] = _rules[i];
        }
        _rules.RemoveRange(kept, _rules.Count - kept);
        _removed.Clear();
        // 极大单批撤销后归还高水位容量，普通批次保留缓冲区供复用。
        if (_rules.Capacity > 4096 && _rules.Capacity / 4 > kept)
        {
            _rules.TrimExcess();
            _removed.TrimExcess();
        }
    }

    // 无延迟订阅时，首次读取直接写入最终字符串，不创建片段数组或中间 StringBuilder。
    void CopyCss(Span<char> buffer)
    {
        static void Write(ref Span<char> destination, string part)
        {
            part.AsSpan().CopyTo(destination);
            destination = destination.Slice(part.Length);
        }
        Write(ref buffer, _baseCss);
        if (_hasUtilities)
        {
            Write(ref buffer, UtilitiesHead);
            foreach (var rule in _rules) Write(ref buffer, rule.Css);
            Write(ref buffer, UtilitiesTail);
        }
        foreach (var block in _themeBlocks) Write(ref buffer, block);
        foreach (var block in _globalBlocks) Write(ref buffer, block);
    }

    /// <summary>从当前规则与块列表重新拼出整份文本（独立的参考实现，测试用它校验增量组合）。</summary>
    internal string Recompose()
    {
        lock (_gate)
        {
            var sb = new StringBuilder(_baseCss.Length + _rules.Count * 96 + 256);
            sb.Append(_baseCss);
            if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n');
            if (_hasUtilities)
            {
                sb.Append("@layer utilities {\n");
                foreach (var rule in _rules) sb.Append(rule.Css);
                sb.Append("}\n");
            }
            foreach (var theme in _themeBlocks) sb.Append(theme);
            foreach (var global in _globalBlocks) sb.Append(global);
            return sb.ToString();
        }
    }

    static string ThemeBlock(string theme)
    {
        var sb = new StringBuilder(theme.Length + 32);
        sb.Append("@layer theme {\n").Append(theme);
        if (theme.Length > 0 && theme[theme.Length - 1] != '\n') sb.Append('\n');
        sb.Append("}\n");
        return sb.ToString();
    }

    static string GlobalBlock(string global)
    {
        var sb = new StringBuilder(global.Length + 2).Append(global);
        if (global.Length > 0 && global[global.Length - 1] != '\n') sb.Append('\n');
        return sb.ToString();
    }
}
