using AwAUI.UI;
using ButtonCtl = AwAUI.Controls.Button;
using CheckBoxCtl = AwAUI.Controls.CheckBox;

namespace PureCSharpTodo.Components;

/// <summary>单行任务：Props 由父组件传入，交互写回 Context 中的 store。</summary>
public sealed partial class TodoRow : Component
{
    public TodoItem Item { get; set; } = null!;

    protected override Node Build()
    {
        var store = Use<TodoStore>();
        var item = Item;

        var row = new Div
        {
            Class = Cx("todo-row", ("is-done", item.Completed)),
            Children =
            [
                new CheckBoxCtl
                {
                    IsChecked = item.Completed,
                    IsCheckedChanged = value => store.SetCompleted(item.Id, value == true),
                    AriaLabel = item.Completed
                        ? $"Mark \"{item.Title}\" as active"
                        : $"Mark \"{item.Title}\" as complete",
                },
                new Text(item.Title) { Class = "todo-title" },
                new ButtonCtl
                {
                    Class = "delete-btn",
                    AriaLabel = "Delete " + item.Title,
                    Children = [new Text("Delete")],
                    OnClick = _ => store.Remove(item.Id),
                },
            ],
        };
        row.Attributes["data-todo-id"] = item.Id.ToString();
        return row;
    }
}
