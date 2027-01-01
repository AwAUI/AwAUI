using System;
using System.Collections.Generic;

namespace AwAUI.UI;

/// <summary>
/// 焦点管理：唯一的焦点元素、<c>:focus</c> / <c>:focus-visible</c> / <c>:focus-within</c> 维护、Tab 顺序与焦点事件。
/// <para>
/// Tab 顺序：可聚焦且 TabIndex ≥ 0 的元素；TabIndex &gt; 0 的按值升序排在前面（同值按树序），其后是 TabIndex = 0 或默认可聚焦
/// （按钮、输入框）的元素按树序；首尾循环。
/// </para>
/// <para>
/// focus-visible 启发式（与浏览器一致）：键盘导航获得的焦点总是可见；指针获得的焦点不可见（文本输入框除外）；
/// 程序聚焦跟随最近一次交互方式（初始视为键盘）。
/// </para>
/// <para>事件顺序：旧焦点 <c>blur</c> → <c>focusout</c>（输入框内容有变化时其后 <c>change</c>）→ 新焦点 <c>focus</c> → <c>focusin</c>。</para>
/// </summary>
public sealed partial class FocusManager
{
    readonly UIRoot _root;
    Element? _focused;
    Element? _removedFocus;
    Element? _disabledFocus;
    Stack<Element>? _tabStack;

    internal FocusManager(UIRoot root) => _root = root;

    /// <summary>当前焦点元素。</summary>
    public Element? FocusedElement => _focused;

    /// <summary>最近一次交互是否来自键盘（决定程序聚焦的 focus-visible）。</summary>
    public bool LastInteractionWasKeyboard { get; set; } = true;

    /// <summary>
    /// 焦点变化之后（<c>focus</c> / <c>focusin</c> 派发完毕，或焦点被清除）在根级报告：旧焦点、新焦点与来源。
    /// DismissableLayer 据此判断焦点移出、FocusScope 据此把焦点拉回作用域。焦点元素所在子树被移除时在提交阶段之后报告
    /// （<see cref="FocusChangedEventArgs.ElementRemoved"/>）。处理器中可以再次移动焦点。
    /// </summary>
    public event Action<FocusChangedEventArgs>? FocusChanged;

    /// <summary>聚焦 <paramref name="element"/>；不可聚焦（未挂载、禁用、没有 TabIndex 且非默认可聚焦）时返回 false。</summary>
    public bool Focus(Element element, FocusOrigin origin = FocusOrigin.Programmatic)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        // 程序聚焦也会派发事件：处理器中未被错误边界捕获的异常在本调用结束时抛出（与其他派发入口一致）
        _root.BeginDispatch();
        try
        {
            return FocusCore(element, origin);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    /// <summary>
    /// 按选项聚焦（见 <see cref="FocusOptions"/>）：<see cref="FocusOptions.PreventScroll"/> 时不滚动到可见；<see cref="FocusOptions.SelectText"/>
    /// 时聚焦输入框后全选；<see cref="FocusOptions.FocusVisible"/> 覆盖 <c>:focus-visible</c> 的启发式。
    /// </summary>
    public bool Focus(Element element, FocusOptions options)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        options ??= FocusOptions.Default;
        _root.BeginDispatch();
        bool savedPrevent = _root.Input.PreventRevealOnFocus;
        try
        {
            if (options.PreventScroll) _root.Input.PreventRevealOnFocus = true;
            bool ok = FocusCore(element, options.Origin);
            if (ok && ReferenceEquals(_focused, element))
            {
                if (options.FocusVisible is bool v) element.SetState(PseudoStates.FocusVisible, v);
                if (options.SelectText && element is InputElement input) input.SelectAll();
            }
            return ok;
        }
        finally
        {
            _root.Input.PreventRevealOnFocus = savedPrevent;
            _root.EndDispatch();
        }
    }

    bool FocusCore(Element element, FocusOrigin origin)
    {
        if (!ReferenceEquals(element.Root, _root) || !element.IsFocusable) return false;
        bool visible = origin switch
        {
            FocusOrigin.Keyboard => true,
            FocusOrigin.Pointer => element is InputElement,
            _ => LastInteractionWasKeyboard || element is InputElement,
        };
        if (ReferenceEquals(_focused, element))
        {
            if (origin == FocusOrigin.Keyboard) element.SetState(PseudoStates.FocusVisible, true);
            return true;
        }

        var old = _focused;
        if (old is not null)
        {
            _focused = null;
            old.SetState(PseudoStates.Focus | PseudoStates.FocusVisible, false);
            _root.Input.OnFocusLeaving(old);
            UpdateFocusWithin(old, element);
            FireBlur(old, element, origin);
            // 处理器可能已经移动了焦点或移除了目标
            if (_focused is not null || !element.IsFocusable || !ReferenceEquals(element.Root, _root))
            {
                UpdateFocusWithin(element, null);
                if (_focused is not null) UpdateFocusWithin(null, _focused);
                return ReferenceEquals(_focused, element);
            }
        }
        else
        {
            UpdateFocusWithin(null, element);
        }

        _focused = element;
        element.SetState(PseudoStates.Focus, true);
        element.SetState(PseudoStates.FocusVisible, visible);
        RecordFocusMemory(element);
        if (element is InputElement input) input.OnFocused();
        _root.Input.OnFocusEntered(element);
        _root.Input.Dispatch(element, new FocusEvent("focus", bubbles: false) { RelatedTarget = old, Origin = origin }, EventKind.Focus, null);
        _root.Input.Dispatch(element, new FocusEvent("focusin", bubbles: true) { RelatedTarget = old, Origin = origin }, EventKind.FocusIn, null);
        // 处理器可能已经把焦点移走：那次移动自己会报告
        if (ReferenceEquals(_focused, element)) RaiseFocusChanged(old, element, origin, removed: false);
        return true;
    }

    void RaiseFocusChanged(Element? old, Element? next, FocusOrigin origin, bool removed)
    {
        var handler = FocusChanged;
        if (handler is null) return;
        var args = new FocusChangedEventArgs(old, next, origin, removed);
#if NET9_0_OR_GREATER
        foreach (var h in Delegate.EnumerateInvocationList(handler))
#else
        foreach (Action<FocusChangedEventArgs> h in handler.GetInvocationList())
#endif
        {
            try
            {
                h(args);
            }
            catch (Exception ex)
            {
                _root.ReportError(ex, null, ErrorPhase.EventHandler);
            }
        }
    }

    /// <summary>
    /// 焦点元素变得不可聚焦（例如按钮 / 输入框动态变为 Disabled）：立即清除托管焦点与焦点伪状态、
    /// 取消未决空格激活并断开输入法客户端；若正处于帧协调期间，则把 <c>blur</c> / <c>focusout</c> /
    /// <see cref="FocusChanged"/> 推迟到提交阶段之后派发，避免在协调中途触发用户回调。
    /// </summary>
    internal void OnElementBecameUnfocusable(Element element)
    {
        var f = _focused;
        if (f is null || !ReferenceEquals(f, element) || f.IsFocusable) return;
        _focused = null;
        f.SetState(PseudoStates.Focus | PseudoStates.FocusVisible, false);
        _root.Input.OnFocusLeaving(f);
        UpdateFocusWithin(f, null);
        if (_root.IsInFrame)
        {
            _disabledFocus = f;
        }
        else
        {
            DispatchClearedFocus(f);
        }
    }

    void DispatchClearedFocus(Element old)
    {
        _root.BeginDispatch();
        try
        {
            FireBlur(old, _focused, FocusOrigin.Programmatic);
            if (_focused is null) RaiseFocusChanged(old, null, FocusOrigin.Programmatic, removed: false);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    /// <summary>提交阶段之后：报告本帧中因子树移除而被静默清除的焦点，以及因禁用而失焦的焦点事件。</summary>
    internal void FlushRemovedFocus()
    {
        var removed = _removedFocus;
        var disabled = _disabledFocus;
        _removedFocus = null;
        _disabledFocus = null;
        if (removed is not null && _focused is null)
        {
            _root.BeginDispatch();
            try
            {
                RaiseFocusChanged(removed, null, FocusOrigin.Programmatic, removed: true);
            }
            finally
            {
                _root.EndDispatch();
            }
            return;
        }
        if (disabled is not null)
        {
            if (disabled.IsAttached)
            {
                DispatchClearedFocus(disabled);
            }
            else if (_focused is null)
            {
                _root.BeginDispatch();
                try
                {
                    RaiseFocusChanged(disabled, null, FocusOrigin.Programmatic, removed: true);
                }
                finally
                {
                    _root.EndDispatch();
                }
            }
        }
    }

    /// <summary>移除焦点（触发 blur / focusout）。</summary>
    public void ClearFocus()
    {
        var old = _focused;
        if (old is null) return;
        _root.BeginDispatch();
        try
        {
            _focused = null;
            old.SetState(PseudoStates.Focus | PseudoStates.FocusVisible, false);
            _root.Input.OnFocusLeaving(old);
            UpdateFocusWithin(old, null);
            FireBlur(old, null, FocusOrigin.Programmatic);
            if (_focused is null) RaiseFocusChanged(old, null, FocusOrigin.Programmatic, removed: false);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    void FireBlur(Element old, Element? next, FocusOrigin origin)
    {
        _root.Input.Dispatch(old, new FocusEvent("blur", bubbles: false) { RelatedTarget = next, Origin = origin }, EventKind.Blur, null);
        _root.Input.Dispatch(old, new FocusEvent("focusout", bubbles: true) { RelatedTarget = next, Origin = origin }, EventKind.FocusOut, null);
        if (old is InputElement input && input.TakeChangedSinceFocus() && old.IsAttached)
            _root.Input.Dispatch(old, new InputEvent("change", input.Value), EventKind.Change, null);
    }

    /// <summary>只切换两条祖先链不共享的部分，避免公共祖先上多余的状态翻转。</summary>
    static void UpdateFocusWithin(Element? oldEl, Element? newEl)
    {
        var lca = InputManager.CommonAncestor(oldEl, newEl);
        for (var e = oldEl; e is not null && !ReferenceEquals(e, lca); e = e.Parent)
            e.SetState(PseudoStates.FocusWithin, false);
        for (var e = newEl; e is not null && !ReferenceEquals(e, lca); e = e.Parent)
            e.SetState(PseudoStates.FocusWithin, true);
    }

    /// <summary>按 Tab 顺序移到下一个（<paramref name="forward"/> 为 false 时上一个）可聚焦元素。没有可聚焦元素时返回 false。</summary>
    public bool MoveFocus(bool forward = true)
    {
        if (_root.PositiveTabIndexCount == 0)
        {
            var target = FindNextTabStopTreeOrder(forward);
            return target is not null && Focus(target, FocusOrigin.Keyboard);
        }
        var order = CollectTabOrder(out int insertion);
        if (order.Count == 0) return false;
        int idx = _focused is null ? -1 : order.IndexOf(_focused);
        Element next;
        if (idx >= 0)
        {
            next = order[((idx + (forward ? 1 : -1)) % order.Count + order.Count) % order.Count];
        }
        else if (_focused is not null && insertion >= 0)
        {
            // 当前焦点不在 Tab 顺序中（TabIndex &lt; 0）：从它在树中的位置继续
            next = forward ? order[insertion % order.Count] : order[(insertion - 1 + order.Count) % order.Count];
        }
        else
        {
            next = forward ? order[0] : order[order.Count - 1];
        }
        return Focus(next, FocusOrigin.Keyboard);
    }

    /// <summary>
    /// 树中无正 TabIndex 时的零分配前序增量步进（均摊 O(距离下一个可聚焦元素)，完全跳过整树收集与 List/Stack 分配）。
    /// 语义与 <see cref="CollectTabOrder(out int)"/> 严格一致（跳过 display: none 子树与 visibility != visible 元素，支持 TabIndex &lt; 0 当前焦点与首尾回绕）。
    /// </summary>
    Element? FindNextTabStopTreeOrder(bool forward)
    {
        var root = _root.RootElement;
        if (SkipSubtree(root)) return null;

        var start = _focused;
        // 与 CollectTabOrder 对齐：当前焦点未挂载、位于 display: none 子树中、或本身是 TabStop 但不可见（visibility != visible）时，
        // 不按树中位置续接，直接取整树首/尾 TabStop。
        if (start is not null
            && (!ReferenceEquals(start.Root, _root)
                || IsInSkippedSubtree(start)
                || (start.IsTabStop && Invisible(start))))
        {
            start = null;
        }

        if (forward)
        {
            if (start is null)
            {
                for (var cur = root; cur is not null;)
                {
                    if (SkipSubtree(cur)) { cur = NextPreOrder(cur, enterChildren: false); continue; }
                    if (cur.IsTabStop && !Invisible(cur)) return cur;
                    cur = NextPreOrder(cur, enterChildren: true);
                }
                return null;
            }
            for (var cur = NextPreOrder(start, enterChildren: true); cur is not null;)
            {
                if (SkipSubtree(cur)) { cur = NextPreOrder(cur, enterChildren: false); continue; }
                if (cur.IsTabStop && !Invisible(cur)) return cur;
                cur = NextPreOrder(cur, enterChildren: true);
            }
            // 回绕到树首直至 start（含 start 自身，单 TabStop 场景返回 start）
            for (var cur = root; cur is not null;)
            {
                if (SkipSubtree(cur)) { cur = NextPreOrder(cur, enterChildren: false); continue; }
                if (cur.IsTabStop && !Invisible(cur)) return cur;
                if (ReferenceEquals(cur, start)) return null;
                cur = NextPreOrder(cur, enterChildren: true);
            }
            return null;
        }
        else
        {
            if (start is null)
            {
                for (var cur = LastVisibleDescendantOrSelf(root); cur is not null; cur = PrevPreOrder(cur))
                    if (cur.IsTabStop && !Invisible(cur)) return cur;
                return null;
            }
            for (var cur = PrevPreOrder(start); cur is not null; cur = PrevPreOrder(cur))
                if (cur.IsTabStop && !Invisible(cur)) return cur;
            // 回绕到树尾直至 start（含 start 自身）
            for (var cur = LastVisibleDescendantOrSelf(root); cur is not null; cur = PrevPreOrder(cur))
            {
                if (cur.IsTabStop && !Invisible(cur)) return cur;
                if (ReferenceEquals(cur, start)) return null;
            }
            return null;
        }
    }

    static bool IsInSkippedSubtree(Element e)
    {
        for (var a = e; a is not null; a = a.Parent)
            if (SkipSubtree(a)) return true;
        return false;
    }

    static Element? NextPreOrder(Element cur, bool enterChildren)
    {
        if (enterChildren)
        {
            var ch = cur.MutableChildren;
            if (ch.Count > 0) return ch[0];
        }
        for (var e = cur; e is not null; e = e.Parent)
        {
            var next = e.NextSibling;
            if (next is not null) return next;
        }
        return null;
    }

    static Element LastVisibleDescendantOrSelf(Element node)
    {
        var cur = node;
        while (true)
        {
            var ch = cur.MutableChildren;
            Element? lastChild = null;
            for (int i = ch.Count - 1; i >= 0; i--)
            {
                if (!SkipSubtree(ch[i]))
                {
                    lastChild = ch[i];
                    break;
                }
            }
            if (lastChild is null) return cur;
            cur = lastChild;
        }
    }

    static Element? PrevPreOrder(Element cur)
    {
        var prev = cur.PreviousSibling;
        while (prev is not null)
        {
            if (!SkipSubtree(prev)) return LastVisibleDescendantOrSelf(prev);
            prev = prev.PreviousSibling;
        }
        return cur.Parent;
    }

    /// <summary>当前的 Tab 顺序（整棵树；跳过 <c>display: none</c> 的子树与 <c>visibility</c> 不为 visible 的元素）。</summary>
    public IReadOnlyList<Element> GetTabOrder() => CollectTabOrder(out _);

    /// <summary>
    /// <paramref name="scope"/> 子树内（不含 <paramref name="scope"/> 自身）的 Tab 顺序：只含可 Tab 到达且被渲染、可见的元素，
    /// 正 TabIndex 在前（升序，同值按树序），其后按树序。供 FocusScope 计算首尾与回绕。
    /// </summary>
    public IReadOnlyList<Element> GetTabOrder(Element scope)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (!ReferenceEquals(scope.Root, _root)) return Array.Empty<Element>();
        return CollectTabOrder(scope, includeScope: false, out _);
    }

    List<Element> CollectTabOrder(out int insertion) => CollectTabOrder(_root.RootElement, includeScope: true, out insertion);

    /// <summary>
    /// Tab 顺序的候选是否被渲染：有帧管线且已有计算样式时跳过 <c>display: none</c>（整棵子树）与不可见的元素；
    /// 还没有计算样式（本帧新插入）的元素保守地保留。
    /// </summary>
    static bool SkipSubtree(Element e) => e.Render?.Style is { } s && s.Display == AwAUI.Css.Values.CssDisplay.None;

    static bool Invisible(Element e) => e.Render?.Style is { } s && s.Visibility != AwAUI.Css.Values.CssVisibility.Visible;

    List<Element> CollectTabOrder(Element top, bool includeScope, out int insertion)
    {
        insertion = -1;
        var positive = new List<Element>();
        var zero = new List<Element>();
        var stack = _tabStack ??= new Stack<Element>(32);
        stack.Clear();
        try
        {
            if (includeScope) stack.Push(top);
            else
            {
                if (SkipSubtree(top)) return positive;
                var ch0 = top.MutableChildren;
                for (int i = ch0.Count - 1; i >= 0; i--) stack.Push(ch0[i]);
            }
            while (stack.Count > 0)
            {
                var e = stack.Pop();
                if (SkipSubtree(e)) continue;
                if (ReferenceEquals(e, _focused) && !e.IsTabStop) insertion = zero.Count;
                if (e.IsTabStop && !Invisible(e))
                {
                    if ((e.TabIndex ?? 0) > 0) positive.Add(e);
                    else zero.Add(e);
                }
                var ch = e.MutableChildren;
                for (int i = ch.Count - 1; i >= 0; i--) stack.Push(ch[i]);
            }
        }
        finally
        {
            stack.Clear();
        }
        // 稳定排序（按 TabIndex 升序，同值保持树序）
        if (positive.Count > 1)
        {
            var keyed = new (int TabIndex, int Order, Element Element)[positive.Count];
            for (int i = 0; i < keyed.Length; i++) keyed[i] = (positive[i].TabIndex!.Value, i, positive[i]);
            Array.Sort(keyed, (a, b) => a.TabIndex != b.TabIndex ? a.TabIndex.CompareTo(b.TabIndex) : a.Order.CompareTo(b.Order));
            for (int i = 0; i < keyed.Length; i++) positive[i] = keyed[i].Element;
        }
        if (insertion >= 0) insertion += positive.Count;
        positive.AddRange(zero);
        return positive;
    }

    /// <summary>焦点所在的子树被移除：静默清除焦点（不派发事件，处理器所属的组件可能已卸载）。</summary>
    internal void OnSubtreeRemoved(Element parent, Element removed)
    {
        if (_disabledFocus is { } df && removed.IsInclusiveAncestorOf(df))
        {
            _disabledFocus = null;
            _removedFocus ??= df;
        }
        var f = _focused;
        if (f is null || !removed.IsInclusiveAncestorOf(f)) return;
        _focused = null;
        _removedFocus = f;
        f.SetState(PseudoStates.Focus | PseudoStates.FocusVisible, false);
        for (var e = f; e is not null; e = e.Parent) e.SetState(PseudoStates.FocusWithin, false);
        for (var e = parent; e is not null; e = e.Parent) e.SetState(PseudoStates.FocusWithin, false);
    }
}
