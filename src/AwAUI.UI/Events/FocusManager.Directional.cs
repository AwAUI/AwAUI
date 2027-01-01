using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI;

public sealed partial class FocusManager
{
    const float DirectionEpsilon = 0.5f;

    readonly List<Element> _directionalScopes = new();
    readonly ConditionalWeakTable<Element, Element> _focusMemory = new();
    List<Element>? _spatialCandidates;

    /// <summary>
    /// 方向键（D-pad / 键盘方向键）空间焦点导航模式。默认为 <see cref="DirectionalFocusNavigationMode.Auto"/>：
    /// 仅在 <see cref="DeviceFormFactor.Tv"/> 或无指针设备（<see cref="PointerCapability.None"/>）上自动激活，不影响桌面与触屏手机的既有方向键滚动行为。
    /// </summary>
    public DirectionalFocusNavigationMode DirectionalNavigationMode { get; set; } = DirectionalFocusNavigationMode.Auto;

    /// <summary>当前是否处于方向键空间焦点导航模式。</summary>
    public bool IsDirectionalNavigationEnabled => DirectionalNavigationMode switch
    {
        DirectionalFocusNavigationMode.Enabled => true,
        DirectionalFocusNavigationMode.Disabled => false,
        _ => _root.PlatformSettings?.FormFactor == DeviceFormFactor.Tv
            || _root.PlatformSettings?.PrimaryPointerCapability == PointerCapability.None
            || (_root.Pipeline is RenderPipeline p && p.PrimaryPointerCapability == PointerCapability.None),
    };

    /// <summary>
    /// 将方向焦点导航的搜索范围限定在 <paramref name="scope"/> 子树内（供模态对话框 / <c>FocusScope</c> 陷阱使用）。
    /// 释放返回的句柄以解除限制。
    /// </summary>
    public IDisposable RestrictDirectionalFocus(Element scope)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        _directionalScopes.Add(scope);
        return new DirectionalScopeRegistration(this, scope);
    }

    /// <summary>
    /// 查询焦点记忆容器 <paramref name="container"/> 内最近一次获得焦点的后代元素；
    /// 若该元素已卸载、不可聚焦、不可见或不在容器内则返回 null。
    /// </summary>
    public Element? GetLastFocusedDescendant(Element container)
    {
        if (container is null) throw new ArgumentNullException(nameof(container));
        if (!_focusMemory.TryGetValue(container, out var remembered)) return null;
        if (!IsUsableFocusTarget(remembered, container))
            return null;
        return remembered;
    }

    /// <summary>显式设置或清除容器 <paramref name="container"/> 的焦点记忆目标。</summary>
    public void SetLastFocusedDescendant(Element container, Element? target)
    {
        if (container is null) throw new ArgumentNullException(nameof(container));
        if (target is null)
        {
            _focusMemory.Remove(container);
            return;
        }
        _focusMemory.AddOrUpdate(container, target);
    }

    /// <summary>清除容器 <paramref name="container"/> 的焦点记忆。</summary>
    public void ClearFocusMemory(Element container)
    {
        if (container is null) throw new ArgumentNullException(nameof(container));
        _focusMemory.Remove(container);
    }

    /// <summary>
    /// 聚焦初始可聚焦元素（按顺序优先：容器焦点记忆 → 带有 <c>autofocus</c> 属性的可见元素 → 视口内最靠左上角的可见可聚焦元素 → 树序首个 TabStop）。
    /// 没有可聚焦元素时返回 false。
    /// </summary>
    public bool FocusInitial(Element? scope = null, FocusOrigin origin = FocusOrigin.Keyboard)
    {
        var effectiveScope = ResolveEffectiveScope(scope);
        if (effectiveScope is null) return false;
        var target = FindInitialFocusable(effectiveScope);
        return target is not null && Focus(target, origin);
    }

    /// <summary>
    /// 按屏幕方向（上/下/左/右）移动焦点到最近的可聚焦元素。
    /// 若当前没有焦点或焦点位于有效作用域之外，则建立初始焦点。未找到更优目标时返回 false。
    /// </summary>
    public bool MoveFocus(FocusDirection direction, Element? scope = null)
    {
        var next = FindNextFocusable(_focused, direction, scope);
        return next is not null && Focus(next, FocusOrigin.Keyboard);
    }

    /// <summary>
    /// 从 <paramref name="from"/> 出发沿 <paramref name="direction"/> 查找下一个最合适的可聚焦元素（不改变当前焦点）。
    /// 支持同滚动容器内优先步进（含尚未滚入视口的项）、模态层隔离与 <c>data-aw-focus-group</c> 容器焦点记忆。
    /// </summary>
    public Element? FindNextFocusable(Element? from, FocusDirection direction, Element? scope = null)
    {
        var effectiveScope = ResolveEffectiveScope(scope);
        if (effectiveScope is null || SkipSubtree(effectiveScope)) return null;

        if (from is null
            || !ReferenceEquals(from.Root, _root)
            || !effectiveScope.IsInclusiveAncestorOf(from)
            || IsInSkippedSubtree(from))
        {
            return FindInitialFocusable(effectiveScope);
        }

        var fromRect = from.GetBoundingClientRect();
        if (fromRect.Width <= 0f || fromRect.Height <= 0f)
            return FindInitialFocusable(effectiveScope);

        bool hasPipeline = _root.Pipeline is RenderPipeline;
        var fromScrollContainer = hasPipeline ? FindNearestScrollableAncestor(from, effectiveScope, direction) : null;

        var candidates = _spatialCandidates ??= new List<Element>(32);
        candidates.Clear();
        try
        {
            CollectSpatialCandidates(effectiveScope, candidates);

            Element? bestInScroller = null;
            double bestInScrollerScore = double.PositiveInfinity;
            Element? bestAny = null;
            double bestAnyScore = double.PositiveInfinity;

            for (int i = 0; i < candidates.Count; i++)
            {
                var cand = candidates[i];
                if (ReferenceEquals(cand, from) || cand.IsInclusiveAncestorOf(from))
                    continue;
                if (_root.IsPointerBlockingActive && _root.IsPointerBlocked(cand))
                    continue;

                var candRect = cand.GetBoundingClientRect();
                if (candRect.Width <= 0f || candRect.Height <= 0f)
                    continue;

                bool inSameScroller = fromScrollContainer is not null && fromScrollContainer.IsInclusiveAncestorOf(cand);
                if (hasPipeline && !IsCandidateReachable(cand, candRect, inSameScroller, fromScrollContainer))
                    continue;

                if (!TryScoreDirectionalCandidate(fromRect, candRect, direction, out double score))
                    continue;

                if (inSameScroller && score < bestInScrollerScore)
                {
                    bestInScrollerScore = score;
                    bestInScroller = cand;
                }
                if (score < bestAnyScore)
                {
                    bestAnyScore = score;
                    bestAny = cand;
                }
            }

            var chosen = bestInScroller ?? bestAny;
            if (chosen is null) return null;
            return ResolveFocusMemoryRedirect(from, chosen, effectiveScope);
        }
        finally
        {
            candidates.Clear();
        }
    }

    Element? ResolveEffectiveScope(Element? explicitScope)
    {
        if (explicitScope is not null)
            return ReferenceEquals(explicitScope.Root, _root) ? explicitScope : null;

        for (int i = _directionalScopes.Count - 1; i >= 0; i--)
        {
            var s = _directionalScopes[i];
            if (ReferenceEquals(s.Root, _root) && !SkipSubtree(s))
                return s;
        }
        return _root.RootElement;
    }

    Element? FindInitialFocusable(Element effectiveScope)
    {
        if (IsFocusMemoryContainer(effectiveScope))
        {
            var remembered = GetLastFocusedDescendant(effectiveScope);
            if (remembered is not null && (!_root.IsPointerBlockingActive || !_root.IsPointerBlocked(remembered)))
                return remembered;
        }

        var candidates = _spatialCandidates ??= new List<Element>(32);
        candidates.Clear();
        try
        {
            CollectSpatialCandidates(effectiveScope, candidates);
            bool hasPipeline = _root.Pipeline is RenderPipeline;

            Element? autofocusMatch = null;
            Element? bestVisible = null;
            float bestVisibleTop = float.PositiveInfinity;
            float bestVisibleLeft = float.PositiveInfinity;
            Element? firstUsable = null;

            for (int i = 0; i < candidates.Count; i++)
            {
                var cand = candidates[i];
                if (_root.IsPointerBlockingActive && _root.IsPointerBlocked(cand))
                    continue;

                firstUsable ??= cand;

                if (autofocusMatch is null && HasAutofocus(cand))
                    autofocusMatch = cand;

                var rect = cand.GetBoundingClientRect();
                if (rect.Width <= 0f || rect.Height <= 0f)
                    continue;

                if (hasPipeline)
                {
                    var clip = cand.GetClippingRect();
                    if (clip.Width <= 0f || clip.Height <= 0f || !RectsIntersect(rect, clip))
                        continue;
                }

                if (rect.Top < bestVisibleTop - DirectionEpsilon
                    || (MathF.Abs(rect.Top - bestVisibleTop) <= DirectionEpsilon && rect.Left < bestVisibleLeft - DirectionEpsilon))
                {
                    bestVisibleTop = rect.Top;
                    bestVisibleLeft = rect.Left;
                    bestVisible = cand;
                }
            }

            var target = autofocusMatch ?? bestVisible ?? firstUsable;
            return target is null ? null : ResolveFocusMemoryRedirect(null, target, effectiveScope);
        }
        finally
        {
            candidates.Clear();
        }
    }

    void RecordFocusMemory(Element element)
    {
        for (var ancestor = element.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (IsFocusMemoryContainer(ancestor))
                _focusMemory.AddOrUpdate(ancestor, element);
        }
    }

    Element ResolveFocusMemoryRedirect(Element? from, Element chosen, Element effectiveScope)
    {
        var lca = from is not null ? InputManager.CommonAncestor(from, chosen) : null;
        Element? enteredGroup = null;
        for (var cur = chosen.Parent; cur is not null && !ReferenceEquals(cur, lca); cur = cur.Parent)
        {
            if (!effectiveScope.IsInclusiveAncestorOf(cur)) break;
            if (IsFocusMemoryContainer(cur))
                enteredGroup = cur;
        }
        if (enteredGroup is null) return chosen;

        var remembered = GetLastFocusedDescendant(enteredGroup);
        if (remembered is null
            || ReferenceEquals(remembered, from)
            || !effectiveScope.IsInclusiveAncestorOf(remembered)
            || (_root.IsPointerBlockingActive && _root.IsPointerBlocked(remembered)))
        {
            return chosen;
        }
        return remembered;
    }

    bool IsUsableFocusTarget(Element element, Element container)
    {
        if (!ReferenceEquals(element.Root, _root)) return false;
        if (!element.IsTabStop || Invisible(element) || IsInSkippedSubtree(element)) return false;
        return container.IsInclusiveAncestorOf(element);
    }

    void CollectSpatialCandidates(Element top, List<Element> results)
    {
        var stack = _tabStack ??= new Stack<Element>(32);
        stack.Clear();
        try
        {
            stack.Push(top);
            while (stack.Count > 0)
            {
                var e = stack.Pop();
                if (SkipSubtree(e)) continue;
                if (e.IsTabStop && !Invisible(e))
                    results.Add(e);
                var ch = e.MutableChildren;
                for (int i = ch.Count - 1; i >= 0; i--)
                    stack.Push(ch[i]);
            }
        }
        finally
        {
            stack.Clear();
        }
    }

    static bool IsFocusMemoryContainer(Element e)
    {
        var attr = e.GetAttribute("data-aw-focus-group");
        if (attr is null) return false;
        return !string.Equals(attr, "none", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(attr, "false", StringComparison.OrdinalIgnoreCase);
    }

    static bool HasAutofocus(Element e)
    {
        var attr = e.GetAttribute("autofocus");
        if (attr is null) return false;
        return !string.Equals(attr, "false", StringComparison.OrdinalIgnoreCase);
    }

    static Element? FindNearestScrollableAncestor(Element element, Element boundary, FocusDirection direction)
    {
        bool vertical = direction is FocusDirection.Up or FocusDirection.Down;
        for (var cur = element.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur.Render?.Style is { } s)
            {
                var overflow = vertical ? s.OverflowY : s.OverflowX;
                if (overflow is CssOverflow.Auto or CssOverflow.Scroll)
                    return cur;
            }
            if (ReferenceEquals(cur, boundary)) break;
        }
        return null;
    }

    bool IsCandidateReachable(Element cand, Rect candRect, bool inSameScroller, Element? fromScrollContainer)
    {
        var clip = cand.GetClippingRect();
        if (clip.Width > 0f && clip.Height > 0f && RectsIntersect(candRect, clip))
            return true;

        // 不在当前视口内时：只有与当前焦点同属一个可滚动容器，且中间没有非滚动 overflow:hidden/clip 裁掉的候选允许被步进并由 RevealFocused 滚入可见。
        if (!inSameScroller || fromScrollContainer is null)
            return false;

        if (_root.Pipeline is not RenderPipeline pipeline)
            return false;

        var scrollerClip = fromScrollContainer.GetClippingRect();
        var scrollerRect = fromScrollContainer.GetBoundingClientRect();
        if (scrollerClip.Width <= 0f || scrollerClip.Height <= 0f || !RectsIntersect(scrollerRect, scrollerClip))
            return false;

        for (var cur = cand.Parent; cur is not null && !ReferenceEquals(cur, fromScrollContainer); cur = cur.Parent)
        {
            if (cur.Render is not { HasBox: true, Style: { } s } || s.Display == CssDisplay.Contents)
                continue;
            bool clipsX = s.OverflowX is CssOverflow.Hidden or CssOverflow.Clip;
            bool clipsY = s.OverflowY is CssOverflow.Hidden or CssOverflow.Clip;
            if (!clipsX && !clipsY) continue;
            var box = pipeline.ScrollViewportRect(cur).TransformBounds(pipeline.GetElementTransform(cur));
            if (clipsX && (candRect.Right <= box.Left || candRect.Left >= box.Right))
                return false;
            if (clipsY && (candRect.Bottom <= box.Top || candRect.Top >= box.Bottom))
                return false;
        }
        return true;
    }

    static bool RectsIntersect(Rect a, Rect b) =>
        a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    /// <summary>
    /// 判断 <paramref name="cand"/> 是否位于 <paramref name="from"/> 的 <paramref name="direction"/> 方向，并计算加权距离评分（越小越优）。
    /// 采用与 Android <c>FocusFinder</c> / W3C CSS Spatial Navigation 一致的轴向距离与垂轴对齐加权模型。
    /// </summary>
    internal static bool TryScoreDirectionalCandidate(Rect from, Rect cand, FocusDirection direction, out double score)
    {
        score = double.PositiveInfinity;

        double fromCenterX = (from.Left + from.Right) * 0.5;
        double fromCenterY = (from.Top + from.Bottom) * 0.5;
        double candCenterX = (cand.Left + cand.Right) * 0.5;
        double candCenterY = (cand.Top + cand.Bottom) * 0.5;

        double dMajor;
        double perpGap;
        double centerMinor;

        switch (direction)
        {
            case FocusDirection.Down:
            {
                bool pastLeadingEdge = cand.Top >= from.Bottom - DirectionEpsilon && cand.Bottom > from.Bottom + DirectionEpsilon;
                bool overlapsPerp = Math.Min(from.Right, cand.Right) > Math.Max(from.Left, cand.Left) + DirectionEpsilon;
                if (pastLeadingEdge)
                {
                    dMajor = Math.Max(0.0, cand.Top - from.Bottom);
                }
                else
                {
                    bool staggered = cand.Top > from.Top + DirectionEpsilon && cand.Bottom > from.Bottom + DirectionEpsilon;
                    double dy = candCenterY - fromCenterY;
                    double dx = Math.Abs(candCenterX - fromCenterX);
                    if (!staggered || dy <= DirectionEpsilon || (!overlapsPerp && dy <= dx))
                        return false;
                    dMajor = dy;
                }
                perpGap = overlapsPerp ? 0.0 : Math.Max(from.Left - cand.Right, cand.Left - from.Right);
                centerMinor = Math.Abs(candCenterX - fromCenterX);
                break;
            }
            case FocusDirection.Up:
            {
                bool pastLeadingEdge = cand.Bottom <= from.Top + DirectionEpsilon && cand.Top < from.Top - DirectionEpsilon;
                bool overlapsPerp = Math.Min(from.Right, cand.Right) > Math.Max(from.Left, cand.Left) + DirectionEpsilon;
                if (pastLeadingEdge)
                {
                    dMajor = Math.Max(0.0, from.Top - cand.Bottom);
                }
                else
                {
                    bool staggered = cand.Bottom < from.Bottom - DirectionEpsilon && cand.Top < from.Top - DirectionEpsilon;
                    double dy = fromCenterY - candCenterY;
                    double dx = Math.Abs(candCenterX - fromCenterX);
                    if (!staggered || dy <= DirectionEpsilon || (!overlapsPerp && dy <= dx))
                        return false;
                    dMajor = dy;
                }
                perpGap = overlapsPerp ? 0.0 : Math.Max(from.Left - cand.Right, cand.Left - from.Right);
                centerMinor = Math.Abs(candCenterX - fromCenterX);
                break;
            }
            case FocusDirection.Right:
            {
                bool pastLeadingEdge = cand.Left >= from.Right - DirectionEpsilon && cand.Right > from.Right + DirectionEpsilon;
                bool overlapsPerp = Math.Min(from.Bottom, cand.Bottom) > Math.Max(from.Top, cand.Top) + DirectionEpsilon;
                if (pastLeadingEdge)
                {
                    dMajor = Math.Max(0.0, cand.Left - from.Right);
                }
                else
                {
                    bool staggered = cand.Left > from.Left + DirectionEpsilon && cand.Right > from.Right + DirectionEpsilon;
                    double dx = candCenterX - fromCenterX;
                    double dy = Math.Abs(candCenterY - fromCenterY);
                    if (!staggered || dx <= DirectionEpsilon || (!overlapsPerp && dx <= dy))
                        return false;
                    dMajor = dx;
                }
                perpGap = overlapsPerp ? 0.0 : Math.Max(from.Top - cand.Bottom, cand.Top - from.Bottom);
                centerMinor = Math.Abs(candCenterY - fromCenterY);
                break;
            }
            case FocusDirection.Left:
            {
                bool pastLeadingEdge = cand.Right <= from.Left + DirectionEpsilon && cand.Left < from.Left - DirectionEpsilon;
                bool overlapsPerp = Math.Min(from.Bottom, cand.Bottom) > Math.Max(from.Top, cand.Top) + DirectionEpsilon;
                if (pastLeadingEdge)
                {
                    dMajor = Math.Max(0.0, from.Left - cand.Right);
                }
                else
                {
                    bool staggered = cand.Right < from.Right - DirectionEpsilon && cand.Left < from.Left - DirectionEpsilon;
                    double dx = fromCenterX - candCenterX;
                    double dy = Math.Abs(candCenterY - fromCenterY);
                    if (!staggered || dx <= DirectionEpsilon || (!overlapsPerp && dx <= dy))
                        return false;
                    dMajor = dx;
                }
                perpGap = overlapsPerp ? 0.0 : Math.Max(from.Top - cand.Bottom, cand.Top - from.Bottom);
                centerMinor = Math.Abs(candCenterY - fromCenterY);
                break;
            }
            default:
                return false;
        }

        // 在垂轴存在重叠（同列/同行光束内）时，仅用小权重中心距做平局裁决，避免宽控件跳过紧邻其下方的左/右对齐控件。
        double dMinor = perpGap > 0.0 ? perpGap + 0.5 * centerMinor : 0.1 * centerMinor;
        score = 13.0 * dMajor * dMajor + dMinor * dMinor;
        return true;
    }

    void RemoveDirectionalScope(Element scope)
    {
        for (int i = _directionalScopes.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_directionalScopes[i], scope))
            {
                _directionalScopes.RemoveAt(i);
                return;
            }
        }
    }

    sealed class DirectionalScopeRegistration : IDisposable
    {
        FocusManager? _owner;
        readonly Element _scope;

        public DirectionalScopeRegistration(FocusManager owner, Element scope)
        {
            _owner = owner;
            _scope = scope;
        }

        public void Dispose()
        {
            var owner = _owner;
            if (owner is null) return;
            _owner = null;
            owner.RemoveDirectionalScope(_scope);
        }
    }
}
