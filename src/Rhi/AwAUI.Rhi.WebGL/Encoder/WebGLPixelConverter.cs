using System;

namespace AwAUI.Rhi.WebGL;

/// <summary>
/// 纹理格式与 WebGL2 内部格式之间的映射，以及上传数据的紧密打包（纯函数，可在普通 .NET 上测试）。
/// <para>
/// WebGL2 没有 BGRA8 的上传格式（BGRA8888 需要扩展），所以 BGRA 纹理在 CPU 上交换 R/B 后按 RGBA8 上传；
/// 回读时 JS 再交换回来。R8 纹理直接用 R8/RED。所有纹理在 GL 里都是不可变存储（texStorage2D）。
/// </para>
/// </summary>
internal static class WebGLPixelConverter
{
    /// <summary>0 = RGBA8, 1 = BGRA8（GL 存储仍为 RGBA8，上传 / 回读时换道）, 2 = R8, 3 = RGBA16F。</summary>
    public const byte FormatRgba = 0;
    public const byte FormatBgra = 1;
    public const byte FormatR8 = 2;
    public const byte FormatRgba16F = 3;

    public static byte EncodeFormat(AwAUI.Render.Rhi.GpuTextureFormat format) => format switch
    {
        AwAUI.Render.Rhi.GpuTextureFormat.Rgba8Unorm => FormatRgba,
        AwAUI.Render.Rhi.GpuTextureFormat.Bgra8Unorm => FormatBgra,
        AwAUI.Render.Rhi.GpuTextureFormat.R8Unorm => FormatR8,
        AwAUI.Render.Rhi.GpuTextureFormat.Rgba16Float => FormatRgba16F,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>
    /// 把 <paramref name="source"/> 中的矩形按紧密行距写入 <paramref name="destination"/>（从当前末尾开始），
    /// BGRA 交换为 RGBA。返回写入的字节数（width × height × bpp）。
    /// </summary>
    public static int PackRows(AwAUI.Render.Rhi.GpuTextureFormat format, ReadOnlySpan<byte> source, int rowBytes,
        int width, int height, WebGLCommandWriter destination)
    {
        int bpp = AwAUI.Render.Rhi.GpuTexture.BytesPerPixel(format);
        int tight = checked(width * bpp);
        bool swap = format == AwAUI.Render.Rhi.GpuTextureFormat.Bgra8Unorm;
        for (int y = 0; y < height; y++)
        {
            var row = source.Slice(y * rowBytes, tight);
            if (!swap)
            {
                destination.WriteBytes(row);
                continue;
            }
            for (int x = 0; x < width; x++)
            {
                int i = x * 4;
                destination.WriteByte(row[i + 2]);
                destination.WriteByte(row[i + 1]);
                destination.WriteByte(row[i]);
                destination.WriteByte(row[i + 3]);
            }
        }
        return tight * height;
    }
}
