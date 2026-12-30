using System;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Gles;

/// <summary>一个 1:1 像素块的目标矩形（<c>glBlitFramebuffer</c> 的四个角）。</summary>
internal readonly struct GlBlitRect
{
    public GlBlitRect(int x0, int y0, int x1, int y1)
    {
        X0 = x0;
        Y0 = y0;
        X1 = x1;
        Y1 = y1;
    }

    public int X0 { get; }
    public int Y0 { get; }
    public int X1 { get; }
    public int Y1 { get; }
}

/// <summary>
/// GLES 坐标换算（纯逻辑，可单元测试）。
/// <para>
/// 与 Metal 的坐标约定不同：GL 的帧缓冲 / 纹理坐标原点在左下。本后端采用「逻辑坐标 = GL 纹理行号」的约定：
/// 顶点着色器把设备坐标 y（从上往下）映射到 NDC 的 y（<c>y_ndc = (y − top) · 2/h − 1</c>），于是
/// 逻辑第 0 行落在 FBO 的第 0 行、第 0 个纹素；上传时 <c>glTexSubImage2D</c> 的第 0 个源行也写进纹素行 0。
/// 因此：
/// </para>
/// <list type="bullet">
/// <item>片元着色器里的 y 由顶点着色器插值传入，不读 <c>gl_FragCoord.y</c>（原因见 <see cref="GlesShaders"/>），因此离屏与直出共用同一公式。</item>
/// <item><c>glScissor</c> 直接使用逻辑矩形（FBO 坐标与逻辑行号一致），<b>不需要</b> y 翻转。</item>
/// <item><c>glReadPixels</c> 从逻辑 y 开始向上读，返回的行序就是逻辑上的从上到下，<b>不需要</b>翻行。</item>
/// <item>只有上屏（把交换链纹理画进窗口的默认帧缓冲）需要翻转：默认帧缓冲第 0 行是窗口底部，
/// 而纹理第 0 行是图像顶部，所以目标的 y0 / y1 互换。</item>
/// </list>
/// </summary>
internal static class GlesCoordinates
{
    /// <summary>裁剪矩形与目标求交并钳制；空矩形返回默认值（宽高 0，GL 会丢弃全部片元）。</summary>
    public static PixelRect Scissor(PixelRect rect, PixelSize target)
    {
        if (target.IsEmpty) return default;
        return rect.Intersect(new PixelRect(0, 0, target.Width, target.Height));
    }

    /// <summary>上屏 blit 的目标矩形：上下翻转，使纹理第 0 行（图像顶部）落在窗口顶部。</summary>
    public static GlBlitRect PresentBlitDestination(int width, int height) => new(0, height, width, 0);

    /// <summary>上屏 blit 的源矩形：整张交换链纹理，行号与逻辑坐标一致。</summary>
    public static GlBlitRect PresentBlitSource(int width, int height) => new(0, 0, width, height);

    /// <summary>
    /// 结合交换链目标尺寸、查询到的 EGL 表面尺寸（<c>EGL_WIDTH / EGL_HEIGHT</c>）以及宿主声明的有效呈现区域，
    /// 计算默认帧缓冲（FBO 0，左下角原点）中的最终有效呈现矩形。
    /// </summary>
    public static PixelRect ResolvePresentationRect(
        PixelSize textureSize,
        PixelSize eglSurfaceSize,
        SurfacePresentationRegion? hostRegion)
    {
        bool hasEglSize = !eglSurfaceSize.IsEmpty;
        if (hostRegion is not { } region)
        {
            var size = hasEglSize ? eglSurfaceSize : textureSize;
            return size.IsEmpty ? default : new PixelRect(0, 0, size.Width, size.Height);
        }

        if (region.IsEmpty) return default;
        var bounds = region.Bounds;

        if (region.Origin == SurfaceOrigin.BottomLeft)
        {
            if (region.ClampToSurface && hasEglSize)
                return bounds.Intersect(new PixelRect(0, 0, eglSurfaceSize.Width, eglSurfaceSize.Height));
            int x0 = Math.Max(0, bounds.X);
            int y0 = Math.Max(0, bounds.Y);
            int x1 = bounds.Right;
            int y1 = bounds.Bottom;
            return x1 > x0 && y1 > y0 ? new PixelRect(x0, y0, x1 - x0, y1 - y0) : default;
        }

        // TopLeft：原点在底层表面左上角，需按底层表面高度翻转到 GL 默认帧缓冲左下角坐标系。
        int refWidth = hasEglSize ? eglSurfaceSize.Width : Math.Max(textureSize.Width, bounds.Right);
        int refHeight = hasEglSize ? eglSurfaceSize.Height : Math.Max(textureSize.Height, bounds.Bottom);
        PixelRect clipped;
        if (region.ClampToSurface)
        {
            clipped = bounds.Intersect(new PixelRect(0, 0, refWidth, refHeight));
        }
        else
        {
            int x0 = Math.Max(0, bounds.X);
            int y0 = Math.Max(0, bounds.Y);
            int x1 = bounds.Right;
            int y1 = bounds.Bottom;
            clipped = x1 > x0 && y1 > y0 ? new PixelRect(x0, y0, x1 - x0, y1 - y0) : default;
            if (!clipped.IsEmpty && clipped.Bottom > refHeight)
                refHeight = clipped.Bottom;
        }

        if (clipped.IsEmpty) return default;
        int glY = refHeight - clipped.Bottom;
        return new PixelRect(clipped.X, glY, clipped.Width, clipped.Height);
    }

    /// <summary>
    /// 判定是否可以直接渲染到窗口默认帧缓冲（FBO 0）：仅当 EGL 表面尺寸未知或与目标尺寸一致，
    /// 且宿主声明的有效呈现区域（若存在）恰好完整覆盖 <c>(0, 0, targetWidth, targetHeight)</c> 时才允许直出。
    /// </summary>
    public static bool CanUseDirectFramebuffer(
        PixelSize targetSize,
        PixelSize cachedEglSurfaceSize,
        SurfacePresentationRegion? hostRegion)
    {
        if (targetSize.IsEmpty) return false;
        if (!cachedEglSurfaceSize.IsEmpty && cachedEglSurfaceSize != targetSize) return false;
        if (hostRegion is { } region)
        {
            var glRect = ResolvePresentationRect(targetSize, cachedEglSurfaceSize, region);
            return glRect.X == 0 && glRect.Y == 0
                && glRect.Width == targetSize.Width
                && glRect.Height == targetSize.Height;
        }
        return true;
    }

    /// <summary>
    /// 当交换链纹理尺寸与窗口默认帧缓冲实际尺寸（<c>EGL_WIDTH / EGL_HEIGHT</c>）暂时不一致时，按 1:1 像素对齐左上角计算
    /// 源与目标 blit 矩形，避免画面被拉伸/压扁，同时由调用方先清空默认帧缓冲避免旧像素残留。
    /// </summary>
    public static (GlBlitRect Source, GlBlitRect Destination) PresentBlitRects(int textureWidth, int textureHeight, int surfaceWidth, int surfaceHeight) =>
        PresentBlitRects(textureWidth, textureHeight, surfaceWidth > 0 && surfaceHeight > 0 ? new PixelRect(0, 0, surfaceWidth, surfaceHeight) : default);

    /// <summary>
    /// 把离屏交换链纹理按 1:1 像素左上对齐地 blit 到默认帧缓冲的有效呈现矩形（<paramref name="presentationRect"/>，左下角原点）。
    /// 逻辑第 0 行（图像顶部）落在有效区域的顶部 <c>presentationRect.Y + presentationRect.Height</c>，向下复制 <c>copyHeight</c> 行。
    /// </summary>
    public static (GlBlitRect Source, GlBlitRect Destination) PresentBlitRects(int textureWidth, int textureHeight, PixelRect presentationRect)
    {
        if (presentationRect.IsEmpty)
            return (new GlBlitRect(0, 0, 0, 0), new GlBlitRect(0, 0, 0, 0));
        int copyWidth = Math.Min(textureWidth, presentationRect.Width);
        int copyHeight = Math.Min(textureHeight, presentationRect.Height);
        if (copyWidth <= 0 || copyHeight <= 0)
            return (new GlBlitRect(0, 0, 0, 0), new GlBlitRect(0, 0, 0, 0));
        // 逻辑第 0 行（图像顶部）在纹理 y = 0，映射到有效区域顶部 y = presentationRect.Y + presentationRect.Height；
        // 向下 copyHeight 行对应默认帧缓冲 y = dstTop - copyHeight。
        int dstTop = presentationRect.Y + presentationRect.Height;
        return (
            new GlBlitRect(0, 0, copyWidth, copyHeight),
            new GlBlitRect(presentationRect.X, dstTop, presentationRect.X + copyWidth, dstTop - copyHeight));
    }

    /// <summary>回读矩形与纹理求交。</summary>
    public static PixelRect Readback(PixelRect rect, PixelSize texture) =>
        rect.Intersect(new PixelRect(0, 0, texture.Width, texture.Height));

    /// <summary>
    /// 第 <paramref name="firstInstance"/> 个实例的实例数据字节偏移。GLES 3.0 没有
    /// <c>glDrawArraysInstancedBaseInstance</c>，实例起点通过重设顶点属性指针的偏移实现。
    /// </summary>
    public static int FirstInstanceByteOffset(int rangeOffset, int firstInstance, int stride = GpuQuadInstance.SizeInBytes)
    {
        if (firstInstance < 0) throw new ArgumentOutOfRangeException(nameof(firstInstance));
        return checked(rangeOffset + firstInstance * stride);
    }

    /// <summary>设置 <c>glViewport</c> / 视口尺寸：整个附件，原点 (0, 0)。</summary>
    public static PixelRect Viewport(PixelSize target) => new(0, 0, target.Width, target.Height);
}
