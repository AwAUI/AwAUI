using System;
using AwAUI.Graphics;

namespace AwAUI.Render;

// One scratch builder per worker. The software rasterizer reads spans synchronously;
// GPU path jobs use GetPath and freeze any retained keys before reusing this builder.
internal sealed class CircleUnionGeometry
{
    readonly PathBuilder _builder = new();
    Point[] _centers = [];
    float _radius;
    int _count;
    VectorPath? _path;

    public VectorPath GetPath(ReadOnlySpan<Point> centers, float radius)
    {
        var builder = GetBuilder(centers, radius);
        return _path ??= builder.ToPathShared();
    }

    public PathBuilder GetBuilder(ReadOnlySpan<Point> centers, float radius)
    {
        if (radius == _radius && centers.Length == _count &&
            centers.SequenceEqual(_centers.AsSpan(0, _count))) return _builder;

        _path = null;
        _count = 0;
        _builder.Clear();
        foreach (var point in centers) _builder.AddCircle(point, radius);
        if (centers.Length <= 2048)
        {
            if (_centers.Length < centers.Length) _centers = new Point[Math.Max(centers.Length, _centers.Length * 2)];
            centers.CopyTo(_centers);
            _count = centers.Length;
            _radius = radius;
        }
        return _builder;
    }
}
