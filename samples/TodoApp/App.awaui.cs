using System;
using System.Collections.Generic;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace TodoApp;

public partial class App
{
    readonly State<List<TodoItem>> _items = new(SeedTodos.Create());
    readonly State<string> _draft = new("");
    readonly State<TodoFilter> _filter = new(TodoFilter.All);
    readonly State<bool> _dark = new(false);

    readonly Computed<int> _activeCount;
    readonly Computed<int> _completedCount;
    readonly Computed<IReadOnlyList<TodoItem>> _visibleItems;
    readonly Action<Guid> _toggleItemHandler;
    readonly Action<Guid> _removeItemHandler;

    public App()
    {
        _toggleItemHandler = ToggleItem;
        _removeItemHandler = RemoveItem;
        _activeCount = new Computed<int>(() =>
        {
            var list = _items.Value;
            int count = 0;
            for (int i = 0; i < list.Count; i++)
                if (!list[i].Completed) count++;
            return count;
        });
        _completedCount = new Computed<int>(() =>
        {
            var list = _items.Value;
            int count = 0;
            for (int i = 0; i < list.Count; i++)
                if (list[i].Completed) count++;
            return count;
        });
        _visibleItems = new Computed<IReadOnlyList<TodoItem>>(() =>
        {
            var list = _items.Value;
            var filter = _filter.Value;
            if (filter == TodoFilter.All) return list;
            bool wantCompleted = filter == TodoFilter.Completed;
            var filtered = new List<TodoItem>(list.Count);
            for (int i = 0; i < list.Count; i++)
                if (list[i].Completed == wantCompleted) filtered.Add(list[i]);
            return filtered;
        });
    }

    string FilterClass(TodoFilter filter) => _filter.Value == filter ? "filter-btn is-selected" : "filter-btn";

    void AddTask()
    {
        string title = _draft.Value.Trim();
        if (title.Length == 0) return;
        _items.Update(list =>
        {
            var next = new List<TodoItem>(list.Count + 1)
            {
                new TodoItem(Guid.NewGuid(), title, false, "Task"),
            };
            next.AddRange(list);
            return next;
        });
        _draft.Value = "";
    }

    void ToggleItem(Guid id) =>
        _items.Update(list =>
        {
            var next = new List<TodoItem>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var t = list[i];
                next.Add(t.Id == id ? t with { Completed = !t.Completed } : t);
            }
            return next;
        });

    void RemoveItem(Guid id) =>
        _items.Update(list =>
        {
            var next = new List<TodoItem>(list.Count);
            for (int i = 0; i < list.Count; i++)
                if (list[i].Id != id) next.Add(list[i]);
            return next;
        });

    void ToggleAll()
    {
        bool markComplete = _activeCount.Value > 0;
        _items.Update(list =>
        {
            var next = new List<TodoItem>(list.Count);
            for (int i = 0; i < list.Count; i++)
                next.Add(list[i] with { Completed = markComplete });
            return next;
        });
    }

    void ClearCompleted() =>
        _items.Update(list =>
        {
            var next = new List<TodoItem>(list.Count);
            for (int i = 0; i < list.Count; i++)
                if (!list[i].Completed) next.Add(list[i]);
            return next;
        });

    void ToggleTheme()
    {
        _dark.Value = !_dark.Value;
        if (Root is { } root)
            FluentTheme.SetVariant(root, _dark.Value ? FluentThemeVariant.Dark : FluentThemeVariant.Light);
    }
}
