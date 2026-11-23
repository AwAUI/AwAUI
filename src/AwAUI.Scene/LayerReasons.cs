using System;

namespace AwAUI.Scene;

/// <summary>层类型（design/18 的数据模型表）。</summary>
public enum LayerKind : byte
{
    /// <summary>一份 DisplayList（根层、带合成器动画 / will-change / 显式提升的元素）。</summary>
    Content,

    /// <summary>视口裁剪 + 可滚动内容子层 + 滚动范围与吸附点。</summary>
    Scroll,

    /// <summary>组透明度、滤镜、混合模式、遮罩。</summary>
    Effect,

    /// <summary>读取背后内容并施加滤镜（backdrop-filter）。</summary>
    Backdrop,

    /// <summary>外部内容（原生表面、视频帧、DrawCustom）的逃生舱。</summary>
    Surface,
}

/// <summary>
/// 一个层被提升为独立层的原因（design/18）。标志集，DevTools 层树面板直接显示；多个原因可以同时成立。
/// </summary>
[Flags]
public enum LayerReasons
{
    None = 0,

    /// <summary>帧的根层。</summary>
    Root = 1 << 0,

    /// <summary>有合成器动画（可在渲染线程独立推进）。</summary>
    CompositorAnimation = 1 << 1,

    /// <summary>可滚动容器。</summary>
    Scroll = 1 << 2,

    /// <summary>CSS <c>will-change</c> 提示。</summary>
    WillChange = 1 << 3,

    /// <summary>组透明度。</summary>
    Opacity = 1 << 4,

    /// <summary>滤镜。</summary>
    Filter = 1 << 5,

    /// <summary>背景滤镜。</summary>
    Backdrop = 1 << 6,

    /// <summary>遮罩。</summary>
    Mask = 1 << 7,

    /// <summary>带圆角的裁剪。</summary>
    ClipWithRadius = 1 << 8,

    /// <summary>固定定位。</summary>
    Fixed = 1 << 9,

    /// <summary>粘性定位。</summary>
    Sticky = 1 << 10,

    /// <summary>显式提升（-aw-layer 或调用方要求）。</summary>
    Explicit = 1 << 11,
}
