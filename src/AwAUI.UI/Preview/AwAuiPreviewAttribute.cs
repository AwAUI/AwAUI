using System;

namespace AwAUI.UI;

/// <summary>
/// 声明一个用于 IDE 实时预览（VS Code / Rider Live Preview）的组件变体或静态工厂方法。
/// <para>
/// 可标注在 <see cref="Component"/> 类上，或标注在返回 <see cref="Node"/> 的无参 <c>static</c> 工厂方法上，
/// 以提供泛型实参、必填 Props、Mock <see cref="Context"/> 依赖以及多主题/多尺寸同屏变体。
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class AwAuiPreviewAttribute : Attribute
{
    public AwAuiPreviewAttribute(string? name = null)
    {
        Name = name;
    }

    /// <summary>预览变体显示名称（为空时取方法名或类名）。</summary>
    public string? Name { get; }

    /// <summary>逻辑画布宽度（默认 640）。</summary>
    public int Width { get; set; } = 640;

    /// <summary>逻辑画布高度（默认 420）。</summary>
    public int Height { get; set; } = 420;

    /// <summary>设备像素比（默认 1.0）。</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>是否默认以暗色主题渲染（影响 <c>prefers-color-scheme</c>）。</summary>
    public bool Dark { get; set; }

    /// <summary>是否启用高对比度模式。</summary>
    public bool HighContrast { get; set; }

    /// <summary>是否启用缩减动画偏好。</summary>
    public bool ReducedMotion { get; set; }

    /// <summary>可选分组名，用于在预览面板中归类多个变体。</summary>
    public string? Group { get; set; }
}
