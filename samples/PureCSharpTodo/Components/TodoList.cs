using AwAUI.UI;

namespace PureCSharpTodo.Components;

/// <summary>
/// 列表：读取 Computed 后的可见项，为每个子组件设置 <c>Key</c>。
/// Key 让协调器在过滤 / 重排时按身份匹配存活组件，而不是按位置复用（React 的 key 语义）。
/// </summary>
public sealed partial class TodoList : Component
{
    protected override Node Build()
    {
        var store = Use<TodoStore>();
        var items = store.VisibleItems.Value;
        if (items.Count == 0) return new EmptyState();

        var list = new Div { Id = "todo-list", Class = "list" };
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            list.Children.Add(new TodoRow { Key = item.Id, Item = item });
        }
        return list;
    }
}
