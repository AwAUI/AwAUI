using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Values;

namespace AwAUI.UI;

// CSS 计数器（CSS Lists 3 §4）。
//
// 计数器的值取决于文档顺序：元素从父元素与前一个兄弟继承计数器集合，值取自树序中紧邻的前一个元素。它们不能进入计算样式——
// 计算样式按（匹配结果, 父样式）在元素之间共享（StyleEngine.MatchedCache），而同构的列表项正是共享的典型。所以计算样式只携带
// counter-reset / counter-increment / counter-set 的声明值，计数器的值在样式阶段末尾按树序单独求出：
//
//   - 参与计数器的元素（自身有计数器属性或是 display: list-item，或者它的 ::before / ::after / ::marker 用到计数器）登记在
//     _counterNodes 中；样式阶段在元素样式变化时维护登记，并在计数器输入变化时置 _countersDirty。
//   - 结构变化：移除或移动的子树含登记元素（上一次遍历的标记）时置脏；新插入的元素由样式阶段登记（预先有样式的子树当场扫描）。
//   - 求值：先把登记元素及其祖先标记为本世代，然后只沿标记的子树按树序遍历（::marker、::before、子元素、::after），
//     用「名称 → 计数器栈」与「父元素的作用域帧」实现作用域：元素实例化的计数器在其父元素的子树结束时出栈，
//     因此对后面的兄弟及其后代可见；前一个兄弟（或自身）创建的同名计数器被新的实例替换而不是嵌套。
//   - 生成文字（content 中的 counter() / counters()、列表标记）与上次不同时才标脏原始元素，后续兄弟与其后代的值因此总是正确。
public sealed partial class RenderPipeline
{
    /// <summary>计数器的一个实例（CSS Lists 3 §4.4 的 counter）。</summary>
    sealed class CounterInstance
    {
        public string Name = "";
        public int Value;
        public bool Reversed;

        /// <summary>创建者在树中的父节点（伪元素的父节点是原始元素）：同一父节点下后创建的同名计数器替换它。</summary>
        public Element? ScopeParent;

        /// <summary>已被同级的新实例替换（出栈时跳过）。</summary>
        public bool Removed;
    }

    /// <summary>参与计数器的元素（见文件头）。</summary>
    readonly HashSet<Element> _counterNodes = new();
    readonly List<Element> _counterStale = new();
    bool _countersDirty;

    /// <summary>当前的标记世代（<see cref="RenderBox.CounterMark"/>）；0 保留为「未标记」。</summary>
    int _counterEpoch = 1;

    readonly Dictionary<string, List<CounterInstance>> _counterStacks = new(StringComparer.Ordinal);
    readonly List<List<CounterInstance>> _counterFrames = new();
    readonly Stack<List<CounterInstance>> _counterFramePool = new();
    readonly Stack<(Element Element, int Index)> _counterWalk = new();

    /// <summary>参与计数器的元素数（测试用）。</summary>
    internal int CounterNodeCount => _counterNodes.Count;

    /// <summary>计数器求值的次数（测试用：没有相关变化的帧不求值）。</summary>
    internal int CounterEvaluations { get; private set; }

    // ------------------------------------------------------------ 登记与失效

    static bool HasCounterOps(ComputedStyle? s) =>
        s is not null && (!s.CounterReset.IsNone || !s.CounterIncrement.IsNone || !s.CounterSet.IsNone);

    static bool SameCounterOps(ComputedStyle a, ComputedStyle b) =>
        Equals(a.CounterReset, b.CounterReset) && Equals(a.CounterIncrement, b.CounterIncrement) && Equals(a.CounterSet, b.CounterSet);

    /// <summary>伪元素是否参与计数器（content 用到计数器，或有计数器属性）。</summary>
    static bool PseudoUsesCounters(GeneratedContentElement? g) => g is not null && (g.UsesCounters || HasCounterOps(g.Render?.Style));

    /// <summary>元素（连同其伪元素）当前是否参与计数器。</summary>
    bool IsCounterNode(Element e, RenderBox box)
    {
        var s = box.Style;
        if (s is null) return false;
        if (s.Display == CssDisplay.ListItem || HasCounterOps(s)) return true;
        if (_generated.Count == 0 && _markers.Count == 0) return false;
        var view = box.GetView(this);
        return view.Marker is not null || PseudoUsesCounters(view.Before) || PseudoUsesCounters(view.After);
    }

    /// <summary>样式阶段重算了 <paramref name="e"/>（及其伪元素）之后：维护登记，计数器输入变化时置脏。</summary>
    void UpdateCounterMembership(Element e, RenderBox box, ComputedStyle? old)
    {
        var s = box.Style;
        if (s is null || e.IsTextNode) return;
        bool now = IsCounterNode(e, box);
        bool was = _counterNodes.Contains(e);
        if (now != was)
        {
            if (now) _counterNodes.Add(e);
            else _counterNodes.Remove(e);
            _countersDirty = true;
            return;
        }
        if (old is null || ReferenceEquals(old, s)) return;
        // 子树中有计数器的元素切换 display: none（不生成盒的元素与其后代不参与计数器）
        if (old.Display != s.Display && (now || box.CounterMark == _counterEpoch)) _countersDirty = true;
        else if (now && (!SameCounterOps(old, s) || old.ListStyleType != s.ListStyleType)) _countersDirty = true;
    }

    CssCounterStyleRegistry? _counterStylesSeen;

    /// <summary>
    /// 全局样式输入变化后（样式表增删、环境变化）：<c>@counter-style</c> 的定义可能变了（换了注册表实例，或 <c>@media</c> 中的定义
    /// 随环境生效 / 失效），计数器文字需要重新生成。
    /// </summary>
    void CounterStylesMayHaveChanged()
    {
        var styles = _engine.CounterStyles;
        if (ReferenceEquals(styles, _counterStylesSeen) && !styles.HasDefinedStyles) return;
        _counterStylesSeen = styles;
        if (_counterNodes.Count > 0) _countersDirty = true;
    }

    /// <summary>子树插入、移除或移动（元素树观察者）。</summary>
    void OnCounterStructureChanged(Element child, bool inserted)
    {
        if (child.IsTextNode) return;
        if (!inserted)
        {
            // 上一次遍历标记过的子树（含参与计数器的元素）离开或移动：其后的兄弟与它们的后代要重算
            if (child.Render is { } b && b.CounterMark == _counterEpoch) _countersDirty = true;
            return;
        }
        // 新元素还没有样式，由样式阶段登记；预先有样式的子树（重新插入）不一定会被重算，在这里扫描登记
        if (child.Render?.Style is null) return;
        var stack = _counterWalk;
        stack.Clear();
        stack.Push((child, 0));
        while (stack.Count > 0)
        {
            var x = stack.Pop().Element;
            if (x.IsTextNode || x.Render is not { } xb) continue;
            if (IsCounterNode(x, xb) && _counterNodes.Add(x)) _countersDirty = true;
            var ch = x.Children;
            for (int i = 0; i < ch.Count; i++) stack.Push((ch[i], 0));
        }
    }

    // ------------------------------------------------------------ 求值

    /// <summary>样式阶段末尾：有相关变化时按树序求出计数器，更新用到它们的生成文字与列表标记。</summary>
    void EvaluateCounters()
    {
        if (!_countersDirty) return;
        _countersDirty = false;
        if (_root is null) return;
        var rootEl = _root.RootElement;
        CounterEvaluations++;
        if (++_counterEpoch == 0) _counterEpoch = 1;
        int epoch = _counterEpoch;

        // 标记：登记元素与其祖先（遍历只进入标记的子树）；顺便清理已离开树的登记
        foreach (var n in _counterNodes)
        {
            if (!n.IsAttached || !ReferenceEquals(n.Root, _root))
            {
                _counterStale.Add(n);
                continue;
            }
            for (var x = n; x is not null; x = x.Parent)
            {
                var b = RenderBox.Get(x);
                if (b.CounterMark == epoch) break;
                b.CounterMark = epoch;
            }
        }
        foreach (var n in _counterStale) _counterNodes.Remove(n);
        _counterStale.Clear();
        if (_counterNodes.Count == 0) return;

        _counterStacks.Clear();
        _counterFrames.Clear();
        _counterFrames.Add(RentCounterFrame());
        var walk = _counterWalk;
        walk.Clear();
        if (RenderBox.Get(rootEl).CounterMark == epoch) walk.Push((rootEl, -1));
        while (walk.Count > 0)
        {
            var (e, index) = walk.Pop();
            var box = RenderBox.Get(e);
            if (index < 0)
            {
                var s = box.Style;
                // 不生成盒的元素（display: none）与其后代不参与计数器（CSS Lists 3 §4.4）
                if (s is null || s.Display == CssDisplay.None) continue;
                ApplyCounterOps(e, s, s.Display == CssDisplay.ListItem, e.Parent);
                _counterFrames.Add(RentCounterFrame());
                if (_generated.Count > 0 || _markers.Count > 0)
                {
                    var view = box.GetView(this);
                    // ::marker 在 ::before 之前（CSS Lists 3 §3）；伪元素是原始元素的子节点
                    if (view.Marker is { } marker) EvaluateMarker(e, s, marker);
                    if (view.Before is { } before) EvaluatePseudo(e, before);
                }
                walk.Push((e, 0));
                continue;
            }
            var ch = e.Children;
            int i = index;
            while (i < ch.Count && (ch[i].IsTextNode || ch[i].Render is not { } cb || cb.CounterMark != epoch)) i++;
            if (i < ch.Count)
            {
                walk.Push((e, i + 1));
                walk.Push((ch[i], -1));
                continue;
            }
            if (_generated.Count > 0 && box.GetView(this).After is { } after) EvaluatePseudo(e, after);
            PopCounterFrame();
        }
        while (_counterFrames.Count > 0) PopCounterFrame();
        _counterStacks.Clear();
    }

    List<CounterInstance> RentCounterFrame() => _counterFramePool.Count > 0 ? _counterFramePool.Pop() : new List<CounterInstance>();

    /// <summary>父节点的子树结束：它的子节点实例化的计数器出栈。</summary>
    void PopCounterFrame()
    {
        var frame = _counterFrames[_counterFrames.Count - 1];
        _counterFrames.RemoveAt(_counterFrames.Count - 1);
        for (int i = frame.Count - 1; i >= 0; i--)
        {
            var c = frame[i];
            if (c.Removed || !_counterStacks.TryGetValue(c.Name, out var list)) continue;
            int at = list.LastIndexOf(c);
            if (at >= 0) list.RemoveAt(at);
        }
        frame.Clear();
        _counterFramePool.Push(frame);
    }

    CounterInstance? Innermost(string name) =>
        _counterStacks.TryGetValue(name, out var list) && list.Count > 0 ? list[list.Count - 1] : null;

    /// <summary>在 <paramref name="scopeParent"/> 的子节点上实例化计数器（CSS Lists 3 §4.4.1「instantiate a counter」）。</summary>
    CounterInstance Instantiate(string name, int value, bool reversed, Element? scopeParent)
    {
        if (!_counterStacks.TryGetValue(name, out var list)) _counterStacks[name] = list = new List<CounterInstance>();
        // 最内层的同名计数器由前一个兄弟（或节点自身）创建：替换它，而不是嵌套
        if (list.Count > 0 && ReferenceEquals(list[list.Count - 1].ScopeParent, scopeParent))
        {
            list[list.Count - 1].Removed = true;
            list.RemoveAt(list.Count - 1);
        }
        var c = new CounterInstance { Name = name, Value = value, Reversed = reversed, ScopeParent = scopeParent };
        list.Add(c);
        // 作用域到父节点的子树结束：记在当前（父节点的）帧上
        _counterFrames[_counterFrames.Count - 1].Add(c);
        return c;
    }

    static int Saturate(long v) => v > int.MaxValue ? int.MaxValue : v < int.MinValue ? int.MinValue : (int)v;

    /// <summary>节点自身的计数器操作：先 reset，再 increment（含 list-item 的隐式递增），最后 set（CSS Lists 3 §4.4）。</summary>
    void ApplyCounterOps(Element node, ComputedStyle s, bool listItem, Element? scopeParent)
    {
        var reset = s.CounterReset;
        for (int i = 0; i < reset.Count; i++)
        {
            if (reset.IsShadowed(i)) continue;
            var op = reset.Items[i];
            int value = op.HasValue ? op.Value : node is GeneratedContentElement ? 0 : ReversedStart(node, op.Name);
            Instantiate(op.Name, value, op.IsReversed, scopeParent);
        }
        var inc = s.CounterIncrement;
        for (int i = 0; i < inc.Count; i++)
        {
            if (inc.IsShadowed(i)) continue;
            var op = inc.Items[i];
            var c = Innermost(op.Name) ?? Instantiate(op.Name, 0, false, scopeParent);
            c.Value = Saturate((long)c.Value + op.Value);
        }
        // display: list-item 隐式递增 list-item（counter-increment 显式提到它时除外）；反向计数器递减（CSS Lists 3 §4.6）
        if (listItem && !inc.TryGet(ListItemCounter, out _))
        {
            var c = Innermost(ListItemCounter) ?? Instantiate(ListItemCounter, 0, false, scopeParent);
            c.Value = Saturate((long)c.Value + (c.Reversed ? -1 : 1));
        }
        var set = s.CounterSet;
        for (int i = 0; i < set.Count; i++)
        {
            if (set.IsShadowed(i)) continue;
            var op = set.Items[i];
            var c = Innermost(op.Name) ?? Instantiate(op.Name, 0, false, scopeParent);
            c.Value = op.Value;
        }
    }

    /// <summary>列表项的隐式计数器名。</summary>
    internal const string ListItemCounter = "list-item";

    // ------------------------------------------------------------ 生成文字

    Element? _counterUser;

    Func<CssContentItem, string>? _counterResolver;

    /// <summary><c>counter()</c> / <c>counters()</c> 的文字：没有同名计数器时在使用它的伪元素上实例化一个值为 0 的计数器。</summary>
    string ResolveCounterItem(CssContentItem item)
    {
        var name = item.Text ?? "";
        if (!_counterStacks.TryGetValue(name, out var list) || list.Count == 0)
            Instantiate(name, 0, false, _counterUser);
        list = _counterStacks[name];
        var styles = _engine.CounterStyles;
        if (item.Kind == CssContentItemKind.Counter) return styles.Format(list[list.Count - 1].Value, item.CounterStyle);
        if (list.Count == 1) return styles.Format(list[0].Value, item.CounterStyle);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(item.Separator);
            sb.Append(styles.Format(list[i].Value, item.CounterStyle));
            if (sb.Length > MaxGeneratedText) break;
        }
        return sb.ToString();
    }

    string CounterContentText(Element originating, ComputedStyle ps)
    {
        _counterUser = originating;
        _counterResolver ??= ResolveCounterItem;
        var text = ContentText(ps.Content, ps, _counterResolver);
        _counterUser = null;
        return text.Length > MaxGeneratedText ? text.Substring(0, MaxGeneratedText) : text;
    }

    /// <summary>::before / ::after：先执行伪元素自己的计数器操作，再求出用到计数器的文字。</summary>
    void EvaluatePseudo(Element e, GeneratedContentElement g)
    {
        if (g.Render?.Style is not { } ps) return;
        if (HasCounterOps(ps)) ApplyCounterOps(g, ps, false, e);
        if (g.UsesCounters) SetGeneratedText(e, g, CounterContentText(e, ps));
    }

    /// <summary>
    /// 列表项的标记：<c>::marker</c> 的 content 为列表时按 content 求值，<c>normal</c> 时按 <c>list-style-type</c> 表示
    /// list-item 计数器（CSS Lists 3 §3.2）。
    /// </summary>
    void EvaluateMarker(Element e, ComputedStyle style, GeneratedContentElement m)
    {
        if (m.Render?.Style is not { } ms) return;
        string text;
        byte symbol = 0;
        if (ms.Content.Kind == CssContentKind.List) text = CounterContentText(e, ms);
        else
        {
            int value = Innermost(ListItemCounter)?.Value ?? 0;
            text = _engine.CounterStyles.MarkerText(style.ListStyleType, value) ?? "";
            if (style.ListStyleType.CounterStyle is { } cs)
                symbol = Css.Syntax.CssSerializer.ToAsciiLower(cs) switch { "disc" => 1, "circle" => 2, "square" => 3, _ => 0 };
        }
        if (m.Symbol != symbol)
        {
            m.Symbol = symbol;
            m.PaintDirty = true;
            MarkerChanged(e, m);
        }
        SetGeneratedText(e, m, text);
    }

    /// <summary>生成文字变化：标脏原始元素（经布局阶段重建段落），inside 标记还要标脏承载它的段落。</summary>
    void SetGeneratedText(Element e, GeneratedContentElement g, string text)
    {
        if (string.Equals(g.Text, text, StringComparison.Ordinal)) return;
        g.Text = text;
        g.LayoutDirty = true;
        e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        if (g.Kind == Css.Selectors.PseudoElementKind.Marker) MarkerChanged(e, g);
        if (g.Render is { HasBox: true } gb)
        {
            DamageBox(gb);
            InvalidateCache(gb);
        }
    }

    // ------------------------------------------------------------ 反向计数器

    enum ReversedScanResult : byte { Continue, Shadowed, Abort }

    string _scanName = "";
    long _scanNum;
    bool _scanFirst;

    /// <summary>
    /// 不带初始值的 <c>reversed(name)</c>（CSS Lists 3 §4.4.2）：按树序遍历该计数器作用域内递增或设置它的元素，
    /// 初始值 = 各增量取反之和再加上第一个增量取反（使第一项的值等于项数）；遇到 counter-set 时加上其值并停止。
    /// 被嵌套的同名 counter-reset 遮蔽的部分不计入。
    /// </summary>
    int ReversedStart(Element creator, string name)
    {
        _scanName = name;
        _scanNum = 0;
        _scanFirst = true;
        var s = creator.Render?.Style;
        if (s is not null && ScanOps(s, s.Display == CssDisplay.ListItem, creator: true) == ReversedScanResult.Abort) return Saturate(_scanNum);
        if (ScanChildren(creator) == ReversedScanResult.Abort) return Saturate(_scanNum);
        // 后面的兄弟及其后代，以及父元素的 ::after（父元素的最后一个子节点）
        if (creator.Parent is { } parent)
        {
            var ch = parent.Children;
            int at = 0;
            while (at < ch.Count && !ReferenceEquals(ch[at], creator)) at++;
            bool shadowed = false;
            for (int i = at + 1; i < ch.Count && !shadowed; i++)
            {
                var r = ScanElement(ch[i]);
                if (r == ReversedScanResult.Abort) return Saturate(_scanNum);
                shadowed = r == ReversedScanResult.Shadowed;
            }
            if (!shadowed && _generated.Count > 0 && parent.Render?.GetView(this).After?.Render?.Style is { } ps)
                ScanOps(ps, false, creator: false);
        }
        return Saturate(_scanNum);
    }

    ReversedScanResult ScanOps(ComputedStyle s, bool listItem, bool creator)
    {
        var name = _scanName;
        if (!creator && s.CounterReset.TryGet(name, out _)) return ReversedScanResult.Shadowed;
        bool hasInc = s.CounterIncrement.TryGet(name, out var incOp);
        long inc = hasInc ? incOp.Value : 0;
        // 列表项的隐式递增：作用域内最内层的 list-item 就是这个反向计数器，增量为 -1
        if (!hasInc && listItem && name == ListItemCounter)
        {
            hasInc = true;
            inc = -1;
        }
        bool hasSet = s.CounterSet.TryGet(name, out var setOp);
        if (!hasInc && !hasSet) return ReversedScanResult.Continue;
        if (_scanFirst) _scanNum -= inc;
        if (hasSet)
        {
            _scanNum += setOp.Value;
            return ReversedScanResult.Abort;
        }
        _scanNum -= inc;
        _scanFirst = false;
        return ReversedScanResult.Continue;
    }

    /// <summary>扫描一个元素：自身的操作，然后它的伪元素与子元素。返回 Shadowed 表示它重置了同名计数器（它与后面的兄弟被遮蔽）。</summary>
    ReversedScanResult ScanElement(Element el)
    {
        if (el.IsTextNode || el.Render is not { } b || b.CounterMark != _counterEpoch || b.Style is not { } s || s.Display == CssDisplay.None)
            return ReversedScanResult.Continue;
        var r = ScanOps(s, s.Display == CssDisplay.ListItem, creator: false);
        if (r != ReversedScanResult.Continue) return r;
        return ScanChildren(el) == ReversedScanResult.Abort ? ReversedScanResult.Abort : ReversedScanResult.Continue;
    }

    /// <summary>扫描元素的子节点（::before、子元素、::after）；遮蔽只截断这一层兄弟列表。</summary>
    ReversedScanResult ScanChildren(Element el)
    {
        if (!StackGuard.HasSufficientStack()) return ReversedScanResult.Continue;
        var view = _generated.Count > 0 ? el.Render?.GetView(this) : null;
        if (view?.Before?.Render?.Style is { } bs)
        {
            var r = ScanOps(bs, false, creator: false);
            if (r == ReversedScanResult.Abort) return r;
            if (r == ReversedScanResult.Shadowed) return ReversedScanResult.Continue;
        }
        var ch = el.Children;
        for (int i = 0; i < ch.Count; i++)
        {
            var r = ScanElement(ch[i]);
            if (r == ReversedScanResult.Abort) return r;
            if (r == ReversedScanResult.Shadowed) return ReversedScanResult.Continue;
        }
        if (view?.After?.Render?.Style is { } afs && ScanOps(afs, false, creator: false) == ReversedScanResult.Abort) return ReversedScanResult.Abort;
        return ReversedScanResult.Continue;
    }
}
