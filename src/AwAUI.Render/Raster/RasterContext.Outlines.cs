using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    // Only the submitting context writes these contours, before publishing the
    // first band. The workers retain their own sinks and rasterizer edge tables.
    sealed partial class BatchPlan
    {
        const int MaxOutlines = 4;
        readonly List<Outline> _outlines = [with(capacity: 2)];
        int _outlineCount;
        int _markerCommand;
        PolyList? _markers;
        Rasterizer.EdgeIndex? _markerEdges;
        public Rasterizer.EdgeIndex? MarkerIndex { get; private set; }
        Point[] _centers = [];
        int _centerCount;
        float _radius;
        PixelRect _markerWindow;

        sealed class Outline
        {
            public int Command;
            public Rect Bounds;
            public readonly PolyList Polygon = new();
            readonly Rasterizer.EdgeIndex _edges = new();
            public Rasterizer.EdgeIndex? Index { get; private set; }
            PixelRect _indexedWindow;
            Point[] _points = [];
            int _length;
            Stroke? _stroke;

            public void Prepare(RasterContext owner, int command, scoped ReadOnlySpan<Point> points, Stroke stroke)
            {
                Command = command;
                // FinishReusing can overwrite the same command buffer in place.
                // Compare point bits, not the address or the DisplayList identity.
                if (_indexedWindow == owner._window && stroke == _stroke && _length == points.Length &&
                    MemoryMarshal.AsBytes(points).SequenceEqual(MemoryMarshal.AsBytes(_points.AsSpan(0, _length)))) return;
                _stroke = null;
                Bounds = StrokeBounds(points, stroke);
                owner.LoadPolyline(points);
                Polygon.Clear();
                Stroker.Stroke(owner._polylines, stroke, Flattener.DefaultTolerance, Polygon,
                    null, owner._strokePoints, owner._strokeDirections);
                if (_points.Length < points.Length) _points = new Point[BitOperations.RoundUpToPowerOf2((uint)points.Length)];
                points.CopyTo(_points);
                _length = points.Length;
                // The polygon is already shared. Index it once in its own
                // pixel window instead of allocating edge bins on each lane.
                _indexedWindow = owner._window;
                Index = null;
                if (Polygon.ContourCount == 1 && Polygon.TryGetBounds(out float l, out float t, out float r, out float b))
                {
                    var window = PixelRect.RoundOut(Rect.FromLTRB(l, t, r, b)).Intersect(_indexedWindow);
                    if (_edges.Prepare(Polygon, window)) Index = _edges;
                }
                else if (_edges.PrepareContours(Polygon, _indexedWindow)) Index = _edges;
                _stroke = stroke;
            }
        }

        void PrepareOutlines(RasterContext owner, DisplayList list)
        {
            var reader = list.GetReader();
            while (reader.MoveNext())
            {
                // A marker union is one nonzero fill. Share its flattened input,
                // never blend overlapping circles individually.
                if (reader.Op == DrawOp.FillCircleUnion && _markerCommand < 0 && reader.GetPoints().Length is >= 256 and <= 4096)
                {
                    PrepareMarkers(owner, reader.Index, reader.GetPoints(), reader.Read<FillBatchCmd>().Radius);
                    continue;
                }
                if (reader.Op != DrawOp.DrawPolyline) continue;
                var points = reader.GetPoints();
                if (points.Length < 2) continue;
                if (_outlines.Count == _outlineCount) _outlines.Add(new Outline());
                var line = reader.Read<DrawPolylineCmd>();
                _outlines[_outlineCount++].Prepare(owner, reader.Index, points, reader.GetResource<Stroke>(line.StrokeRef));
            }
        }

        void PrepareMarkers(RasterContext owner, int command, scoped ReadOnlySpan<Point> points, float radius)
        {
            _markerCommand = command;
            if (_markerWindow == owner._window && radius == _radius && _centerCount == points.Length &&
                MemoryMarshal.AsBytes(points).SequenceEqual(MemoryMarshal.AsBytes(_centers.AsSpan(0, _centerCount)))) return;
            _centerCount = 0;
            var builder = (owner._circleUnion ??= new()).GetBuilder(points, radius);
            (_markers ??= new PolyList()).Clear();
            Flattener.FlattenToPolygons(builder.WrittenVerbs, builder.WrittenPoints, Matrix3x2.Identity,
                Flattener.DefaultTolerance, _markers, CullRect.FromPixels(owner._window, 1));
            var edges = _markerEdges ??= new Rasterizer.EdgeIndex();
            MarkerIndex = edges.PrepareContours(_markers, owner._window) ? edges : null;
            if (_centers.Length < points.Length) _centers = new Point[BitOperations.RoundUpToPowerOf2((uint)points.Length)];
            points.CopyTo(_centers);
            _centerCount = points.Length;
            _radius = radius;
            _markerWindow = owner._window;
        }

        public PolyList? MarkerPolygon(int command) => command == _markerCommand ? _markers : null;

        public bool DrawOutline(RasterContext context, int command, in PaintData paint, bool aa)
        {
            for (int i = 0; i < _outlineCount; i++)
            {
                var outline = _outlines[i];
                if (outline.Command != command) continue;
                if (context.IntersectsClip(outline.Bounds) && context.PrepareSink(paint, null) is { } sink)
                    context._rasterizer.Fill(outline.Polygon, FillRule.NonZero, aa, context._state.Clip.Bounds, context._window, sink, index: outline.Index);
                return true;
            }
            return false;
        }
    }
}
