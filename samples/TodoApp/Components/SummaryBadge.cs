using AwAUI.UI;

namespace TodoApp.Components;

/// <summary>
/// 纯 C# 编写的组件（design/12）：与 <c>.awaui</c> 生成的组件完全同质，可在同一棵组件树中互相嵌套。
/// Props 胶水由 <c>AwAUI.Generators</c> 在构建期自动生成。
/// </summary>
public partial class SummaryBadge : Component
{
    public int ActiveCount { get; set; }
    public int TotalCount { get; set; }

    protected override string GlobalStyleSheet => """
        .summary-badge {
            padding: 4px 10px;
            border-radius: 999px;
            border: 1px solid var(--aw-border);
            background-color: var(--aw-bg);
            color: var(--aw-text);
            font-size: 12px;
            font-weight: 600;
            white-space: nowrap;
        }
        """;

    protected override Node Build() =>
        new Div
        {
            Id = "summary-badge",
            Class = "summary-badge",
            Children =
            [
                new Text(ActiveCount == 0
                    ? $"All {TotalCount} done"
                    : $"{ActiveCount} of {TotalCount} left"),
            ],
        };
}
