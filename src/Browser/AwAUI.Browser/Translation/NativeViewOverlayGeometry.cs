using System;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary>
/// 原生子视图覆盖层（design/31 §2.1 的 Web 实现）的纯几何换算：把 <see cref="NativeViewLayout"/>
/// （窗口客户区逻辑像素 = canvas 的 CSS 像素）换算为 JS 端裁剪容器与内层 DOM 元素的 CSS 矩形。
/// <para>
/// 外层裁剪容器（<c>overflow: hidden</c>）取 <see cref="NativeViewLayout.ClipRect"/>，内层元素相对容器偏移
/// <c>Bounds - ClipRect.TopLeft</c>。四条边按 <see cref="NativeViewLayout.RenderScale"/> 吸附到设备像素网格，
/// 使 iframe / video 与 canvas 的像素对齐，避免半像素模糊与相邻视图之间的缝隙。
/// </para>
/// </summary>
internal static class NativeViewOverlayGeometry
{
    /// <summary>CSS 坐标的幅度上限（与 <see cref="DomProtocol.MaxCoordinate"/> 一致）。</summary>
    const double MaxCoordinate = DomProtocol.MaxCoordinate;

    /// <summary>一帧换算结果。全部为 canvas 边框盒左上角为原点的 CSS 像素。</summary>
    internal readonly struct Frame : IEquatable<Frame>
    {
        public Frame(bool isVisible, double clipX, double clipY, double clipWidth, double clipHeight,
            double childX, double childY, double childWidth, double childHeight,
            NativeViewCornerRadius radius, int zOrder)
        {
            IsVisible = isVisible;
            ClipX = clipX;
            ClipY = clipY;
            ClipWidth = clipWidth;
            ClipHeight = clipHeight;
            ChildX = childX;
            ChildY = childY;
            ChildWidth = childWidth;
            ChildHeight = childHeight;
            Radius = radius;
            ZOrder = zOrder;
        }

        public bool IsVisible { get; }
        public double ClipX { get; }
        public double ClipY { get; }
        public double ClipWidth { get; }
        public double ClipHeight { get; }

        /// <summary>内层元素相对裁剪容器左上角的位置。</summary>
        public double ChildX { get; }
        public double ChildY { get; }
        public double ChildWidth { get; }
        public double ChildHeight { get; }

        /// <summary>裁剪容器的四角圆角（CSS <c>border-radius</c>）。</summary>
        public NativeViewCornerRadius Radius { get; }

        /// <summary>容器的 CSS <c>z-index</c>（同一窗口内值越大越靠上）。</summary>
        public int ZOrder { get; }

        public static Frame Hidden(int zOrder) => new(false, 0, 0, 0, 0, 0, 0, 0, 0, NativeViewCornerRadius.Zero, zOrder);

        public bool Equals(Frame other) =>
            IsVisible == other.IsVisible
            && ClipX.Equals(other.ClipX) && ClipY.Equals(other.ClipY)
            && ClipWidth.Equals(other.ClipWidth) && ClipHeight.Equals(other.ClipHeight)
            && ChildX.Equals(other.ChildX) && ChildY.Equals(other.ChildY)
            && ChildWidth.Equals(other.ChildWidth) && ChildHeight.Equals(other.ChildHeight)
            && Radius.Equals(other.Radius) && ZOrder == other.ZOrder;

        public override bool Equals(object? obj) => obj is Frame other && Equals(other);

        public override int GetHashCode() =>
            unchecked((ClipX.GetHashCode() * 397) ^ ClipY.GetHashCode() ^ (ChildWidth.GetHashCode() * 31) ^ ZOrder);
    }

    /// <summary>
    /// 把一帧布局换算为 CSS 矩形。不可见、边界为空、裁剪为空或与边界不相交时返回 <see cref="Frame.Hidden"/>。
    /// 非有限坐标（NaN / ±∞）视为不可见，不会把非法值写进 DOM 样式。
    /// </summary>
    public static Frame Compute(in NativeViewLayout layout)
    {
        int z = layout.ZOrder < 0 ? 0 : layout.ZOrder;
        var bounds = layout.Bounds;
        var clip = layout.ClipRect;
        if (!layout.IsVisible || !IsUsable(bounds) || !IsUsable(clip)) return Frame.Hidden(z);

        double scale = layout.RenderScale > 0 && DomProtocol.IsFinite(layout.RenderScale) ? layout.RenderScale : 1;

        // 有效裁剪框 = 裁剪 ∩ 边界：原生视图不会画到自身边界之外
        double cl = Snap(Math.Max(clip.Left, bounds.Left), scale);
        double ct = Snap(Math.Max(clip.Top, bounds.Top), scale);
        double cr = Snap(Math.Min(clip.Right, bounds.Right), scale);
        double cb = Snap(Math.Min(clip.Bottom, bounds.Bottom), scale);
        if (!(cr > cl) || !(cb > ct)) return Frame.Hidden(z);

        double bl = Snap(bounds.Left, scale);
        double bt = Snap(bounds.Top, scale);
        double br = Snap(bounds.Right, scale);
        double bb = Snap(bounds.Bottom, scale);
        if (!(br > bl) || !(bb > bt)) return Frame.Hidden(z);

        return new Frame(true,
            cl, ct, cr - cl, cb - ct,
            bl - cl, bt - ct, br - bl, bb - bt,
            layout.ClipRadius, z);
    }

    /// <summary>把逻辑坐标吸附到最近的设备像素边界（<c>round(v·scale) / scale</c>），并限制幅度。</summary>
    public static double Snap(double logical, double scale)
    {
        if (!DomProtocol.IsFinite(logical)) return 0;
        if (logical > MaxCoordinate) logical = MaxCoordinate;
        else if (logical < -MaxCoordinate) logical = -MaxCoordinate;
        if (!(scale > 0) || !DomProtocol.IsFinite(scale)) return logical;
        return Math.Round(logical * scale, MidpointRounding.AwayFromZero) / scale;
    }

    /// <summary><see cref="NativeViewHandle.Handle"/> 中的 DOM 视图编号（JS 端 <c>globalThis.__awauiNativeViews</c> 的键）；非法时为 0。</summary>
    public static int ViewIdOf(NativeViewHandle handle)
    {
        long raw = handle.Handle.ToInt64();
        return raw > 0 && raw <= int.MaxValue ? (int)raw : 0;
    }

    static bool IsUsable(Rect r) =>
        DomProtocol.IsFinite(r.X) && DomProtocol.IsFinite(r.Y)
        && DomProtocol.IsFinite(r.Width) && DomProtocol.IsFinite(r.Height)
        && !r.IsEmpty;
}
