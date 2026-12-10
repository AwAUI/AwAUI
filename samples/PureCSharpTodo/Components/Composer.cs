using AwAUI.UI;
using ButtonCtl = AwAUI.Controls.Button;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace PureCSharpTodo.Components;

/// <summary>
/// 受控输入 + 命令按钮。<see cref="Ref{T}"/> 拿到真实元素，用于添加后把焦点还给输入框。
/// </summary>
public sealed partial class Composer : Component
{
    readonly Ref<Element> _inputRef = new();

    protected override Node Build()
    {
        var store = Use<TodoStore>();
        return new Div
        {
            Class = "composer",
            Children =
            [
                new TextBoxCtl
                {
                    Id = "draft",
                    Class = "draft-input",
                    Watermark = "Add a task and press Enter…",
                    Text = store.Draft.Value,
                    TextChanged = value => store.Draft.Value = value,
                    OnSubmit = _ => AddTask(store),
                    Ref = _inputRef,
                },
                new ButtonCtl
                {
                    Id = "add-task",
                    IsAccent = true,
                    OnClick = _ => AddTask(store),
                    Children = [new Text("Add")],
                },
            ],
        };
    }

    void AddTask(TodoStore store)
    {
        store.Add();
        _inputRef.Current?.Focus();
    }
}
