using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.Scene;

/// <summary>
/// 两个场景帧的差异（design/18 合成器对账：新增、移除、内容变化、仅属性变化）以及由此得到的损伤。
/// </summary>
public sealed class SceneDiffResult
{
    readonly LayerId[] _added;
    readonly LayerId[] _removed;
    readonly LayerId[] _propertyChanged;
    readonly LayerId[] _contentChanged;

    public SceneDiffResult(
        IReadOnlyList<LayerId>? added,
        IReadOnlyList<LayerId>? removed,
        IReadOnlyList<LayerId>? propertyChanged,
        IReadOnlyList<LayerId>? contentChanged,
        DamageRegion? damage)
    {
        _added = Copy(added);
        _removed = Copy(removed);
        _propertyChanged = Copy(propertyChanged);
        _contentChanged = Copy(contentChanged);
        Damage = damage ?? new DamageRegion();
    }

    /// <summary>这一帧新增的层。</summary>
    public IReadOnlyList<LayerId> Added => _added;

    /// <summary>这一帧移除的层（被移除子树中的每个节点都会列出，损伤按各节点的旧位置累计）。</summary>
    public IReadOnlyList<LayerId> Removed => _removed;

    /// <summary>标识相同、内容未变，但合成器属性 / 裁剪 / 提升原因变化的层。</summary>
    public IReadOnlyList<LayerId> PropertyChanged => _propertyChanged;

    /// <summary>标识相同但自身内容、边界或子层结构变化的层。</summary>
    public IReadOnlyList<LayerId> ContentChanged => _contentChanged;

    /// <summary>需要重画的设备像素区域（新增 / 移除 / 变化层的旧位置与新位置都包含在内）。</summary>
    public DamageRegion Damage { get; }

    public bool IsEmpty =>
        _added.Length == 0 && _removed.Length == 0 &&
        _propertyChanged.Length == 0 && _contentChanged.Length == 0 && Damage.IsEmpty;

    static LayerId[] Copy(IReadOnlyList<LayerId>? items)
    {
        if (items is null || items.Count == 0) return Array.Empty<LayerId>();
        var copy = new LayerId[items.Count];
        for (int i = 0; i < copy.Length; i++) copy[i] = items[i];
        return copy;
    }
}

/// <summary>
/// 比较相邻两个 <see cref="SceneFrame"/>，分类变化并计算损伤（design/18）。
/// <para>
/// 损伤的区域是层的 <see cref="LayerNode.Bounds"/> 按祖先变换与滚动偏移映射到设备像素后的包围盒（保守，不扣裁剪）。
/// 对属性 / 内容变化的层同时并入旧帧位置与新帧位置；结构共享（引用相等）的后代即使自身没变，只要祖先变换 / 滚动 / 裁剪
/// 改变了它的设备位置，也会并入旧、新位置。因此移动、缩放、滚动后旧像素所在区域也会重画。
/// 视口尺寸或缩放变化时整帧受损。
/// </para>
/// </summary>
public static class SceneDiff
{
    public static SceneDiffResult Compare(SceneFrame previous, SceneFrame current)
    {
        if (previous is null) throw new ArgumentNullException(nameof(previous));
        if (current is null) throw new ArgumentNullException(nameof(current));

        var previousNodes = Collect(previous.Root, previous.Scale);
        var currentNodes = Collect(current.Root, current.Scale);

        var added = new List<LayerId>();
        var removed = new List<LayerId>();
        var propertyChanged = new List<LayerId>();
        var contentChanged = new List<LayerId>();
        var damage = new List<PixelRect>();

        if (previous.ViewportSize != current.ViewportSize || previous.Scale != current.Scale)
        {
            if (!current.ViewportSize.IsEmpty) damage.Add(new PixelRect(0, 0, current.ViewportSize.Width, current.ViewportSize.Height));
            if (!previous.ViewportSize.IsEmpty) damage.Add(new PixelRect(0, 0, previous.ViewportSize.Width, previous.ViewportSize.Height));
        }

        foreach (var entry in currentNodes)
        {
            var node = entry.Value.Node;
            if (!previousNodes.TryGetValue(entry.Key, out var old))
            {
                added.Add(entry.Key);
                AddDamage(damage, entry.Value.DeviceBounds);
                continue;
            }

            if (ReferenceEquals(node, old.Node))
            {
                // 节点自身与其子树在相邻两帧之间是同一个对象（结构共享），但不代表它画在同一位置：
                // 祖先的变换 / 滚动 / 裁剪变化会移动它。旧、新设备位置都要计入损伤，否则旧像素残留、新像素不重画。
                if (entry.Value.DeviceBounds != old.DeviceBounds)
                {
                    AddDamage(damage, entry.Value.DeviceBounds);
                    AddDamage(damage, old.DeviceBounds);
                }
                continue;
            }

            if (!SameOwnContent(node, old.Node))
            {
                contentChanged.Add(entry.Key);
                AddDamage(damage, entry.Value.DeviceBounds);
                AddDamage(damage, old.DeviceBounds);
            }
            else if (!SameProperties(node, old.Node))
            {
                propertyChanged.Add(entry.Key);
                AddDamage(damage, entry.Value.DeviceBounds);
                AddDamage(damage, old.DeviceBounds);
            }
            // 自身内容与属性都相同、只是子层变化：子层会各自报告；父层不必重复报。
        }

        foreach (var entry in previousNodes)
        {
            if (currentNodes.ContainsKey(entry.Key)) continue;
            removed.Add(entry.Key);
            AddDamage(damage, entry.Value.DeviceBounds);
        }

        return new SceneDiffResult(added, removed, propertyChanged, contentChanged, new DamageRegion(damage));
    }

    sealed class NodeInfo
    {
        public NodeInfo(LayerNode node, PixelRect deviceBounds)
        {
            Node = node;
            DeviceBounds = deviceBounds;
        }

        public LayerNode Node { get; }
        public PixelRect DeviceBounds { get; }
    }

    static Dictionary<LayerId, NodeInfo> Collect(LayerNode root, double scale)
    {
        var map = new Dictionary<LayerId, NodeInfo>();
        var rootMatrix = Matrix3x2.CreateScale((float)scale);
        Walk(root, rootMatrix, null);

        void Walk(LayerNode node, Matrix3x2 parentMatrix, Rect? parentClip)
        {
            // 层局部坐标先按自身滚动偏移平移（-ScrollOffset），再经自身变换映射到父层坐标。
            var matrix = node.Props.Transform * parentMatrix;
            var scroll = node.Props.ScrollOffset;

            var deviceClip = parentClip;
            if (node.Clip is { } clip)
            {
                var clipDevice = clip.Rect.TransformBounds(matrix);
                deviceClip = deviceClip is { } inherited ? inherited.Intersect(clipDevice) : clipDevice;
            }

            var content = node.Bounds.Offset(-scroll.X, -scroll.Y);
            var deviceBounds = content.TransformBounds(matrix);
            if (deviceClip is { } visible) deviceBounds = deviceBounds.Intersect(visible);

            map[node.Id] = new NodeInfo(node, PixelRect.RoundOut(deviceBounds));

            // 子层坐标到父层坐标：先减去本层的滚动偏移，再应用本层的变换（与合成器一致）。
            var childParent = Matrix3x2.CreateTranslation(-scroll.X, -scroll.Y) * matrix;
            for (int i = 0; i < node.Children.Count; i++) Walk(node.Children[i], childParent, deviceClip);
        }

        return map;
    }

    static void AddDamage(List<PixelRect> damage, PixelRect rect)
    {
        if (!rect.IsEmpty) damage.Add(rect);
    }

    /// <summary>自身内容（含边界与直接子层 ID 序列），不含合成器属性。</summary>
    static bool SameOwnContent(LayerNode a, LayerNode b)
    {
        if (a.Kind != b.Kind) return false;
        if (a.Bounds != b.Bounds) return false;
        if (!ChildrenIdsEqual(a, b)) return false;

        switch (a.Kind)
        {
            case LayerKind.Content:
                return ReferenceEquals(((ContentLayer)a).Content, ((ContentLayer)b).Content);

            case LayerKind.Scroll:
            {
                var sa = (ScrollLayer)a;
                var sb = (ScrollLayer)b;
                return sa.ContentSize == sb.ContentSize && SequenceEqual(sa.SnapPoints, sb.SnapPoints);
            }

            case LayerKind.Effect:
            {
                var ea = (EffectLayer)a;
                var eb = (EffectLayer)b;
                return ReferenceEquals(ea.Filter, eb.Filter) && ea.BlendMode == eb.BlendMode &&
                       NullableRoundRectEquals(ea.Mask, eb.Mask);
            }

            case LayerKind.Backdrop:
            {
                var ba = (BackdropLayer)a;
                var bb = (BackdropLayer)b;
                return NullableRoundRectEquals(ba.Shape, bb.Shape) && ReferenceEquals(ba.Filter, bb.Filter);
            }

            case LayerKind.Surface:
            {
                var sa = (SurfaceLayer)a;
                var sb = (SurfaceLayer)b;
                return ReferenceEquals(sa.Surface, sb.Surface) && ReferenceEquals(sa.Fallback, sb.Fallback);
            }

            default:
                return false;
        }
    }

    static bool SameProperties(LayerNode a, LayerNode b) =>
        a.Props == b.Props && NullableRoundRectEquals(a.Clip, b.Clip) && a.Reasons == b.Reasons;

    static bool ChildrenIdsEqual(LayerNode a, LayerNode b)
    {
        if (a.Children.Count != b.Children.Count) return false;
        for (int i = 0; i < a.Children.Count; i++)
            if (a.Children[i].Id != b.Children[i].Id) return false;
        return true;
    }

    static bool NullableRoundRectEquals(RoundRect? a, RoundRect? b) =>
        a.HasValue == b.HasValue && (!a.HasValue || a.GetValueOrDefault().Equals(b.GetValueOrDefault()));

    static bool SequenceEqual(IReadOnlyList<Point> a, IReadOnlyList<Point> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }
}
