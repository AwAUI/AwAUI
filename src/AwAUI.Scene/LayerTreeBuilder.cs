using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.Scene;

/// <summary>
/// 单帧层数与纹理内存预算（design/18「单帧层数与纹理总量有预算」）。超出时构建器按「最久未变化的先合并回父层」降级。
/// </summary>
public sealed class LayerBudget
{
    public LayerBudget(int maxLayers = int.MaxValue, long maxTextureBytes = long.MaxValue)
    {
        MaxLayers = maxLayers;
        MaxTextureBytes = maxTextureBytes;
    }

    /// <summary>一帧允许的最大层数（含根层）。默认不限。</summary>
    public int MaxLayers { get; set; }

    /// <summary>一帧允许的最大纹理内存估算（字节）。默认不限。</summary>
    public long MaxTextureBytes { get; set; }
}

/// <summary>层树构建诊断的类型。</summary>
public enum LayerBuildDiagnosticKind
{
    /// <summary>初始层树超出预算。</summary>
    BudgetExceeded,

    /// <summary>为了满足预算，把最久未变化的层（连同其兄弟）合并回父层。</summary>
    LayerMerged,

    /// <summary>已经没有可合并的层，预算仍无法满足。</summary>
    BudgetUnsatisfied,
}

/// <summary>一条层树构建诊断。</summary>
public sealed class LayerBuildDiagnostic
{
    public LayerBuildDiagnostic(LayerBuildDiagnosticKind kind, LayerId id, string message)
    {
        Kind = kind;
        Id = id;
        Message = message;
    }

    public LayerBuildDiagnosticKind Kind { get; }
    public LayerId Id { get; }
    public string Message { get; }

    public override string ToString() => Message;
}

/// <summary><see cref="LayerTreeBuilder.Build"/> 的结果：不可变层树 + 降级诊断 + 预算统计。</summary>
public sealed class LayerTreeResult
{
    readonly LayerBuildDiagnostic[] _diagnostics;

    public LayerTreeResult(LayerNode root, IReadOnlyList<LayerBuildDiagnostic>? diagnostics, int layerCount, long estimatedTextureBytes)
    {
        Root = root;
        LayerCount = layerCount;
        EstimatedTextureBytes = estimatedTextureBytes;
        if (diagnostics is null || diagnostics.Count == 0)
        {
            _diagnostics = Array.Empty<LayerBuildDiagnostic>();
        }
        else
        {
            _diagnostics = new LayerBuildDiagnostic[diagnostics.Count];
            for (int i = 0; i < diagnostics.Count; i++) _diagnostics[i] = diagnostics[i];
        }
    }

    public LayerNode Root { get; }

    /// <summary>本帧层数（含根层）。</summary>
    public int LayerCount { get; }

    /// <summary>纹理内存估算：各层 Bounds 面积 × 4 字节 × scale²（含根层；只是预算启发式）。</summary>
    public long EstimatedTextureBytes { get; }

    public IReadOnlyList<LayerBuildDiagnostic> Diagnostics => _diagnostics;
}

/// <summary>
/// 从 <see cref="LayerDescription"/> 构建不可变层树（design/18）。
/// <list type="bullet">
/// <item>结构共享：与上一帧内容、属性、子层都相同的节点直接复用同一个对象（引用相等）。</item>
/// <item>预算降级：层数或纹理估算超限时，选择「最久未变化的层」所在的 <see cref="ContentLayer"/> 父层，
/// 把该父层的全部子层按顺序压平进父层内容（一次合并整个子层列表，保证绘制顺序不变），并产出诊断。</item>
/// </list>
/// 同一个构建器实例持有上一帧与各层的「未变化年龄」，因此跨帧复用；多线程不共享实例。
/// </summary>
public sealed class LayerTreeBuilder
{
    readonly LayerBudget _budget;
    // 两帧交替使用索引；只在构建成功后交换，失败或合并后不保留废弃的层与显示列表。
    Dictionary<LayerId, LayerState> _previous = [];
    Dictionary<LayerId, LayerState> _next = [];
    LayerTreeResult? _lastResult;
    readonly record struct LayerState(LayerNode Node, int Age)
    {
        public override string ToString() => nameof(LayerState);
    }

    public LayerTreeBuilder(LayerBudget? budget = null) => _budget = budget ?? new LayerBudget();

    public LayerBudget Budget => _budget;

    /// <summary>构建层树。<paramref name="scale"/> 只用于纹理内存估算，取设备像素 / 逻辑像素。</summary>
    public LayerTreeResult Build(LayerDescription description, double scale = 1)
    {
        if (description is null) throw new ArgumentNullException(nameof(description));
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale))
            throw new ArgumentOutOfRangeException(nameof(scale), "Scale must be a positive finite number.");

        try
        {
            int layerCount = 0;
            long textureBytes = 0;
            var root = BuildNode(description, 0, scale, ref layerCount, ref textureBytes);
            List<LayerBuildDiagnostic>? diagnostics = null;
            if (layerCount > _budget.MaxLayers || textureBytes > _budget.MaxTextureBytes)
            {
                diagnostics = [];
                root = ApplyBudget(root, scale, diagnostics, ref layerCount, ref textureBytes);
                // 压平还会替换候选的祖先。索引必须指向最终树，不能把合并前的节点带到下一帧。
                Index(root);
            }

            // 整树复用仍需更新年龄。缩放可能改变纹理估算，降级诊断也只属于当帧。
            var result = diagnostics is null && _lastResult is { } last && ReferenceEquals(root, last.Root) &&
                last.EstimatedTextureBytes == textureBytes
                ? last : new LayerTreeResult(root, diagnostics, layerCount, textureBytes);
            _lastResult = diagnostics is null ? result : null;
            (_previous, _next) = (_next, _previous);
            return result;
        }
        finally
        {
            _next.Clear();
            // 大场景退场后不让临时表长期占用峰值容量。
            if (_next.Capacity > 1024 && _next.Capacity / 4 > _previous.Count) _next.TrimExcess();
        }
    }

    LayerNode ApplyBudget(LayerNode root, double scale, List<LayerBuildDiagnostic> diagnostics,
        ref int layerCount, ref long textureBytes)
    {
        diagnostics.Add(new LayerBuildDiagnostic(
            LayerBuildDiagnosticKind.BudgetExceeded, root.Id,
            $"层树超出预算：{layerCount}/{_budget.MaxLayers} 层，纹理估算 {textureBytes}/{_budget.MaxTextureBytes} 字节。"));

        int guard = layerCount + 1;
        while ((layerCount > _budget.MaxLayers || textureBytes > _budget.MaxTextureBytes) && guard-- > 0)
        {
            var candidate = FindMergeCandidate(root, _next);
            if (candidate is null)
            {
                diagnostics.Add(new LayerBuildDiagnostic(
                    LayerBuildDiagnosticKind.BudgetUnsatisfied, root.Id,
                    $"已没有可合并的层，预算仍未满足：{layerCount}/{_budget.MaxLayers} 层，纹理估算 {textureBytes}/{_budget.MaxTextureBytes} 字节。"));
                break;
            }

            List<LayerId> mergedIds = [with(capacity: candidate.Value.Parent.Children.Count)];
            for (int i = 0; i < candidate.Value.Parent.Children.Count; i++)
                mergedIds.Add(candidate.Value.Parent.Children[i].Id);

            var replacement = MergeChildren(candidate.Value.Parent);
            root = Replace(root, candidate.Value.Parent.Id, replacement);

            diagnostics.Add(new LayerBuildDiagnostic(
                LayerBuildDiagnosticKind.LayerMerged, candidate.Value.OldestChild.Id,
                $"按「最久未变化优先」把层 {candidate.Value.OldestChild.Id}（未变化 {candidate.Value.Age} 帧）" +
                $"及其 {mergedIds.Count - 1} 个兄弟合并回父层 {candidate.Value.Parent.Id}；" +
                $"合并的层：[{string.Join(", ", mergedIds)}]。"));

            for (int i = 0; i < mergedIds.Count; i++) RemoveSubtree(candidate.Value.Parent.Children[i], _next);
            _next[replacement.Id] = new LayerState(replacement, 0);

            layerCount = 0;
            textureBytes = 0;
            Measure(root, scale, ref layerCount, ref textureBytes);
        }
        return root;
    }

    /// <summary>丢弃上一帧，下一次构建不进行结构共享。</summary>
    public void Reset()
    {
        _lastResult = null;
        _previous.Clear();
        _previous.TrimExcess();
        _next.TrimExcess();
    }

    LayerNode BuildNode(LayerDescription description, int depth, double scale, ref int layerCount, ref long textureBytes)
    {
        if (depth > 512) throw new InvalidOperationException("Layer tree is nested deeper than 512 levels.");

        _previous.TryGetValue(description.Id, out var old);
        var previous = old.Node;
        int count = description.Children.Count;
        var prior = previous?.Children;
        // 按需复制：兄弟节点一致时借用不可变列表，遇到第一处变化再补齐前缀。
        LayerNode[]? changed = count > 0 && prior?.Count != count ? new LayerNode[count] : null;
        for (int i = 0; i < count; i++)
        {
            var child = BuildNode(description.Children[i], depth + 1, scale, ref layerCount, ref textureBytes);
            if (changed is null)
            {
                if (ReferenceEquals(prior![i], child)) continue;
                changed = new LayerNode[count];
                for (int j = 0; j < i; j++) changed[j] = prior[j];
            }
            changed[i] = child;
        }

        LayerNode node;
        int age = 0;
        if (changed is null && previous is not null && prior!.Count == count && SameValues(previous, description))
        {
            node = previous;
            age = old.Age + 1;
        }
        else
        {
            IReadOnlyList<LayerNode> children = changed is not null ? new LayerNode.OwnedChildren(changed) :
                count == 0 ? Array.Empty<LayerNode>() : prior!;
            node = CreateNode(description, children);
        }
        _next[node.Id] = new LayerState(node, age);
        layerCount++;
        textureBytes = SaturatingAdd(textureBytes, EstimateTextureBytes(node.Bounds, scale));
        return node;
    }

    static bool SameValues(LayerNode previous, LayerDescription description)
    {
        if (previous.Bounds != description.Bounds) return false;
        if (previous.Props != description.Props) return false;
        if (!NullableRoundRectEquals(previous.Clip, description.Clip)) return false;
        if (previous.Reasons != description.Reasons) return false;

        return (previous, description) switch
        {
            (ContentLayer prev, ContentLayerDescription desc) =>
                ReferenceEquals(prev.Content, desc.Content),
            (ScrollLayer prev, ScrollLayerDescription desc) =>
                prev.ContentSize == desc.ContentSize && SequenceEqual(prev.SnapPoints, desc.SnapPoints),
            (EffectLayer prev, EffectLayerDescription desc) =>
                ReferenceEquals(prev.Filter, desc.Filter) &&
                prev.BlendMode == desc.BlendMode &&
                NullableRoundRectEquals(prev.Mask, desc.Mask),
            (BackdropLayer prev, BackdropLayerDescription desc) =>
                prev.Shape.Equals(desc.Shape) && ReferenceEquals(prev.Filter, desc.Filter),
            (SurfaceLayer prev, SurfaceLayerDescription desc) =>
                ReferenceEquals(prev.Surface, desc.Surface) && ReferenceEquals(prev.Fallback, desc.Fallback),
            _ => false,
        };
    }

    static LayerNode CreateNode(LayerDescription description, IReadOnlyList<LayerNode> children) =>
        description switch
        {
            ContentLayerDescription c => new ContentLayer(c.Id, c.Bounds, c.Content, c.Props, c.Clip, c.Reasons, children),
            ScrollLayerDescription s => new ScrollLayer(s.Id, s.Bounds, s.ContentSize, s.Props, s.Clip, s.Reasons, children, s.SnapPoints),
            EffectLayerDescription e => new EffectLayer(e.Id, e.Bounds, e.Props, e.Clip, e.Reasons, children, e.Filter, e.BlendMode, e.Mask),
            BackdropLayerDescription b => new BackdropLayer(b.Id, b.Bounds, b.Shape, b.Filter, b.Props, b.Clip, b.Reasons, children),
            SurfaceLayerDescription s => new SurfaceLayer(s.Id, s.Bounds, s.Surface, s.Fallback, s.Props, s.Clip, s.Reasons, children),
        };

    // ---------------------------------------------------------------- 年龄与预算

    void Index(LayerNode node)
    {
        _next.TryGetValue(node.Id, out var state);
        _next[node.Id] = new LayerState(node, state.Age);
        for (int i = 0; i < node.Children.Count; i++) Index(node.Children[i]);
    }

    static void Measure(LayerNode node, double scale, ref int layerCount, ref long textureBytes)
    {
        layerCount++;
        textureBytes = SaturatingAdd(textureBytes, EstimateTextureBytes(node.Bounds, scale));
        for (int i = 0; i < node.Children.Count; i++)
            Measure(node.Children[i], scale, ref layerCount, ref textureBytes);
    }

    static long EstimateTextureBytes(Rect bounds, double scale)
    {
        if (bounds.IsEmpty || !bounds.IsFinite) return 0;
        double width = Math.Ceiling(bounds.Width * scale);
        double height = Math.Ceiling(bounds.Height * scale);
        double bytes = width * height * 4;
        if (double.IsNaN(bytes) || bytes <= 0) return 0;
        return bytes >= long.MaxValue ? long.MaxValue : (long)bytes;
    }

    static long SaturatingAdd(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;

    readonly struct MergeCandidate
    {
        public MergeCandidate(ContentLayer parent, LayerNode oldestChild, int age, int depth)
        {
            Parent = parent;
            OldestChild = oldestChild;
            Age = age;
            Depth = depth;
        }

        public ContentLayer Parent { get; }
        public LayerNode OldestChild { get; }
        public int Age { get; }
        public int Depth { get; }
    }

    /// <summary>
    /// 找到「最久未变化的层」所在的、可以把子层压平进自身内容的 <see cref="ContentLayer"/> 父层。
    /// 年龄相同时优先更深的父层（少破坏上层结构），再按最小的子层 ID 保证确定性。
    /// </summary>
    static MergeCandidate? FindMergeCandidate(LayerNode root, Dictionary<LayerId, LayerState> layers)
    {
        MergeCandidate? best = null;
        Walk(root, 0);

        void Walk(LayerNode node, int depth)
        {
            if (node is ContentLayer content && node.Children.Count > 0)
            {
                LayerNode? oldest = null;
                int oldestAge = -1;
                for (int i = 0; i < node.Children.Count; i++)
                {
                    var child = node.Children[i];
                    int age = layers.TryGetValue(child.Id, out var state) ? state.Age : 0;
                    if (age > oldestAge || (age == oldestAge && oldest is not null && child.Id.Value < oldest.Id.Value))
                    {
                        oldest = child;
                        oldestAge = age;
                    }
                }

                if (oldest is not null)
                {
                    bool better = best is null || oldestAge > best.Value.Age ||
                                  (oldestAge == best.Value.Age && depth > best.Value.Depth) ||
                                  (oldestAge == best.Value.Age && depth == best.Value.Depth &&
                                   oldest.Id.Value < best.Value.OldestChild.Id.Value);
                    if (better) best = new MergeCandidate(content, oldest, oldestAge, depth);
                }
            }

            for (int i = 0; i < node.Children.Count; i++) Walk(node.Children[i], depth + 1);
        }

        return best;
    }

    static ContentLayer MergeChildren(ContentLayer parent)
    {
        using var context = new DrawingContext();
        context.DrawDisplayList(parent.Content);
        for (int i = 0; i < parent.Children.Count; i++)
            SceneFlattener.AppendLayer(context, parent.Children[i]);

        return new ContentLayer(parent.Id, parent.Bounds, context.Finish(), parent.Props, parent.Clip,
            parent.Reasons, Array.Empty<LayerNode>());
    }

    static void RemoveSubtree(LayerNode node, Dictionary<LayerId, LayerState> layers)
    {
        layers.Remove(node.Id);
        for (int i = 0; i < node.Children.Count; i++) RemoveSubtree(node.Children[i], layers);
    }

    // ---------------------------------------------------------------- 不可变替换

    static LayerNode Replace(LayerNode current, LayerId targetId, LayerNode replacement)
    {
        if (current.Id == targetId) return replacement;
        if (current.Children.Count == 0) return current;

        LayerNode[]? children = null;
        for (int i = 0; i < current.Children.Count; i++)
        {
            var child = current.Children[i];
            var updated = Replace(child, targetId, replacement);
            if (ReferenceEquals(updated, child)) continue;
            children ??= CopyChildren(current);
            children[i] = updated;
        }

        return children is null ? current : WithChildren(current, new LayerNode.OwnedChildren(children));
    }

    static LayerNode[] CopyChildren(LayerNode node)
    {
        var copy = new LayerNode[node.Children.Count];
        for (int i = 0; i < copy.Length; i++) copy[i] = node.Children[i];
        return copy;
    }

    static LayerNode WithChildren(LayerNode node, IReadOnlyList<LayerNode> children) =>
        node switch
        {
            ContentLayer content => new ContentLayer(content.Id, content.Bounds, content.Content, content.Props,
                content.Clip, content.Reasons, children),
            ScrollLayer scroll => new ScrollLayer(scroll.Id, scroll.Bounds, scroll.ContentSize, scroll.Props,
                scroll.Clip, scroll.Reasons, children, scroll.SnapPoints),
            EffectLayer effect => new EffectLayer(effect.Id, effect.Bounds, effect.Props, effect.Clip,
                effect.Reasons, children, effect.Filter, effect.BlendMode, effect.Mask),
            BackdropLayer backdrop => new BackdropLayer(backdrop.Id, backdrop.Bounds, backdrop.Shape, backdrop.Filter,
                backdrop.Props, backdrop.Clip, backdrop.Reasons, children),
            SurfaceLayer surface => new SurfaceLayer(surface.Id, surface.Bounds, surface.Surface, surface.Fallback,
                surface.Props, surface.Clip, surface.Reasons, children),
        };

    // ---------------------------------------------------------------- 小工具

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
