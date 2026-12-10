using System;
using System.Collections.Generic;
using AwAUI.UI;

namespace PureCSharpTodo;

/// <summary>
/// 应用状态：普通的 C# 对象，不依赖任何 UI 基类。
/// <see cref="State{T}"/> 写入后只让读过它的组件重建；<see cref="Computed{T}"/> 惰性派生并缓存。
/// 通过 <c>Provide(_store, ...)</c> 注入组件树，子组件用 <c>Use&lt;TodoStore&gt;()</c> 读取，无需逐层传参。
/// </summary>
public sealed class TodoStore
{
    public State<List<TodoItem>> Items { get; } = new(SeedTodos.Create());

    public State<string> Draft { get; } = new("");

    public State<TodoFilter> Filter { get; } = new(TodoFilter.All);

    public Computed<int> ActiveCount { get; }

    public Computed<int> CompletedCount { get; }

    public Computed<IReadOnlyList<TodoItem>> VisibleItems { get; }

    public TodoStore()
    {
        ActiveCount = new Computed<int>(() =>
        {
            var items = Items.Value;
            int count = 0;
            for (int i = 0; i < items.Count; i++)
                if (!items[i].Completed) count++;
            return count;
        });

        CompletedCount = new Computed<int>(() =>
        {
            var items = Items.Value;
            int count = 0;
            for (int i = 0; i < items.Count; i++)
                if (items[i].Completed) count++;
            return count;
        });

        VisibleItems = new Computed<IReadOnlyList<TodoItem>>(() =>
        {
            var items = Items.Value;
            var filter = Filter.Value;
            if (filter == TodoFilter.All) return items;

            bool wantCompleted = filter == TodoFilter.Completed;
            var visible = new List<TodoItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
                if (items[i].Completed == wantCompleted) visible.Add(items[i]);
            return visible;
        });
    }

    public void Add()
    {
        string title = Draft.Value.Trim();
        if (title.Length == 0) return;

        Items.Update(items =>
        {
            var next = new List<TodoItem>(items.Count + 1)
            {
                new TodoItem(Guid.NewGuid(), title, false),
            };
            next.AddRange(items);
            return next;
        });
        Draft.Value = "";
    }

    public void SetCompleted(Guid id, bool completed) =>
        Items.Update(items =>
        {
            var next = new List<TodoItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                next.Add(item.Id == id && item.Completed != completed ? item with { Completed = completed } : item);
            }
            return next;
        });

    public void Remove(Guid id) =>
        Items.Update(items =>
        {
            var next = new List<TodoItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
                if (items[i].Id != id) next.Add(items[i]);
            return next;
        });

    public void ToggleAll()
    {
        bool complete = ActiveCount.Value > 0;
        Items.Update(items =>
        {
            var next = new List<TodoItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
                next.Add(items[i] with { Completed = complete });
            return next;
        });
    }

    public void ClearCompleted() =>
        Items.Update(items =>
        {
            var next = new List<TodoItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
                if (!items[i].Completed) next.Add(items[i]);
            return next;
        });
}
