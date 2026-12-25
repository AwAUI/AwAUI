using System;
using AwAUI.Platform;

namespace AwAUI.Linux.Shared;

/// <summary>
/// 快照边界（窗口客户区逻辑坐标）↔ AT-SPI Component 的屏幕 / 窗口 / 父坐标（设备像素）。
/// 纯函数，单测覆盖。AT-SPI 的坐标单位是像素，框架的边界是逻辑像素，因此乘以窗口缩放。
/// <para>
/// X11 传入窗口在根窗口中的位置；Wayland 没有全局屏幕坐标，传 <see cref="WaylandWindowPosition"/>（原点），
/// 于是屏幕坐标与窗口坐标相同。
/// </para>
/// </summary>
internal static class LinuxAtSpiGeometry
{
    /// <summary>AT-SPI <c>AtspiCoordType</c>。</summary>
    public const int CoordScreen = 0;
    public const int CoordWindow = 1;
    public const int CoordParent = 2;

    /// <summary>Wayland 不暴露窗口的全局位置：屏幕坐标按窗口坐标处理。</summary>
    public static readonly Point WaylandWindowPosition = default;

    /// <summary>
    /// 文本 [<paramref name="start"/>, <paramref name="end"/>) 的近似外接矩形：快照只有整个节点的边界，
    /// 因此按字符数等分宽度；至少覆盖一个字符。
    /// </summary>
    public static Rect TextRangeBounds(Rect bounds, int textLength, int start, int end)
    {
        int length = Math.Max(1, textLength);
        int from = Math.Max(0, Math.Min(start, textLength));
        int to = Math.Max(from + 1, Math.Min(end, textLength));
        float charWidth = bounds.Width / length;
        return new Rect(bounds.X + from * charWidth, bounds.Y,
            Math.Max(0, (to - from) * charWidth), bounds.Height);
    }

    /// <summary>把快照边界换算为指定坐标系的 (x, y, width, height) 像素值。</summary>
    public static void ToExtents(Rect bounds, Rect? parentBounds, int coordType, Point windowPosition,
        double scale, out int x, out int y, out int width, out int height)
    {
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1;
        float originX;
        float originY;
        switch (coordType)
        {
            case CoordScreen:
                originX = bounds.X + windowPosition.X;
                originY = bounds.Y + windowPosition.Y;
                break;
            case CoordParent when parentBounds is Rect parent:
                originX = bounds.X - parent.X;
                originY = bounds.Y - parent.Y;
                break;
            default:
                originX = bounds.X;
                originY = bounds.Y;
                break;
        }
        x = Round(originX * scale);
        y = Round(originY * scale);
        width = Round(bounds.Width * scale);
        height = Round(bounds.Height * scale);
    }

    /// <summary>点是否落在节点边界内；输入点是 <paramref name="coordType"/> 坐标系的像素。</summary>
    public static bool Contains(Rect bounds, Rect? parentBounds, int coordType, Point windowPosition,
        double scale, int px, int py)
    {
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1;
        double localX = px / scale;
        double localY = py / scale;
        switch (coordType)
        {
            case CoordScreen:
                localX -= windowPosition.X;
                localY -= windowPosition.Y;
                break;
            case CoordParent when parentBounds is Rect parent:
                localX += parent.X;
                localY += parent.Y;
                break;
        }
        return localX >= bounds.X && localX < bounds.Right && localY >= bounds.Y && localY < bounds.Bottom;
    }

    /// <summary>在快照里按点做命中测试，返回面积最小的可见节点；没有命中时为 null。</summary>
    public static string? HitTest(AccessibilitySnapshot snapshot, int coordType, Point windowPosition,
        double scale, int px, int py)
    {
        if (snapshot is null) return null;
        string? best = null;
        double bestArea = double.MaxValue;
        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            if (node.IsOffscreen || LinuxAtSpiMapping.HasState(node, "hidden")) continue;
            var effective = node.VisibleBounds ?? node.Bounds;
            if (!effective.IsFinite || effective.IsEmpty) continue;
            Rect? parent = null;
            if (node.ParentId is string parentId)
            {
                var parentNode = snapshot.Find(parentId);
                if (parentNode is not null) parent = parentNode.Bounds;
            }
            if (!Contains(effective, parent, coordType, windowPosition, scale, px, py)) continue;
            double area = (double)effective.Width * effective.Height;
            if (area < bestArea)
            {
                bestArea = area;
                best = node.Id;
            }
        }
        return best;
    }

    static int Round(double value)
    {
        if (double.IsNaN(value)) return 0;
        if (value > int.MaxValue) return int.MaxValue;
        if (value < int.MinValue) return int.MinValue;
        return (int)Math.Round(value);
    }
}
