using System;
using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.X11;

/// <summary>
/// 快照边界（窗口客户区逻辑坐标）↔ AT-SPI Component 的屏幕 / 窗口 / 父坐标（设备像素）。
/// 纯函数，单测覆盖。AT-SPI 的坐标单位是像素，框架的边界是逻辑像素，因此乘以窗口缩放。
/// </summary>
internal static class X11AccessibilityGeometry
{
    /// <summary>AT-SPI <c>AtspiCoordType</c>。</summary>
    public const int CoordScreen = 0;
    public const int CoordWindow = 1;
    public const int CoordParent = 2;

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
            if (LinuxAtSpiMapping.HasState(node, "hidden")) continue;
            if (node.Bounds.IsEmpty) continue;
            Rect? parent = null;
            if (node.ParentId is string parentId)
            {
                var parentNode = snapshot.Find(parentId);
                if (parentNode is not null) parent = parentNode.Bounds;
            }
            if (!Contains(node.Bounds, parent, coordType, windowPosition, scale, px, py)) continue;
            double area = (double)node.Bounds.Width * node.Bounds.Height;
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
