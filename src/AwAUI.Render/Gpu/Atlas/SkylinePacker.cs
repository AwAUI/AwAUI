using System;
using System.Collections.Generic;

namespace AwAUI.Render.Gpu.Atlas;

/// <summary>
/// 天际线（skyline）矩形装箱：维护一条按 x 排序的「天际线」，新矩形放在使其顶边最低的位置（bottom-left 规则）。
/// 每次插入 O(段数)，段数不超过宽度；适合字形、路径掩码这类大小相近、持续插入的小矩形。
/// 不支持单独删除：图集按页整体淘汰后 <see cref="Reset"/>。
/// </summary>
internal sealed class SkylinePacker
{
    struct Segment
    {
        public int X, Y, Width;
        public Segment(int x, int y, int width) { X = x; Y = y; Width = width; }
    }

    readonly List<Segment> _skyline = new();

    public SkylinePacker(int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        Width = width;
        Height = height;
        Reset();
    }

    public int Width { get; }
    public int Height { get; private set; }

    /// <summary>保持行宽和现有天际线，向下扩展可用区域。</summary>
    public void GrowHeight(int height)
    {
        if (height < Height) throw new ArgumentOutOfRangeException(nameof(height));
        Height = height;
    }

    /// <summary>已放入矩形的总面积（像素）。</summary>
    public long UsedArea { get; private set; }

    /// <summary>天际线段数（测试与诊断用）。</summary>
    public int SegmentCount => _skyline.Count;

    /// <summary>读取第 <paramref name="index"/> 段（测试校验用）。</summary>
    internal (int X, int Y, int Width) GetSegment(int index)
    {
        var s = _skyline[index];
        return (s.X, s.Y, s.Width);
    }

    public void Reset()
    {
        _skyline.Clear();
        _skyline.Add(new Segment(0, 0, Width));
        UsedArea = 0;
    }

    internal void Clear()
    {
        _skyline.Clear();
        _skyline.TrimExcess();
        UsedArea = 0;
    }

    /// <summary>放入 <paramref name="width"/> × <paramref name="height"/> 的矩形；放不下时返回 false。</summary>
    public bool TryPack(int width, int height, out int x, out int y)
    {
        x = y = 0;
        if (width <= 0 || height <= 0 || width > Width || height > Height) return false;

        int bestIndex = -1, bestTop = int.MaxValue, bestWidth = int.MaxValue, bestY = 0;
        int maxX = Width - width;
        int count = _skyline.Count;
        for (int i = 0; i < count; i++)
        {
            var seg = _skyline[i];
            if (seg.X > maxX) break;
            int maxTop = bestTop < int.MaxValue ? (seg.Width < bestWidth ? bestTop : bestTop - 1) : Height;
            int maxY = maxTop - height;
            if (seg.Y > maxY) continue;
            if (!Fits(i, width, maxY, out int top)) continue;
            bestIndex = i;
            bestTop = top + height;
            bestWidth = seg.Width;
            bestY = top;
        }
        if (bestIndex < 0) return false;

        x = _skyline[bestIndex].X;
        y = bestY;
        Place(bestIndex, x, y + height, width);
        UsedArea += (long)width * height;
        return true;
    }

    /// <summary>以第 <paramref name="index"/> 段的左端为起点放 width 宽时，矩形底边要落在的高度（超过 <paramref name="maxY"/> 时立即早退）。</summary>
    bool Fits(int index, int width, int maxY, out int top)
    {
        top = 0;
        int remaining = width;
        for (int i = index; remaining > 0; i++)
        {
            var s = _skyline[i];
            if (s.Y > maxY) return false;
            if (s.Y > top) top = s.Y;
            remaining -= s.Width;
        }
        return true;
    }

    void Place(int index, int x, int y, int width)
    {
        int end = x + width;
        int j = index;
        while (j < _skyline.Count && _skyline[j].X + _skyline[j].Width <= end)
            j++;

        if (j < _skyline.Count && _skyline[j].X < end)
        {
            var partial = _skyline[j];
            _skyline[j] = new Segment(end, partial.Y, partial.X + partial.Width - end);
        }

        int covered = j - index;
        var placed = new Segment(x, y, width);
        if (covered == 0)
        {
            _skyline.Insert(index, placed);
        }
        else
        {
            _skyline[index] = placed;
            if (covered > 1)
                _skyline.RemoveRange(index + 1, covered - 1);
        }

        // 仅在插入段的左右两个边界做 O(1) 等高合并（其余相邻段在插入前已无等高对）
        if (index + 1 < _skyline.Count && _skyline[index].Y == _skyline[index + 1].Y)
        {
            _skyline[index] = new Segment(_skyline[index].X, _skyline[index].Y, _skyline[index].Width + _skyline[index + 1].Width);
            _skyline.RemoveAt(index + 1);
        }
        if (index > 0 && _skyline[index - 1].Y == _skyline[index].Y)
        {
            _skyline[index - 1] = new Segment(_skyline[index - 1].X, _skyline[index - 1].Y, _skyline[index - 1].Width + _skyline[index].Width);
            _skyline.RemoveAt(index);
        }
    }
}
