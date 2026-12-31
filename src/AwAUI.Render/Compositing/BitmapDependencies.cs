using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Compositing;

/// <summary>
/// 保留层生成像素时的位图依赖。显示列表的哈希固定在录制时，不能检测后续的位图写入。
/// 切片共享资源表，因此只收集实际绘制的图片。无图片的层命中时不再扫描命令流。
/// </summary>
internal sealed class BitmapDependencies
{
    readonly List<(Bitmap Image, long Version, bool Disposed)> _images = [];

    public bool IsCurrent()
    {
        for (int i = 0; i < _images.Count; i++)
        {
            var (image, version, disposed) = _images[i];
            if (image.Version != version || image.IsDisposed != disposed) return false;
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
