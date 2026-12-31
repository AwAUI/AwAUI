using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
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
        Damage = damage ?? DamageRegion.Empty;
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
    static readonly SceneDiffResult s_empty = new(null, null, null, null, DamageRegion.Empty);

    public static SceneDiffResult Compare(SceneFrame previous, SceneFrame current)
    {
        if (previous is null) throw new ArgumentNullException(nameof(previous));
        if (current is null) throw new ArgumentNullException(nameof(current));

        // 相同根和缩放下，只有视口改变才需要重画，不必为整棵树建立索引。
        if (ReferenceEquals(previous.Root, current.Root) && previous.Scale == current.Scale)
        {
            if (previous.ViewportSize == current.ViewportSize) return s_empty;
            ReadOnlySpan<PixelRect> viewportDamage =
            [
                new(0, 0, current.ViewportSize.Width, current.ViewportSize.Height),
                new(0, 0, previous.ViewportSize.Width, previous.ViewportSize.Height),
            ];
            return new SceneDiffResult(null, null, null, null, new DamageRegion(viewportDamage));
        }

        var previousSpace = new DeviceSpace(Matrix3x2.CreateScale((float)previous.Scale), null);
        var currentSpace = new DeviceSpace(Matrix3x2.CreateScale((float)current.Scale), null);
        var changes = new Changes();
        if (previous.ViewportSize != current.ViewportSize || previous.Scale != current.Scale)
        {
            changes.AddDamage(new PixelRect(0, 0, current.ViewportSize.Width, current.ViewportSize.Height));
            changes.AddDamage(new PixelRect(0, 0, previous.ViewportSize.Width, previous.ViewportSize.Height));
        }

        // 先核对结构，同构时直接成对计算损伤，避免建表。遇到移动/换序则按 ID 匹配。
        if (SameStructure(previous.Root, current.Root))
        {
            CompareAligned(previous.Root, current.Root, previousSpace, currentSpace, ref changes);
        }
        else
        {
            // 增删、重排与跨父层移动按全局 ID 匹配，保留先当前帧、再已删除层的报告顺序。
            var oldNodes = Collect(previous.Root, previousSpace, 16);
            var newNodes = Collect(current.Root, currentSpace, oldNodes.Count);
            foreach (var (id, entry) in newNodes)
            {
                if (oldNodes.TryGetValue(id, out var old))
                    changes.CompareNode(old, entry);
                else
                {
                    (changes.Added ??= []).Add(id);
                    changes.AddDamage(entry.DeviceBounds);
                }
            }
            foreach (var (id, old) in oldNodes)
            {
                if (newNodes.ContainsKey(id)) continue;
                (changes.Removed ??= []).Add(id);
                changes.AddDamage(old.DeviceBounds);
            }
        }
        return changes.Finish();
    }

    struct Changes
    {
        public List<LayerId>? Added, Removed;
        List<LayerId>? _propertyChanged, _contentChanged;
        List<PixelRect>? _damage;

        public void AddDamage(PixelRect rect)
        {
            if (!rect.IsEmpty) (_damage ??= []).Add(rect);
        }

        public void CompareNode(in NodeInfo old, in NodeInfo current, bool structureKnown = false)
        {
            var node = current.Node;
            if (ReferenceEquals(node, old.Node))
            {
                if (current.DeviceBounds == old.DeviceBounds) return;
            }
            else if (!SameOwnContent(node, old.Node, structureKnown))
                (_contentChanged ??= []).Add(node.Id);
            else if (!SameProperties(node, old.Node))
                (_propertyChanged ??= []).Add(node.Id);
            else return;

            AddDamage(current.DeviceBounds);
            AddDamage(old.DeviceBounds);
        }

        public readonly SceneDiffResult Finish()
        {
            if (_damage is null && Added is null && Removed is null && _propertyChanged is null && _contentChanged is null)
                return s_empty;
            return new SceneDiffResult(Added, Removed, _propertyChanged, _contentChanged,
                _damage is null ? DamageRegion.Empty : new DamageRegion(CollectionsMarshal.AsSpan(_damage)));
        }
    }

    readonly record struct NodeInfo(LayerNode Node, PixelRect DeviceBounds)
    {
        public override string ToString() => nameof(NodeInfo);
    }
    readonly record struct DeviceSpace(Matrix3x2 Matrix, Rect? Clip)
    {
        public override string ToString() => nameof(DeviceSpace);
    }

    static bool SameStructure(LayerNode old, LayerNode current)
    {
        int count = current.Children.Count;
        if (old.Id != current.Id || old.Children.Count != count) return false;
        for (int i = 0; i < count; i++)
        {
            var a = old.Children[i];
            var b = current.Children[i];
            if (!ReferenceEquals(a, b) && !SameStructure(a, b)) return false;
        }
        return true;
    }

    static void CompareAligned(LayerNode old, LayerNode current, in DeviceSpace oldParent, in DeviceSpace newParent,
        ref Changes changes)
    {
        var oldInfo = Map(old, oldParent, out var oldSpace);
        var newInfo = Map(current, newParent, out var newSpace);
        changes.CompareNode(oldInfo, newInfo, structureKnown: true);
        int count = current.Children.Count;
        if (count == 0) return;
        // 共享子树只有在继承的变换、滚动和裁剪都一致时才能跳过，否则要计入新旧两处损伤。
        bool sameSpace = oldSpace.Matrix == newSpace.Matrix && oldSpace.Clip == newSpace.Clip;
        for (int i = 0; i < count; i++)
        {
            var a = old.Children[i];
            var b = current.Children[i];
            if (sameSpace && ReferenceEquals(a, b)) continue;
            CompareAligned(a, b, oldSpace, newSpace, ref changes);
        }
    }

    static Dictionary<LayerId, NodeInfo> Collect(LayerNode root, in DeviceSpace rootSpace, int expectedCapacity)
    {
        Dictionary<LayerId, NodeInfo> map = [with(capacity: expectedCapacity)];
        Walk(root, rootSpace);
        return map;

        void Walk(LayerNode node, in DeviceSpace parent)
        {
            map[node.Id] = Map(node, parent, out var children);
            for (int i = 0; i < node.Children.Count; i++) Walk(node.Children[i], children);
        }
    }

    static NodeInfo Map(LayerNode node, in DeviceSpace parent, out DeviceSpace children)
    {
        var matrix = node.Props.Transform * parent.Matrix;
        var scroll = node.Props.ScrollOffset;
        var deviceClip = parent.Clip;
        if (node.Clip is { } clip)
        {
            var clipDevice = clip.Rect.TransformBounds(matrix);
            deviceClip = deviceClip is { } inherited ? inherited.Intersect(clipDevice) : clipDevice;
        }
        var deviceBounds = node.Bounds.Offset(-scroll.X, -scroll.Y).TransformBounds(matrix);
        if (deviceClip is { } visible) deviceBounds = deviceBounds.Intersect(visible);
        children = new DeviceSpace(scroll == default ? matrix : Matrix3x2.CreateTranslation(-scroll.X, -scroll.Y) * matrix, deviceClip);
        return new NodeInfo(node, PixelRect.RoundOut(deviceBounds));
    }

    static bool SameOwnContent(LayerNode a, LayerNode b, bool structureKnown)
    {
        if (a.Bounds != b.Bounds) return false;
        if (!structureKnown && !ChildrenIdsEqual(a, b)) return false;

        return (a, b) switch
        {
            (ContentLayer ca, ContentLayer cb) => ReferenceEquals(ca.Content, cb.Content),
            (ScrollLayer sa, ScrollLayer sb) => sa.ContentSize == sb.ContentSize && SequenceEqual(sa.SnapPoints, sb.SnapPoints),
            (EffectLayer ea, EffectLayer eb) => ReferenceEquals(ea.Filter, eb.Filter) && ea.BlendMode == eb.BlendMode &&
                NullableRoundRectEquals(ea.Mask, eb.Mask),
            (BackdropLayer ba, BackdropLayer bb) => ba.Shape.Equals(bb.Shape) && ReferenceEquals(ba.Filter, bb.Filter),
            (SurfaceLayer sa, SurfaceLayer sb) => ReferenceEquals(sa.Surface, sb.Surface) && ReferenceEquals(sa.Fallback, sb.Fallback),
            _ => false,
        };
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
