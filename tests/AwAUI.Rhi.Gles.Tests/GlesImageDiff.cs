using System;
using System.IO;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace AwAUI.Rhi.Gles.Tests;

public sealed class GlesImageDiff
{
    public int Width { get; private init; }
    public int Height { get; private init; }
    public int MaxDiff { get; private init; }
    public int Over2 { get; private init; }
    public int Over8 { get; private init; }
    public int Over24 { get; private init; }
    public double MeanDiff { get; private init; }
    public byte[] DiffImage { get; private init; } = Array.Empty<byte>();

    public int Pixels => Width * Height;
    public double Over2Percent => 100.0 * Over2 / Pixels;
    public double Over8Percent => 100.0 * Over8 / Pixels;
    public double Over24Percent => 100.0 * Over24 / Pixels;

    public static GlesImageDiff Compare(Bitmap expected, Bitmap actual)
    {
        Assert.Equal(expected.Size, actual.Size);
        int w = expected.Width, h = expected.Height;
        var diff = new byte[w * h * 4];
        int max = 0, over2 = 0, over8 = 0, over24 = 0;
        long sum = 0;
        for (int y = 0; y < h; y++)
        {
            var e = expected.GetRow(y);
            var a = actual.GetRow(y);
            for (int x = 0; x < w; x++)
            {
                int d = 0;
                for (int c = 0; c < 4; c++) d = Math.Max(d, Math.Abs(e[x * 4 + c] - a[x * 4 + c]));
                max = Math.Max(max, d);
                sum += d;
                if (d > 2) over2++;
                if (d > 8) over8++;
                if (d > 24) over24++;
                int o = (y * w + x) * 4;
                if (d > 0) { diff[o] = (byte)Math.Min(255, 64 + d * 8); diff[o + 1] = 0; diff[o + 2] = 0; }
                else { diff[o] = (byte)(e[x * 4] / 4 + 160); diff[o + 1] = (byte)(e[x * 4 + 1] / 4 + 160); diff[o + 2] = (byte)(e[x * 4 + 2] / 4 + 160); }
                diff[o + 3] = 255;
            }
        }
        return new GlesImageDiff
        {
            Width = w, Height = h, MaxDiff = max, Over2 = over2, Over8 = over8, Over24 = over24,
            MeanDiff = (double)sum / (w * h), DiffImage = diff,
        };
    }

    public void SaveDiff(string name)
    {
        Directory.CreateDirectory(GlesTestSupport.OutputDir);
        using var bmp = Bitmap.FromRgbaUnpremultiplied(DiffImage, new PixelSize(Width, Height));
        PngCodec.Save(bmp, Path.Combine(GlesTestSupport.OutputDir, name + ".diff.png"));
    }

    public override string ToString() =>
        $"max {MaxDiff}, mean {MeanDiff:F3}, >2: {Over2} ({Over2Percent:F3}%), >8: {Over8} ({Over8Percent:F3}%), >24: {Over24}";
}
