using AwAUI.UI;
using ButtonCtl = AwAUI.Controls.Button;

namespace PureCSharpTodo.Components;

/// <summary>过滤与批量操作。条件类名用 <c>Cx</c>，条件节点直接在列表里写 null。</summary>
public sealed partial class FilterBar : Component
{
    protected override Node Build()
    {
        var store = Use<TodoStore>();
        var filter = store.Filter.Value;
        int completed = store.CompletedCount.Value;

        return new Div
        {
            Class = "toolbar",
            Children =
            [
                new Div
                {
                    Class = "filters",
                    Children =
                    [
                        FilterButton(store, TodoFilter.All, "All", filter),
                        FilterButton(store, TodoFilter.Active, "Active", filter),
                        FilterButton(store, TodoFilter.Completed, "Completed", filter),
                    ],
                },
                new Div
                {
                    Class = "bulk-actions",
                    Children =
                    [
                        new ButtonCtl
                        {
                            Id = "toggle-all",
                            Children = [new Text("Toggle all")],
                            OnClick = _ => store.ToggleAll(),
                        },
                        completed > 0
                            ? new ButtonCtl
                            {
                                Id = "clear-completed",
                                Children = [new Text($"Clear done ({completed})")],
                                OnClick = _ => store.ClearCompleted(),
                            }
                            : null,
                    ],
                },
            ],
        };
    }

    static Node FilterButton(TodoStore store, TodoFilter value, string label, TodoFilter current) =>
        new ButtonCtl
        {
            Id = "filter-" + value.ToString().ToLowerInvariant(),
            Class = Cx("filter-btn", ("is-selected", current == value)),
            Children = [new Text(label)],
            OnClick = _ => store.Filter.Value = value,
        };
}
