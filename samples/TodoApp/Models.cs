using System;
using System.Collections.Generic;

namespace TodoApp;

public enum TodoFilter
{
    All,
    Active,
    Completed,
}

public sealed record TodoItem(Guid Id, string Title, bool Completed, string Tag);

public static class SeedTodos
{
    public static List<TodoItem> Create() =>
    [
        new TodoItem(Guid.Parse("11111111-1111-1111-1111-111111111101"), "Explore .awaui declarative markup & scoped CSS", true, "Markup"),
        new TodoItem(Guid.Parse("11111111-1111-1111-1111-111111111102"), "Press F12 to inspect the element tree with DevTools", false, "DevTools"),
        new TodoItem(Guid.Parse("11111111-1111-1111-1111-111111111103"), "Mix a pure C# component (SummaryBadge) into .awaui", false, "Interop"),
        new TodoItem(Guid.Parse("11111111-1111-1111-1111-111111111104"), "Try publishing HelloWorld with NativeAOT", false, "AOT"),
    ];
}
