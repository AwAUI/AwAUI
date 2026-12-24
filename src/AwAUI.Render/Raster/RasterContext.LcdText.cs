using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    // TryPlan 已排除旋转、非均匀缩放等情况。这里只接管纯色字形，不修改 A8 与彩色字形路径；裁剪蒙版在合成时乘到子像素覆盖率上。
    bool CanDrawLcd(GlyphStyle style, in PaintData paint, bool aa) =>
        _lcdGeometry is LcdPixelGeometry.Rgb or LcdPixelGeometry.Bgr
        && aa && paint.IsSolid && paint.Color.IsOpaque && paint.BlendMode == BlendMode.SrcOver
        && (style & GlyphStyle.SyntheticOblique) == 0
        && _state.Opacity == 1f && _layers.Count == 0 && ReferenceEquals(_surface, _rootSurface);

    float[] _lcdClipRow = Array.Empty<float>();
    byte[] _lcdClippedRow = Array.Empty<byte>();

    /// <summary>
    /// 把裁剪蒙版乘到一行 LCD 覆盖率上（三个子像素乘同一个值）。整行都在裁剪内部时原样返回，与未裁剪逐字节一致。
    /// </summary>
    ReadOnlySpan<byte> ApplyLcdClip(ClipState clip, int y, int x, ReadOnlySpan<byte> src)
    {
        int width = src.Length / 3;
        if (_lcdClipRow.Length < width)
        {
            _lcdClipRow = new float[Math.Max(width, 64)];
            _lcdClippedRow = new byte[_lcdClipRow.Length * 3];
        }
        var cover = _lcdClipRow.AsSpan(0, width);
        cover.Fill(1f);
        clip.Apply(y, x, cover);
        if (cover.IndexOfAnyExcept(1f) < 0) return src;
        var dst = _lcdClippedRow.AsSpan(0, src.Length);
        for (int i = 0, s = 0; i < width; i++, s += 3)
        {
            float c = cover[i];
            dst[s] = (byte)(src[s] * c + 0.5f);
            dst[s + 1] = (byte)(src[s + 1] * c + 0.5f);
            dst[s + 2] = (byte)(src[s + 2] * c + 0.5f);
        }
        return dst;
    }

    readonly record struct LcdPaint(int First, byte C0, byte C1, byte C2);

    LcdPaint PrepareLcdPaint(Color color)
    {
        bool bgra = _rootSurface.Bitmap.Format == PixelFormat.Bgra8888;
        int first = bgra != (_lcdGeometry == LcdPixelGeometry.Bgr) ? 2 : 0;
        byte red = ScalarKernels.ToByte(color.R), green = ScalarKernels.ToByte(color.G), blue = ScalarKernels.ToByte(color.B);
        return bgra ? new LcdPaint(first, blue, green, red) : new LcdPaint(first, red, green, blue);
    }

    void CompositeLcdGlyphMask(GlyphMask mask, int ix, int iy, PixelRect bounds, in PaintData paint, LcdPaint lcd, ref FillSink? graySink)
    {
        int left = ix + mask.Left, top = iy + mask.Top;
        var area = new PixelRect(left, top, mask.Width, mask.Height).Intersect(bounds);
        if (area.IsEmpty) return;

        var target = _rootSurface.Bitmap;
        var coverage = mask.Coverage!;
        GlyphMask? gray = null;
        int grayLeft = 0, grayTop = 0;
        PixelRect grayArea = default;
        int first = lcd.First, last = 2 - first;
        var clip = _state.Clip;
        bool clipMask = clip.HasMask;
        _fillSink.Pixels += 3L * area.Width * area.Height;
        _fillSink.RasterPixels += (long)area.Width * area.Height;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            var dst = target.GetRow(y).Slice(area.X * 4, area.Width * 4);
            ReadOnlySpan<byte> src = coverage.AsSpan(((y - top) * mask.Width + (area.X - left)) * 3, area.Width * 3);
            if (clipMask && clip.HasMaskAt(y)) src = ApplyLcdClip(clip, y, area.X, src);
            // 两个跨度已按同一宽度裁剪；x 每前进一个 BGRA/RGBA 像素，i 就前进一个 RGB 样本。
            ref byte dst0 = ref MemoryMarshal.GetReference(dst);
            ref byte src0 = ref MemoryMarshal.GetReference(src);
            byte c0 = lcd.C0, c1 = lcd.C1, c2 = lcd.C2;
            for (int x = 0, i = 0; x < dst.Length;)
            {
                if (Unsafe.Add(ref dst0, x + 3) == 255)
                {
                    ref byte s = ref Unsafe.Add(ref src0, i);
                    byte s0 = Unsafe.Add(ref s, first);
                    byte s1 = Unsafe.Add(ref s, 1);
                    byte s2 = Unsafe.Add(ref s, last);
                    if ((s0 | s1 | s2) != 0)
                    {
                        ref byte d = ref Unsafe.Add(ref dst0, x);
                        if ((s0 & s1 & s2) == 255)
                        {
                            d = c0;
                            Unsafe.Add(ref d, 1) = c1;
                            Unsafe.Add(ref d, 2) = c2;
                        }
                        else
                        {
                            d = BlendLcdChannel(d, c0, s0);
                            Unsafe.Add(ref d, 1) = BlendLcdChannel(Unsafe.Add(ref d, 1), c1, s1);
                            Unsafe.Add(ref d, 2) = BlendLcdChannel(Unsafe.Add(ref d, 2), c2, s2);
                        }
                    }
                    x += 4;
                    i += 3;
                    continue;
                }

                // Src/Clear 等操作可能在不透明窗口中挖出透明像素。每个连续的非不透明段直接走 A8，
                // 不回头重扫字形；这段写入后也不再重新判断其 alpha。
                int start = x;
                do { x += 4; } while (x < dst.Length && Unsafe.Add(ref dst0, x + 3) != 255);
                i += ((x - start) >> 2) * 3;
                if (gray is null)
                {
                    gray = GetLcdGrayMask(mask.Key);
                    grayLeft = ix + gray.Left;
                    grayTop = iy + gray.Top;
                    grayArea = new PixelRect(grayLeft, grayTop, gray.Width, gray.Height).Intersect(area);
                }
                if (y < grayArea.Y || y >= grayArea.Bottom) continue;
                int x0 = Math.Max(area.X + (start >> 2), grayArea.X);
                int x1 = Math.Min(area.X + (x >> 2), grayArea.Right);
                if (x1 <= x0) continue;
                graySink ??= PrepareSink(paint, null);
                graySink?.RowA8(y, x0, gray.Coverage!.AsSpan((y - grayTop) * gray.Width + x0 - grayLeft, x1 - x0), s_coverageLut);
            }
        }
    }

    GlyphMask GetLcdGrayMask(in GlyphKey key)
    {
        var grayKey = new GlyphKey(key.Face, key.Variation, key.Glyph, key.SizeBucket, key.SubpixelX, key.Style & ~GlyphStyle.Lcd, key.BoldBucket);
        if (_glyphCache.TryGet(grayKey, out var gray)) return gray;
        gray = _glyphRasterizer.Rasterize(grayKey);
        _glyphCache.Add(gray);
        return gray;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static byte BlendLcdChannel(int dst, int src, int coverage)
    {
        // 对 0..65025 的加权和，逐字节等价于 (sum + 127) / 255。
        int biased = dst * 255 + (src - dst) * coverage + 128;
        return (byte)((biased + (biased >> 8)) >> 8);
    }
}
