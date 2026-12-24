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
    /// 元素当前没有可见区域，并且用户滚动也无法让它露出：零尺寸、被折叠的祖先裁掉，或位于窗口与滚动范围之外。
    /// 仅仅滚出视口的内容返回 false，辅助技术仍可到达它。获得焦点的元素始终返回 false；还没有布局时保守地返回 false。
    /// </summary>
    static bool ComputeIsOffscreen(Element element, in Rect bounds)
    {
        if (element.Parent is null || element.IsFocused) return false;
        if (element.Root?.Pipeline is not RenderPipeline pipeline || element.Render?.Style is null) return false;
        if (!(bounds.Width > 0 && bounds.Height > 0)) return true;

        // 沿包含块链逐层求交（规则同 Element.GetClippingRect）；滚动容器按可滚动的范围放宽
        var region = bounds;
        var current = element;
        while (current.Render?.Style is { } style)
        {
            if (style.Position == CssPosition.Fixed) return !IntersectsViewport(region, pipeline);
            var next = current.Parent;
            if (style.Position == CssPosition.Absolute)
            {
                while (next?.Parent is not null && (next.Render?.Style is not { } s || s.Position == CssPosition.Static))
                    next = next.Parent;
            }
            if (next is null) break;
            if (!ClipToReachable(next, pipeline, ref region)) return true;
            if (next.Parent is null) break;
            current = next;
        }
        return false;
    }

    static bool IntersectsViewport(in Rect region, RenderPipeline pipeline) =>
        region.Right > 0 && region.Bottom > 0 && region.Left < pipeline.Viewport.Width && region.Top < pipeline.Viewport.Height;

    /// <summary>把区域限制到祖先裁剪盒内用户能看到的部分；没有剩余时返回 false。</summary>
    static bool ClipToReachable(Element ancestor, RenderPipeline pipeline, ref Rect region)
    {
        bool isRoot = ancestor.Parent is null;
        if (!isRoot)
        {
            if (ancestor.Render is not { HasBox: true, Style: { } style } || style.Display == CssDisplay.Contents) return true;
            if (style.OverflowX == CssOverflow.Visible && style.OverflowY == CssOverflow.Visible) return true;
        }

        var port = pipeline.ScrollViewportRect(ancestor);
        if (!(port.Width > 0 && port.Height > 0)) return false;

        int axes = RenderPipeline.ScrollAxes(ancestor);
        bool scrollX = (axes & RenderPipeline.UserScrollX) != 0, scrollY = (axes & RenderPipeline.UserScrollY) != 0;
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
            }
        }

        float l = Math.Max(region.Left, reach.Left), t = Math.Max(region.Top, reach.Top);
        float r = Math.Min(region.Right, reach.Right), b = Math.Min(region.Bottom, reach.Bottom);
        if (!(r > l && b > t)) return false;

        // 还能滚动的轴上，内容可以停在视口内的任意位置：对外层祖先按整个视口计算
        if (reach.Left < port.Left || reach.Right > port.Right) (l, r) = (port.Left, port.Right);
        if (reach.Top < port.Top || reach.Bottom > port.Bottom) (t, b) = (port.Top, port.Bottom);
        region = Rect.FromLTRB(l, t, r, b);
        return true;
    }
}
