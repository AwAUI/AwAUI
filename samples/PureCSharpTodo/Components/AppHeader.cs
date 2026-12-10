using AwAUI.UI;

namespace PureCSharpTodo.Components;

/// <summary>标题 + 实时统计。子组件通过 Context 读取状态，不需要父组件传参。</summary>
public sealed partial class AppHeader : Component
{
    protected override Node Build()
    {
        var store = Use<TodoStore>();
        return new Div
        {
            Class = "header",
            Children =
            [
                new Div
                {
                    Class = "heading",
                    Children =
                    [
                        new Text("Tasks") { Class = "title" },
                        new Text("100% C# UI · Component.Build(), State<T>, Computed<T>, Context")
                        {
                            Class = "subtitle",
                        },
                    ],
                },
                new SummaryBadge
                {
                    ActiveCount = store.ActiveCount.Value,
                    TotalCount = store.Items.Value.Count,
                },
            ],
        };
    }
}
