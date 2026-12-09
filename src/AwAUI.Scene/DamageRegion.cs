using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace AwAUI.Scene;

/// <summary>
/// 受损区域：一组设备像素矩形（design/18 的 <c>DirtyRegion</c>）。不可变；合并操作返回新实例。
/// <para>
/// 损伤矩形都相对于渲染目标（设备像素）。<see cref="Union(PixelRect)"/> 只追加矩形，<see cref="Coalesce"/>
/// 才把相交的矩形合并成一个，因此「上一帧的旧位置」与「这一帧的新位置」可以分别保留，供后端按矩形重画。
/// </para>
/// </summary>
[System.Runtime.CompilerServices.CollectionBuilder(typeof(DamageRegionBuilder), nameof(DamageRegionBuilder.Create))]
public sealed class DamageRegion
{
    static readonly ReadOnlyCollection<PixelRect> s_empty = new(Array.Empty<PixelRect>());

    public static DamageRegion Empty { get; } = new();

    readonly ReadOnlyCollection<PixelRect> _rects;

    public DamageRegion() => _rects = s_empty;

    DamageRegion(PixelRect[] nonEmptyOwned) =>
        _rects = nonEmptyOwned.Length == 0 ? s_empty : new ReadOnlyCollection<PixelRect>(nonEmptyOwned);

    public DamageRegion(ReadOnlySpan<PixelRect> rects)
    {
        int count = 0;
        for (int i = 0; i < rects.Length; i++)
            if (!rects[i].IsEmpty) count++;
        if (count == 0)
        {
            _rects = s_empty;
            return;
        }
        var arr = new PixelRect[count];
        int k = 0;
        for (int i = 0; i < rects.Length; i++)
            if (!rects[i].IsEmpty) arr[k++] = rects[i];
        _rects = new ReadOnlyCollection<PixelRect>(arr);
    }

    public DamageRegion(IEnumerable<PixelRect>? rects)
    {
        if (rects is null)
        {
            _rects = s_empty;
            return;
        }

        var list = new List<PixelRect>();
        if (rects is ICollection<PixelRect> collection) list.Capacity = collection.Count;
        foreach (var rect in rects)
            if (!rect.IsEmpty) list.Add(rect);
        _rects = list.Count == 0 ? s_empty : new ReadOnlyCollection<PixelRect>(list.ToArray());
    }

    /// <summary>内部用：调用方保证所有矩形非空。</summary>
    DamageRegion(IReadOnlyList<PixelRect> rects)
    {
        var list = new PixelRect[rects.Count];
        for (int i = 0; i < list.Length; i++) list[i] = rects[i];
        _rects = list.Length == 0 ? s_empty : new ReadOnlyCollection<PixelRect>(list);
    }

    /// <summary>损伤矩形列表（可能为空）。</summary>
    public IReadOnlyList<PixelRect> Rects => _rects;

    public int Count => _rects.Count;
    public bool IsEmpty => _rects.Count == 0;

    /// <summary>所有矩形的并集包围盒；为空时是 <see cref="PixelRect"/> 的默认值。</summary>
    public PixelRect Bounds
    {
        get
        {
            var bounds = default(PixelRect);
            for (int i = 0; i < _rects.Count; i++) bounds = bounds.Union(_rects[i]);
            return bounds;
        }
    }

    /// <summary>各矩形面积之和（长整型；矩形之间可能重叠，所以不是覆盖面积）。</summary>
    public long Area
    {
        get
        {
            long area = 0;
            for (int i = 0; i < _rects.Count; i++)
                area += (long)_rects[i].Width * _rects[i].Height;
            return area;
        }
    }

    public static DamageRegion FromRect(PixelRect rect) =>
        rect.IsEmpty ? Empty : new DamageRegion(new[] { rect });

    public static DamageRegion FromRects(IEnumerable<PixelRect>? rects) => new(rects);

    /// <summary>整个目标。</summary>
    public static DamageRegion Full(PixelSize size) =>
        size.IsEmpty ? new DamageRegion() : FromRect(new PixelRect(0, 0, size.Width, size.Height));

    /// <summary>追加一个矩形。</summary>
    public DamageRegion Union(PixelRect rect)
    {
        if (rect.IsEmpty) return this;
        var list = new PixelRect[_rects.Count + 1];
        for (int i = 0; i < _rects.Count; i++) list[i] = _rects[i];
        list[list.Length - 1] = rect;
        return new DamageRegion(list);
    }

    /// <summary>与另一个损伤区域求并（追加对方的全部矩形）。</summary>
    public DamageRegion Union(DamageRegion? other)
    {
        if (other is null || other.IsEmpty) return this;
        if (IsEmpty) return other;
        var list = new PixelRect[_rects.Count + other._rects.Count];
        for (int i = 0; i < _rects.Count; i++) list[i] = _rects[i];
        for (int i = 0; i < other._rects.Count; i++) list[_rects.Count + i] = other._rects[i];
        return new DamageRegion(list);
    }

    /// <summary>与 <see cref="Union(PixelRect)"/> 相同（「合并损伤矩形」的别名）。</summary>
    public DamageRegion Merge(PixelRect rect) => Union(rect);

    /// <summary>把相交的矩形合并成它们的包围盒，直到没有相交的矩形为止。用于把损伤列表压小。</summary>
    public DamageRegion Coalesce()
    {
        if (_rects.Count < 2) return this;

        var list = new List<PixelRect>(_rects);
        mergePass:
        while (true)
        {
            for (int i = 0; i < list.Count; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    if (!list[i].Intersects(list[j])) continue;
                    list[i] = list[i].Union(list[j]);
                    list.RemoveAt(j);
                    continue mergePass;
                }
            }
            break;
        }

        return list.Count == _rects.Count ? this : new DamageRegion(list.ToArray());
    }

    public override string ToString() =>
        IsEmpty ? "damage[none]" : FormattableString.Invariant($"damage[{_rects.Count} rects, bounds={Bounds}]");
}

public static class DamageRegionBuilder
{
    public static DamageRegion Create(ReadOnlySpan<PixelRect> rects) => rects.Length == 0 ? DamageRegion.Empty : new DamageRegion(rects);
}

internal static class PixelRectExtensions
{
    /// <summary>两个像素矩形是否真正相交（半开区间；仅接触边不算）。</summary>
    public static bool Intersects(this PixelRect a, PixelRect b) =>
        a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;
}
