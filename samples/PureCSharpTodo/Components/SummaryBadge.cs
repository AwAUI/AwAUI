using AwAUI.UI;

namespace PureCSharpTodo.Components;

/// <summary>
/// 普通 Props 组件：父组件每次重建都创建一个新的描述对象，协调器按生成的
/// <c>PropsEqual</c> / <c>AdoptProps</c> 把变化的 Props 写入存活实例，未变化的子树直接跳过。
/// </summary>
public sealed partial class SummaryBadge : Component
{
    public int ActiveCount { get; set; }

    public int TotalCount { get; set; }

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
