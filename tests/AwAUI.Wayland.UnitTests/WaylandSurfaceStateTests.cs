using System;
using System.Collections.Generic;
using AwAUI.Platform;
using static AwAUI.Wayland.WaylandWindow;

namespace AwAUI.Wayland.UnitTests;

public class WaylandSurfaceStateTests
{
    [Fact]
    public void Constraints_compare_by_wire_values_and_never_invert_the_bounds()
    {
        var value = SizeConstraints.Create(60.9, 20, 12, null);
        Assert.Equal(new PixelSize(60, 20), value.Min);
        Assert.Equal(new PixelSize(60, 0), value.Max);
        Assert.Equal(value, SizeConstraints.Create(60.2, 20, 60, double.PositiveInfinity));
        Assert.Equal(default, SizeConstraints.Create(-1, double.NaN, double.NegativeInfinity, null));
        Assert.Equal(int.MaxValue, SizeConstraints.Create(null, null, double.MaxValue, 0).Max.Width);
        var next = SizeConstraints.Create(150, 5, 200, 12);
        Assert.True(SizeConstraints.Exceeds(next.Min, value.Max));
        Assert.True(SizeConstraints.Exceeds(value.Min, next.Max));
        Assert.False(SizeConstraints.Exceeds(next.Min, default));
    }

    [Fact]
    public void Input_compares_the_rounded_union_but_never_confuses_default_and_pass_through()
    {
        var whole = new WindowInputRegion(new Rect(-2, 1, 6, 3));
        var split = new WindowInputRegion(new Rect(0, 1.2f, 4, 2.8f), new Rect(-1.8f, 1, 2, 3),
            new Rect(-1, 1, 2, 2), new Rect(-1, 1, 2, 2));
        var hole = new WindowInputRegion(new Rect(-2, 1, 2, 3), new Rect(1, 1, 3, 3));
        Assert.True(WaylandInputRegion.Equivalent(whole, split));
        Assert.False(WaylandInputRegion.Equivalent(whole, hole));
        Assert.True(WaylandInputRegion.Equivalent(WindowInputRegion.Empty, new WindowInputRegion(new Rect(9, 9, 0, 1))));
        Assert.False(WaylandInputRegion.Equivalent(null, WindowInputRegion.Empty));
        Assert.True(WaylandInputRegion.Equivalent(null, null));
    }

    [Fact]
    public void Sweep_matches_pixel_coverage_across_duplicates_holes_and_pooled_buffers()
    {
        var random = new Random(184);
        for (int test = 0; test < 160; test++)
        {
            var rectangles = new Rect[random.Next(1, 64)];
            var pixels = new HashSet<(int X, int Y)>();
            for (int i = 0; i < rectangles.Length; i++)
            {
                var r = new Rect(random.Next(-9, 9), random.Next(-9, 9), random.Next(1, 6), random.Next(1, 6));
                rectangles[i] = r;
                for (int y = (int)r.Y; y < r.Bottom; y++)
                    for (int x = (int)r.X; x < r.Right; x++)
                        pixels.Add((x, y));
            }

            var source = new WindowInputRegion(rectangles);
            var cells = new Rect[pixels.Count];
            int index = 0;
            foreach (var (x, y) in pixels)
                cells[index++] = new Rect(x, y, 1, 1);
            random.Shuffle(cells);
            Assert.True(WaylandInputRegion.Equivalent(source, new WindowInputRegion(cells)));
            Assert.False(WaylandInputRegion.Equivalent(source, new WindowInputRegion(cells.AsSpan(1))));
        }
    }
}
