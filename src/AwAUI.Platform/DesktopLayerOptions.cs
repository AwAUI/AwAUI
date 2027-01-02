using System;

namespace AwAUI.Platform;

/// <summary>桌面组件的合成层，从背景到最上层。</summary>
public enum DesktopLayer
{
    Background,
    Bottom,
    Top,
    Overlay,
}

/// <summary>窗口贴靠的输出边缘；未指定的轴居中，同时锚定同一轴的对边时默认沿该轴自动填满（见 <see cref="DesktopLayerOptions.FillAnchoredAxes"/>）。</summary>
[Flags]
public enum DesktopAnchor
{
    None = 0,
    Top = 1,
    Bottom = 2,
    Left = 4,
    Right = 8,
}

/// <summary>
/// 桌面面板、悬浮工具和屏显提示的窗口角色。仅在创建时选择，普通应用窗口无需设置。
/// Wayland 使用 layer-shell；不可用时保留普通托管窗口，可查询 <see cref="WindowCapabilities.DesktopLayer"/>。
/// </summary>
public sealed class DesktopLayerOptions
{
    public DesktopLayer Layer
    {
        get;
        init
        {
            if ((uint)value > (uint)DesktopLayer.Overlay) throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    } = DesktopLayer.Overlay;

    public DesktopAnchor Anchor
    {
        get;
        init
        {
            const DesktopAnchor edges = DesktopAnchor.Top | DesktopAnchor.Bottom | DesktopAnchor.Left | DesktopAnchor.Right;
            if ((value & ~edges) != 0) throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    } = DesktopAnchor.Top | DesktopAnchor.Left;

    /// <summary>到各锚定边缘的逻辑像素距离。</summary>
    public Thickness Margin
    {
        get;
        init
        {
            if (!Valid(value.Top) || !Valid(value.Right) || !Valid(value.Bottom) || !Valid(value.Left))
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;

            static bool Valid(double edge) => edge is >= int.MinValue and <= int.MaxValue;
        }
    }

    /// <summary>目标显示器名称。null 由合成器选择。</summary>
    public string? Output { get; init; }

    /// <summary>预留的工作区宽度或高度。0 避让已有面板，-1 允许覆盖面板。</summary>
    public int ExclusiveZone
    {
        get;
        init
        {
            if (value < -1) throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    } = -1;

    /// <summary>允许用户主动聚焦。默认不接收键盘输入；不支持按需聚焦的合成器仍保持无焦点。</summary>
    public bool KeyboardOnDemand { get; init; }

    /// <summary>
    /// 同时锚定同一轴的对边（<see cref="DesktopAnchor.Left"/> | <see cref="DesktopAnchor.Right"/> 或
    /// <see cref="DesktopAnchor.Top"/> | <see cref="DesktopAnchor.Bottom"/>）时，是否由合成器沿该轴自动填满可用空间。
    /// 默认为 <c>true</c>（Wayland 上向 <c>zwlr_layer_surface_v1.set_size</c> 传 0 并采纳合成器 <c>configure</c> 尺寸）；
    /// 设为 <c>false</c> 时保留固定客户区尺寸。未同时锚定对边的轴始终请求正尺寸。
    /// </summary>
    public bool FillAnchoredAxes { get; init; } = true;
}
