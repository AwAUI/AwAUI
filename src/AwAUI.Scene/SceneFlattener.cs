using System;
using AwAUI.Graphics;

namespace AwAUI.Scene;

/// <summary>
/// 把层树压平成一份 DisplayList（design/18「软件后端没有层缓存：合成器把层树压平，直接重放 DisplayList」）。
/// 它也是软件合成器的逐像素参考实现：合成结果应与「整棵树压平后直接重放」一致。
/// <para>
/// 每个层按以下顺序展开（与 <see cref="SoftwareCompositor"/> 的语义一致）：
/// 变换 → 裁剪 / 遮罩 → 组透明度 / 混合 / 滤镜 → 滚动平移 → 自身内容 → 子层。
/// 根层同样适用，因此压平结果的坐标就是根的局部坐标（通常等于目标坐标）。
/// </para>
/// </summary>
public static class SceneFlattener
{
    /// <summary>把层树压平成一份 DisplayList（根的局部坐标）。</summary>
    public static DisplayList Flatten(LayerNode root)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        using var context = new DrawingContext();
        AppendLayer(context, root);
        return context.Finish();
    }

    /// <summary>
    /// 把一个层（含自身属性、内容与全部子层）追加到 <paramref name="context"/> 的当前变换与裁剪之下。
    /// 供层树构建器的预算降级把子层压平进父层内容。
    /// </summary>
    internal static void AppendLayer(DrawingContext context, LayerNode layer)
    {
        var props = layer.Props;
        context.Save();
        if (!props.Transform.IsIdentity) context.Transform(props.Transform);

        if (layer.Clip is { } clip)
        {
            if (clip.IsRect) context.ClipRect(clip.Rect);
            else context.ClipRoundRect(clip);
        }

        var effect = layer as EffectLayer;
        if (effect?.Mask is { } mask) context.ClipRoundRect(mask);

        float opacity = ClampOpacity(props.Opacity);
        bool group = opacity < 1f ||
                     (effect is not null && (effect.Filter is not null || effect.BlendMode != BlendMode.SrcOver));
        if (group)
        {
            context.PushLayer(new LayerOptions(opacity, effect?.BlendMode ?? BlendMode.SrcOver,
                layer.Bounds, effect?.Filter));
        }

        var scroll = props.ScrollOffset;
        if (scroll.X != 0 || scroll.Y != 0) context.Translate(-scroll.X, -scroll.Y);

        switch (layer)
        {
            case ContentLayer content:
                context.DrawDisplayList(content.Content);
                break;
            case SurfaceLayer surface:
                if (surface.Fallback is not null) context.DrawDisplayList(surface.Fallback);
                break;
            case BackdropLayer backdrop:
                if (backdrop.Filter is not null)
                    context.DrawBackdrop(backdrop.Shape, backdrop.Filter, 1f);
                break;
        }

        for (int i = 0; i < layer.Children.Count; i++) AppendLayer(context, layer.Children[i]);

        if (group) context.PopLayer();
        context.Restore();
    }

    static float ClampOpacity(float value)
    {
        if (float.IsNaN(value)) return 1f;
        if (value <= 0f) return 0f;
        return value >= 1f ? 1f : value;
    }
}
