using System;
using System.Collections.Generic;
using AwAUI.Css.Values;

namespace AwAUI.UI.Accessibility;

public sealed partial class AccessibilityTree
{
    // 上次构建时因 display: none / visibility 被略过的元素：样式变化不一定伴随元素通知（媒体查询、过渡），需要逐帧核对
    readonly List<Element> _skippedByStyle = new();

    static bool IsDisplayNone(Element element) => element.Render?.Style is { Display: CssDisplay.None };

    static bool IsVisibilityHidden(Element element) =>
        element.Render?.Style is { } style && style.Visibility != CssVisibility.Visible;

    /// <summary>上次构建之后，是否有节点因计算样式变化而应当加入或移出语义树。</summary>
    bool StyleVisibilityChanged()
    {
        foreach (var element in _skippedByStyle)
            if (!IsDisplayNone(element) && !IsVisibilityHidden(element)) return true;
        foreach (var node in _nodes)
            if (node.Element.Parent is not null && (IsDisplayNone(node.Element) || IsVisibilityHidden(node.Element))) return true;
        return false;
    }

    /// <summary>
    /// 一次遍历同时计算两个可见性结果：
    /// <list type="bullet">
    /// <item><paramref name="isOffscreen"/>：当前没有可见区域，并且用户滚动也无法让它露出（零尺寸、被折叠的祖先裁掉、位于窗口与滚动范围之外、或树已布局但本元素未参与布局）。仅仅滚出视口的内容返回 false，获得焦点的元素始终返回 false。</item>
    /// <item><paramref name="visibleBounds"/>：严格按窗口与全部裁剪/滚动祖先当前视口求交后的可见矩形；完全被裁出当前视口（含滚动容器视口下方）时为 <see cref="Rect.Empty"/>；尚未布局时为 null。</item>
    /// </list>
    /// </summary>
    void ComputeVisibility(Element element, in Rect bounds, out bool isOffscreen, out Rect? visibleBounds)
    {
        if (element.Root?.Pipeline is not RenderPipeline pipeline || element.Root.RootElement.Render?.Style is null)
        {
            isOffscreen = false;
            visibleBounds = null;
            return;
        }

        var viewport = new Rect(0, 0, pipeline.Viewport.Width, pipeline.Viewport.Height);
        if (element.Parent is null)
        {
            isOffscreen = false;
            visibleBounds = viewport.Width > 0 && viewport.Height > 0 ? viewport : bounds;
            return;
        }

        if (element.Render?.Style is null || !(bounds.Width > 0 && bounds.Height > 0))
        {
            isOffscreen = !element.IsFocused;
            visibleBounds = Rect.Empty;
            return;
        }

        // 沿包含块链逐层求交（规则同 Element.GetClippingRect）：
        // - visible：严格按祖先当前视口裁剪
        // - reachable：用户可滚动祖先按剩余滚动范围放宽
        var visible = bounds;
        var reachable = bounds;
        bool hasVisible = true;
        bool hasReachable = true;
        var current = element;
        int guard = 0;
        while (current.Render?.Style is { } style && guard++ < 100_000)
        {
            if (style.Position == CssPosition.Fixed)
            {
                if (hasVisible)
                {
                    visible = IntersectRect(visible, viewport);
                    hasVisible = visible.Width > 0 && visible.Height > 0;
                }
                if (hasReachable)
                {
                    reachable = IntersectRect(reachable, viewport);
                    hasReachable = reachable.Width > 0 && reachable.Height > 0;
                }
                break;
            }
            var next = current.Parent;
            if (style.Position == CssPosition.Absolute)
            {
                while (next?.Parent is not null && (next.Render?.Style is not { } s || s.Position == CssPosition.Static))
                    next = next.Parent;
            }
            if (next is null) break;
            ClipToAncestor(next, pipeline, ref visible, ref hasVisible, ref reachable, ref hasReachable);
            if (!hasReachable)
            {
                hasVisible = false;
                visible = Rect.Empty;
                break;
            }
            if (next.Parent is null) break;
            current = next;
        }

        isOffscreen = !element.IsFocused && !hasReachable;
        visibleBounds = hasVisible ? visible : Rect.Empty;
    }

    static Rect IntersectRect(in Rect a, in Rect b)
    {
        float l = Math.Max(a.Left, b.Left), t = Math.Max(a.Top, b.Top);
        float r = Math.Min(a.Right, b.Right), btm = Math.Min(a.Bottom, b.Bottom);
        return r > l && btm > t ? Rect.FromLTRB(l, t, r, btm) : Rect.Empty;
    }

    // 可见性只在单次边界检查或快照遍历中复用。兄弟节点共享祖先的变换、
    // 视口和可达范围；每次遍历重新取值，滚动、动画和尺寸变化不会沿用旧裁剪。
    readonly Dictionary<Element, (Rect Port, Rect Reach, bool ClipX, bool ClipY)> _clipCache = new();

    static (Rect Port, Rect Reach, bool ClipX, bool ClipY) GetClip(
        Element ancestor, RenderPipeline pipeline, bool isRoot, bool clipX, bool clipY)
    {
        var port = pipeline.ScrollViewportRect(ancestor);
        if ((clipX && !(port.Width > 0)) || (clipY && !(port.Height > 0)))
            return (Rect.Empty, Rect.Empty, true, true);

        int axes = RenderPipeline.ScrollAxes(ancestor);
        bool scrollX = clipX && (axes & RenderPipeline.UserScrollX) != 0;
        bool scrollY = clipY && (axes & RenderPipeline.UserScrollY) != 0;
        var reach = port;
        if ((scrollX || scrollY) && ancestor._scroll is { } c)
        {
            // 内容坐标减去平移量即当前位置：可到达范围是视口向两侧各延伸剩余的滚动量
            double endX = scrollX ? c.TranslationX(c.MaxOffsetX) : 0;
            double left = scrollX ? c._appliedX - Math.Min(0, endX) : 0, right = scrollX ? Math.Max(0, endX) - c._appliedX : 0;
            double top = scrollY ? c._appliedY : 0, bottom = scrollY ? c.MaxOffsetY - c._appliedY : 0;
            reach = Rect.FromLTRB(port.Left - (float)Math.Max(0, left), port.Top - (float)Math.Max(0, top),
                port.Right + (float)Math.Max(0, right), port.Bottom + (float)Math.Max(0, bottom));
        }

        // 根的滚动视口就是窗口客户区，不受根元素自身的变换影响
        if (!isRoot)
        {
            var transform = pipeline.GetElementTransform(ancestor);
            if (!transform.IsIdentity)
            {
                port = port.TransformBounds(transform);
                reach = reach.TransformBounds(transform);
                if (transform.M12 != 0 || transform.M21 != 0) clipX = clipY = true;
            }
        }

        return (port, reach, clipX, clipY);
    }

    /// <summary>按祖先裁剪盒同时更新当前可见区域（<paramref name="visible"/>）与可滚动到达区域（<paramref name="reachable"/>）。</summary>
    void ClipToAncestor(Element ancestor, RenderPipeline pipeline,
        ref Rect visible, ref bool hasVisible, ref Rect reachable, ref bool hasReachable)
    {
        bool isRoot = ancestor.Parent is null;
        bool clipX = true, clipY = true;
        if (!isRoot)
        {
            if (ancestor.Render is not { HasBox: true, Style: { } style } || style.Display == CssDisplay.Contents) return;
            clipX = style.OverflowX != CssOverflow.Visible;
            clipY = style.OverflowY != CssOverflow.Visible;
            if (!clipX && !clipY) return;
        }

        if (!_clipCache.TryGetValue(ancestor, out var clip))
        {
            clip = GetClip(ancestor, pipeline, isRoot, clipX, clipY);
            _clipCache.Add(ancestor, clip);
        }
        Rect port = clip.Port, reach = clip.Reach;
        clipX = clip.ClipX;
        clipY = clip.ClipY;
        if (hasVisible)
        {
            float vl = clipX ? Math.Max(visible.Left, port.Left) : visible.Left;
            float vt = clipY ? Math.Max(visible.Top, port.Top) : visible.Top;
            float vr = clipX ? Math.Min(visible.Right, port.Right) : visible.Right;
            float vb = clipY ? Math.Min(visible.Bottom, port.Bottom) : visible.Bottom;
            if (vr > vl && vb > vt) visible = Rect.FromLTRB(vl, vt, vr, vb);
            else { hasVisible = false; visible = Rect.Empty; }
        }

        if (hasReachable)
        {
            float rl = clipX ? Math.Max(reachable.Left, reach.Left) : reachable.Left;
            float rt = clipY ? Math.Max(reachable.Top, reach.Top) : reachable.Top;
            float rr = clipX ? Math.Min(reachable.Right, reach.Right) : reachable.Right;
            float rb = clipY ? Math.Min(reachable.Bottom, reach.Bottom) : reachable.Bottom;
            if (!(rr > rl && rb > rt))
            {
                hasReachable = false;
                reachable = Rect.Empty;
                return;
            }

            // 还能滚动的轴上，内容可以停在视口内的任意位置：对外层祖先按整个视口计算
            if (clipX && (reach.Left < port.Left || reach.Right > port.Right)) (rl, rr) = (port.Left, port.Right);
            if (clipY && (reach.Top < port.Top || reach.Bottom > port.Bottom)) (rt, rb) = (port.Top, port.Bottom);
            reachable = Rect.FromLTRB(rl, rt, rr, rb);
        }
    }
}
