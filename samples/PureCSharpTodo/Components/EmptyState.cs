using AwAUI.UI;

namespace PureCSharpTodo.Components;

/// <summary>空状态：组件就是普通类，可以任意拆分、复用。</summary>
public sealed partial class EmptyState : Component
{
    protected override Node Build() =>
        new Div
        {
            Id = "empty-state",
            Class = "empty",
            Children =
            [
                new Text("No tasks in this view") { Class = "empty-title" },
                new Text("Type a task above or switch the filter.") { Class = "empty-hint" },
            ],
        };
}
