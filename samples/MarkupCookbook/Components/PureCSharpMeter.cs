using System;
using AwAUI.UI;

namespace MarkupCookbook.Components;

/// <summary>
/// 纯 C# 编写的 Component，用于演示在 .awaui 中与声明式组件双向互操作。
/// </summary>
public sealed partial class PureCSharpMeter : Component
{
    public string Label { get; set; } = "Progress";
    public int Value { get; set; }
    public int Max { get; set; } = 100;

    /// <summary>供父级经组件 <c>@ref</c>（Issue #330）命令式读取存活实例状态。</summary>
    public string DescribeState()
    {
        int clamped = Math.Clamp(Value, 0, Math.Max(1, Max));
        int percent = (int)Math.Round(clamped * 100.0 / Math.Max(1, Max));
        return $"Live PureCSharpMeter: \"{Label}\" = {percent}% (Mounted={IsMounted})";
    }

    protected override Node Build()
    {
        int clamped = Math.Clamp(Value, 0, Math.Max(1, Max));
        int percent = (int)Math.Round(clamped * 100.0 / Math.Max(1, Max));

        return new Div
        {
            Id = "pure-csharp-meter",
            Class = "cb-col",
            Style = "padding: 12px; border-radius: 10px; border: 1px solid var(--cb-border); background-color: var(--cb-surface-muted);",
            Children =
            [
                new Div
                {
                    Class = "cb-row",
                    Style = "justify-content: space-between;",
                    Children =
                    [
                        new Text(Label) { Style = "font-size: 13px; font-weight: 600;" },
                        new Text($"{percent}%") { Id = "meter-percent", Style = "font-size: 13px; color: var(--cb-accent);" },
                    ],
                },
                new Div
                {
                    Style = "height: 8px; border-radius: 999px; background-color: var(--cb-border); overflow: hidden;",
                    Children =
                    [
                        new Div
                        {
                            Style = $"height: 8px; width: {percent}%; background-color: var(--cb-accent);",
                        },
                    ],
                },
            ],
        };
    }
}
