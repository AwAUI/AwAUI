using System;

namespace AwAUI.Platform;

/// <summary>
/// 窗口接收指针和触摸输入的客户区矩形集合，使用逻辑像素。集合外的输入由系统投递给下层窗口。
/// 各矩形取并集，空集合表示整窗穿透；将窗口的输入区域设为 null 可恢复默认命中行为。
/// </summary>
public sealed class WindowInputRegion : IEquatable<WindowInputRegion>
{
    readonly Rect[] _rectangles;

    public static WindowInputRegion Empty { get; } = new();

    public WindowInputRegion(params ReadOnlySpan<Rect> rectangles)
    {
        foreach (var rect in rectangles)
            if (!rect.IsFinite || !float.IsFinite(rect.Right) || !float.IsFinite(rect.Bottom))
                throw new ArgumentOutOfRangeException(nameof(rectangles));
        _rectangles = rectangles.ToArray();
    }

    public ReadOnlySpan<Rect> Rectangles => _rectangles;

    public bool Equals(WindowInputRegion? other) =>
        ReferenceEquals(this, other) || (other is not null && Rectangles.SequenceEqual(other.Rectangles));

    public override bool Equals(object? obj) => obj is WindowInputRegion region && Equals(region);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var rect in _rectangles) hash.Add(rect);
        return hash.ToHashCode();
    }
}
