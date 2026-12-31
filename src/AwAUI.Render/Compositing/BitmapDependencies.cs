using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Interop;

namespace AwAUI.Render.Compositing;

/// <summary>
/// 保留层生成像素时的位图与外部表面依赖。显示列表的哈希固定在录制时，不能检测后续的位图写入或
/// <see cref="GpuSurface"/> 帧推进。切片共享资源表，因此只收集实际绘制的图片与表面；无依赖的层命中时不再扫描命令流。
/// </summary>
internal sealed class BitmapDependencies
{
    readonly List<(Bitmap Image, long Version, bool Disposed)> _images = [];
    List<(GpuSurface Surface, long Serial, bool Disposed, Bitmap? Fallback, long FallbackVersion)>? _surfaces;

    public bool IsCurrent()
    {
        for (int i = 0; i < _images.Count; i++)
        {
            var (image, version, disposed) = _images[i];
            if (image.Version != version || image.IsDisposed != disposed) return false;
        }
        if (_surfaces is not null)
        {
            for (int i = 0; i < _surfaces.Count; i++)
            {
                var (surface, serial, disposed, fallback, fallbackVersion) = _surfaces[i];
                if (surface.FrameSerial != serial || surface.IsDisposed != disposed) return false;
                var currentFallback = surface.AcquireLatestFrame()?.SoftwareFallback;
                if (!ReferenceEquals(currentFallback, fallback)) return false;
                if (currentFallback is not null && currentFallback.Version != fallbackVersion) return false;
            }
        }
        return true;
    }

    public static BitmapDependencies? Capture(DisplayList content)
    {
        if (content.Resources.Count == 0) return null;
        BitmapDependencies? result = null;
        // 同一子列表可被引用多次，按引用去重，避免在共享子树上重复展开。
        HashSet<DisplayList>? seen = null;
        Stack<DisplayList>? pending = null;
        while (true)
        {
            var reader = content.GetReader();
            while (reader.MoveNext())
            {
                if (reader.Op == DrawOp.DrawImage)
                {
                    var image = reader.GetImage(reader.Read<DrawImageCmd>());
                    (result ??= new BitmapDependencies())._images.Add((image, image.Version, image.IsDisposed));
                }
                else if (reader.Op == DrawOp.DrawVertices)
                {
                    var image = reader.GetVerticesImage(reader.Read<DrawVerticesCmd>());
                    if (image is not null)
                        (result ??= new BitmapDependencies())._images.Add((image, image.Version, image.IsDisposed));
                }
                else if (reader.Op == DrawOp.DrawGpuSurface)
                {
                    var surface = reader.GetGpuSurface(reader.Read<DrawGpuSurfaceCmd>());
                    var fallback = surface.AcquireLatestFrame()?.SoftwareFallback;
                    long fbVer = fallback?.Version ?? 0;
                    ((result ??= new BitmapDependencies())._surfaces ??= []).Add((surface, surface.FrameSerial, surface.IsDisposed, fallback, fbVer));
                }
                else if (reader.Op == DrawOp.DrawDisplayList)
                {
                    var child = reader.GetResource<DisplayList>(reader.Read<DrawDisplayListCmd>().DisplayListRef);
                    if (child.Resources.Count > 0 && (seen ??= []).Add(child)) (pending ??= new()).Push(child);
                }
            }
            if (pending is null || !pending.TryPop(out var next)) return result;
            content = next;
        }
    }
}
