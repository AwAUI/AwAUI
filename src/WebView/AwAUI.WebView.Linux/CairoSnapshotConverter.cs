using System;
using AwAUI.Graphics;

namespace AwAUI.WebView.Linux;

/// <summary>
/// 将 WebKitGTK 快照返回的 Cairo image surface 像素转换为 AwAUI 预乘 RGBA8888 <see cref="Bitmap"/>。
/// 拆出纯像素转换逻辑便于跨平台单元测试。
/// </summary>
internal static class CairoSnapshotConverter
{
    internal const int CairoFormatArgb32 = 0;
    internal const int CairoFormatRgb24 = 1;

    internal static Bitmap? Convert(
        int width,
        int height,
        int stride,
        int format,
        ReadOnlySpan<byte> pixels,
        bool littleEndian)
    {
        if (width <= 0 || height <= 0) return null;
        if (format != CairoFormatArgb32 && format != CairoFormatRgb24) return null;
        if (stride < width * 4) return null;
        if ((long)stride * height > pixels.Length) return null;

        var bitmap = new Bitmap(new PixelSize(width, height), PixelFormat.Rgba8888);
        try
        {
            bool rgb24 = format == CairoFormatRgb24;
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> src = pixels.Slice(y * stride, width * 4);
                Span<byte> dst = bitmap.GetRow(y);
                for (int x = 0, i = 0; x < width; x++, i += 4)
                {
                    byte r, g, b, a;
                    if (littleEndian)
                    {
                        // Little-endian Cairo ARGB32/RGB24 字节序为 B,G,R,A（RGB24 的 A 未使用）
                        b = src[i];
                        g = src[i + 1];
                        r = src[i + 2];
                        a = rgb24 ? (byte)255 : src[i + 3];
                    }
                    else
                    {
                        // Big-endian Cairo ARGB32/RGB24 字节序为 A/X,R,G,B
                        a = rgb24 ? (byte)255 : src[i];
                        r = src[i + 1];
                        g = src[i + 2];
                        b = src[i + 3];
                    }
                    dst[i] = r;
                    dst[i + 1] = g;
                    dst[i + 2] = b;
                    dst[i + 3] = a;
                }
            }
            bitmap.Invalidate();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            return null;
        }
    }
}
