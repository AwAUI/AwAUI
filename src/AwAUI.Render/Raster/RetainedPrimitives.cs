using System;
using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

/// <summary>
/// A preserved bitmap is the tile store. Keep only the last submitted bytes and
/// immutable resources: both DisplayList and its borrowed buffer can be reused.
/// </summary>
internal sealed class RetainedPrimitives
{
    const int MaxBytes = 128 * 1024;
    const int MinRects = 128;
    const int MinSceneBytes = 768;
    const int TileWidth = 64, TileHeight = 32, MaxRows = 128;
    byte[] _commands = [];
    Stroke[] _resources = [];
    int _length, _resourceCount;
    Color _clear;
    long _version;
    bool _valid, _rectangles;

    public int ReplayUnits { get; private set; }
    public bool FullReplayOnly { get; private set; }
    public void Invalidate() => _valid = false;
    public void Commit(long version)
    {
        _version = version;
        _valid = true;
    }

    public static bool Candidate(DisplayList list) => list.CommandBytes.Length is >= MinSceneBytes and <= MaxBytes &&
        list.Resources.Count <= 16 && (list.CommandCount >= MinRects || list.CommandCount <= 16);

    public bool Prepare(DisplayList list, Color clear, long version, PixelRect window, Span<PixelRect> areas, out int count)
    {
        count = 0;
        var bytes = list.CommandBytes;
        bool same = _valid && _version == version && _clear == clear && _length == bytes.Length &&
            _resourceCount == list.Resources.Count;
        _valid = false;
        for (int i = 0; i < list.Resources.Count; i++)
        {
            if (list.Resources[i] is not Stroke { Dashes: null }) return false;
            if (same && !ReferenceEquals(_resources[i], list.Resources[i])) same = false;
        }
        if (same && bytes.SequenceEqual(_commands.AsSpan(0, _length))) return true;

        // Only compare like-shaped streams. After a changed header, a byte offset
        // no longer necessarily names the same command in the previous frame.
        bool tiled = same && _rectangles && window.Width <= 64 * TileWidth && window.Height <= MaxRows * TileHeight;
        Span<ulong> tiles = stackalloc ulong[MaxRows];
        if (tiled) tiles.Clear();
        int pos = 0, rects = 0, points = 0, changes = 0, rounded = 0, markers = 0, circles = 0;
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            int size = 4 + reader.Payload.Length;
            switch (reader.Op)
            {
                case DrawOp.DrawLines:
                    if (!reader.Read<DrawPolylineCmd>().Paint.IsSolid) return false;
                    if (tiled && !bytes.Slice(pos, size).SequenceEqual(_commands.AsSpan(pos, size))) tiled = false;
                    break;
                // Reuse an identical completed frame only. A marker union is
                // a single nonzero fill, not independent translucent circles.
                case DrawOp.FillCircleUnion:
                    if (!reader.Read<FillBatchCmd>().Paint.IsSolid) return false;
                    markers += reader.GetPoints().Length;
                    tiled = false;
                    break;
                case DrawOp.FillRoundRects:
                    if (!reader.Read<FillBatchCmd>().Paint.IsSolid) return false;
                    rounded += reader.GetRects().Length;
                    tiled = false;
                    break;
                // Independent translucent circles blend in order: like round
                // bars, only an identical completed frame is reused.
                case DrawOp.FillCircles:
                    if (!reader.Read<FillBatchCmd>().Paint.IsSolid) return false;
                    circles += reader.GetPoints().Length;
                    tiled = false;
                    break;
                case DrawOp.FillCircleInstances:
                    circles += reader.GetCircleInstances().Length;
                    tiled = false;
                    break;
                case DrawOp.DrawPolyline:
                    if (!reader.Read<DrawPolylineCmd>().Paint.IsSolid) return false;
                    points += reader.GetPoints().Length;
                    tiled = false;
                    break;
                case DrawOp.FillRect:
                    var cmd = reader.Read<FillRectCmd>();
                    if (!cmd.Paint.IsSolid || !cmd.Rect.IsFinite) return false;
                    rects++;
                    if (!tiled || bytes.Slice(pos, size).SequenceEqual(_commands.AsSpan(pos, size))) break;
                    if (++changes > MinRects || !bytes.Slice(pos, 4).SequenceEqual(_commands.AsSpan(pos, 4)))
                    {
                        tiled = false;
                        break;
                    }
                    Mark(tiles, window, MemoryMarshal.Read<FillRectCmd>(_commands.AsSpan(pos + 4)).Rect);
                    Mark(tiles, window, cmd.Rect);
                    break;
                default:
                    return false;
            }
            pos += size;
        }
        if (rects < MinRects && points < 256 && rounded < 32 && markers < 128 && circles < 128) return false;
        FullReplayOnly = rounded != 0 || markers != 0 || circles != 0;
        _rectangles = points == 0 && !FullReplayOnly;
        ReplayUnits = rects + points;
        if (!tiled || !Coalesce(tiles, window, areas, out count))
        {
            areas[0] = window;
            count = 1;
        }
        if (_commands.Length < bytes.Length) _commands = new byte[bytes.Length];
        bytes.CopyTo(_commands);
        if (_resources.Length < list.Resources.Count) _resources = new Stroke[list.Resources.Count];
        for (int i = 0; i < list.Resources.Count; i++) _resources[i] = (Stroke)list.Resources[i];
        _length = bytes.Length;
        _resourceCount = list.Resources.Count;
        _clear = clear;
        return true;
    }

    static void Mark(Span<ulong> tiles, PixelRect window, Rect rect)
    {
        var area = PixelRect.RoundOut(rect).Intersect(window);
        if (area.IsEmpty) return;
        ulong mask = (ulong.MaxValue << (area.X / TileWidth)) & (ulong.MaxValue >> (63 - (area.Right - 1) / TileWidth));
        for (int y = area.Y / TileHeight; y <= (area.Bottom - 1) / TileHeight; y++) tiles[y] |= mask;
    }

    // Emit non-overlapping rectangles so a translucent neighbour is never blended
    // twice. Stop before repeated replay costs more than a complete pass.
    static bool Coalesce(ReadOnlySpan<ulong> tiles, PixelRect window, Span<PixelRect> areas, out int count)
    {
        count = 0;
        int cells = 0;
        for (int y = 0; y < window.Height; y += TileHeight)
        {
            ulong row = tiles[y / TileHeight];
            cells += BitOperations.PopCount(row);
            runs: while (row != 0)
            {
                int x = BitOperations.TrailingZeroCount(row);
                int end = x + BitOperations.TrailingZeroCount(~(row >> x));
                row &= end == 64 ? 0 : ulong.MaxValue << end;
                int left = x * TileWidth, right = Math.Min(window.Right, end * TileWidth);
                int bottom = Math.Min(window.Bottom, y + TileHeight);
                for (int i = count - 1; i >= 0; i--)
                {
                    if (areas[i].Bottom != y || areas[i].X != left || areas[i].Right != right) continue;
                    areas[i] = PixelRect.FromLTRB(left, areas[i].Y, right, bottom);
                    continue runs;
                }
                if (count == areas.Length) return false;
                areas[count++] = PixelRect.FromLTRB(left, y, right, bottom);
            }
        }
        return cells * TileWidth * TileHeight <= window.Width * window.Height / 2;
    }
}
