using System;
using System.IO;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.RenderTests;
using AwAUI.Rhi.Vulkan;

namespace AwAUI.Rhi.Vulkan.Tests;

/// <summary>需要可用 Vulkan 驱动/ICD 的测试；环境无 Vulkan 时以明确原因跳过。</summary>
public sealed class VulkanFactAttribute : FactAttribute
{
    public VulkanFactAttribute()
    {
        if (VulkanTestSupport.SkipReason is { } reason) Skip = reason;
    }
}

/// <inheritdoc cref="VulkanFactAttribute"/>
public sealed class VulkanTheoryAttribute : TheoryAttribute
{
    public VulkanTheoryAttribute()
    {
        if (VulkanTestSupport.SkipReason is { } reason) Skip = reason;
    }
}

/// <summary>需要真实 HWND 与支持 Vulkan 的 Windows 驱动。</summary>
public sealed class VulkanWin32FactAttribute : FactAttribute
{
    public VulkanWin32FactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Vulkan HWND presentation tests run only on Windows.";
        else if (VulkanTestSupport.SkipReason is { } reason) Skip = reason;
    }
}

public static class VulkanTestSupport
{
    public static string? SkipReason { get; } =
        !VulkanDevice.IsSupported ? "No Vulkan loader or graphics ICD is available in this environment (set AWAUI_VULKAN_LIBRARY / VK_ICD_FILENAMES to enable)." : null;

    static readonly Lazy<GpuRenderBackend> s_backend = new(() => new GpuRenderBackend(VulkanDevice.Create()));

    public static GpuRenderBackend Backend => s_backend.Value;

    public static readonly object Lock = new();

    // 每个目标框架各用一个子目录：net10 / net11 两个测试进程并行运行，写同一个 PNG 会在 Windows 上撞文件锁
    public static string OutputDir => Path.Combine(Golden.OutputDir, "Vulkan", "net" + Environment.Version.Major);

    public static Bitmap RenderGpu(DisplayList list, int width, int height, double scale = 1, Color? clear = null)
    {
        lock (Lock)
        {
            var size = new PixelSize((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale));
            using var target = Backend.CreateOffscreenTarget(size, scale);
            target.Render(list, new RenderOptions(clear ?? Color.White));
            var bmp = new Bitmap(size);
            unsafe
            {
                var span = new Span<byte>((void*)bmp.Address, bmp.RowBytes * size.Height);
                target.ReadPixels(new PixelRect(0, 0, size.Width, size.Height), span, PixelFormat.Rgba8888);
            }
            return bmp;
        }
    }

    public static Bitmap RenderSoftware(DisplayList list, int width, int height, double scale = 1, Color? clear = null) =>
        Golden.Render(list, width, height, scale, clear);

    public static void Save(Bitmap bmp, string name)
    {
        Directory.CreateDirectory(OutputDir);
        PngCodec.Save(bmp, Path.Combine(OutputDir, name + ".png"));
    }
}

public sealed class VulkanImageDiff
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

    public static VulkanImageDiff Compare(Bitmap expected, Bitmap actual)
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
        return new VulkanImageDiff
        {
            Width = w, Height = h, MaxDiff = max, Over2 = over2, Over8 = over8, Over24 = over24,
            MeanDiff = (double)sum / (w * h), DiffImage = diff,
        };
    }

    public void SaveDiff(string name)
    {
        Directory.CreateDirectory(VulkanTestSupport.OutputDir);
        using var bmp = Bitmap.FromRgbaUnpremultiplied(DiffImage, new PixelSize(Width, Height));
        PngCodec.Save(bmp, Path.Combine(VulkanTestSupport.OutputDir, name + ".diff.png"));
    }

    public override string ToString() =>
        $"max {MaxDiff}, mean {MeanDiff:F3}, >2: {Over2} ({Over2Percent:F3}%), >8: {Over8} ({Over8Percent:F3}%), >24: {Over24}";
}
