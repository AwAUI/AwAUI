using System;
using AwAUI.Graphics;

namespace AwAUI.Render;

// Owned by one recorder/raster worker. FillPath consumes the view synchronously; no
// shared builder or mutable geometry escapes into a DisplayList. Cache one small run.
internal sealed class CircleUnionGeometry
{
    readonly PathBuilder _builder = new();
    Point[] _centers = [];
    float _radius;
    int _count;
    VectorPath? _path;

    public VectorPath GetPath(ReadOnlySpan<Point> centers, float radius)
    {
        if (_path is not null && radius == _radius && centers.Length == _count &&
            centers.SequenceEqual(_centers.AsSpan(0, _count))) return _path;

        _path = null;
        _builder.Clear();
        foreach (var point in centers) _builder.AddCircle(point, radius);
        var path = _builder.ToPathShared();
        if (centers.Length <= 2048)
        {
            if (_centers.Length < centers.Length) _centers = new Point[Math.Max(centers.Length, _centers.Length * 2)];
            centers.CopyTo(_centers);
            _count = centers.Length;
            _radius = radius;
            _path = path;
        }
        return path;
    }
}
