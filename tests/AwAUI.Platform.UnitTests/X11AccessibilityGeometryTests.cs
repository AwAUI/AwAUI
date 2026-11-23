using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

/// <summary>快照边界 ↔ AT-SPI Component 坐标系（屏幕 / 窗口 / 父）与命中测试。</summary>
public class X11AccessibilityGeometryTests
{
    static readonly Rect Bounds = new Rect(10, 20, 100, 50);
    static readonly Point WindowPosition = new Point(30, 40);

    [Fact]
    public void Screen_extents_add_the_window_origin_and_scale()
    {
        X11AccessibilityGeometry.ToExtents(Bounds, null, X11AccessibilityGeometry.CoordScreen,
            WindowPosition, 2.0, out int x, out int y, out int w, out int h);
        Assert.Equal(80, x);   // (10 + 30) * 2
        Assert.Equal(120, y);  // (20 + 40) * 2
        Assert.Equal(200, w);
        Assert.Equal(100, h);
    }

    [Fact]
    public void Window_and_parent_coordinates_are_relative()
    {
        X11AccessibilityGeometry.ToExtents(Bounds, null, X11AccessibilityGeometry.CoordWindow,
            WindowPosition, 2.0, out int x, out int y, out int w, out int h);
        Assert.Equal(20, x);
        Assert.Equal(40, y);
        Assert.Equal(200, w);
        Assert.Equal(100, h);

        var parent = new Rect(5, 5, 50, 50);
        X11AccessibilityGeometry.ToExtents(Bounds, parent, X11AccessibilityGeometry.CoordParent,
            WindowPosition, 2.0, out x, out y, out w, out h);
        Assert.Equal(10, x);  // (10 - 5) * 2
        Assert.Equal(30, y);  // (20 - 5) * 2
    }

    [Fact]
    public void Non_positive_scale_falls_back_to_one()
    {
        X11AccessibilityGeometry.ToExtents(Bounds, null, X11AccessibilityGeometry.CoordWindow,
            WindowPosition, 0, out int x, out int y, out int w, out int h);
        Assert.Equal(10, x);
        Assert.Equal(20, y);
        Assert.Equal(100, w);
        Assert.Equal(50, h);
    }

    [Fact]
    public void Contains_converts_the_point_into_client_coordinates()
    {
        Assert.True(X11AccessibilityGeometry.Contains(Bounds, null, X11AccessibilityGeometry.CoordScreen,
            WindowPosition, 2.0, 100, 200)); // 客户端逻辑点 (20, 60)
        Assert.False(X11AccessibilityGeometry.Contains(Bounds, null, X11AccessibilityGeometry.CoordScreen,
            WindowPosition, 2.0, 20, 20)); // 客户端逻辑点 (-20, -30)
        Assert.True(X11AccessibilityGeometry.Contains(Bounds, null, X11AccessibilityGeometry.CoordWindow,
            WindowPosition, 1.0, 10, 20));
        Assert.False(X11AccessibilityGeometry.Contains(Bounds, null, X11AccessibilityGeometry.CoordWindow,
            WindowPosition, 1.0, 110, 20)); // 右边界开区间
    }

    [Fact]
    public void Hit_test_prefers_the_smallest_visible_node()
    {
        var snapshot = new AccessibilitySnapshot
        {
            Version = 1,
            RootId = "root",
            Nodes = new List<AccessibilityNodeSnapshot>
            {
                new AccessibilityNodeSnapshot
                {
                    Id = "root", Role = "root", Bounds = new Rect(0, 0, 200, 100),
                    ChildIds = new[] { "child", "hidden" },
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "child", Role = "button", ParentId = "root", Bounds = new Rect(10, 20, 50, 20),
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "hidden", Role = "button", ParentId = "root", Bounds = new Rect(10, 20, 10, 10),
                    States = new[] { "hidden" },
                },
            },
        };
        Assert.Equal("child", X11AccessibilityGeometry.HitTest(snapshot, X11AccessibilityGeometry.CoordWindow,
            Point.Zero, 1.0, 15, 25));
        Assert.Equal("root", X11AccessibilityGeometry.HitTest(snapshot, X11AccessibilityGeometry.CoordWindow,
            Point.Zero, 1.0, 150, 80));
        Assert.Null(X11AccessibilityGeometry.HitTest(snapshot, X11AccessibilityGeometry.CoordWindow,
            Point.Zero, 1.0, 500, 500));
    }
}
