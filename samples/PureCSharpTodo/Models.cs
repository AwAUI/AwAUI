using System;
using System.Collections.Generic;

namespace PureCSharpTodo;

public enum TodoFilter
{
    All,
    Active,
    Completed,
}

public sealed record TodoItem(Guid Id, string Title, bool Completed);

public static class SeedTodos
{
    public static List<TodoItem> Create() =>
    [
        new TodoItem(Guid.Parse("22222222-2222-2222-2222-222222222201"), "Build the whole UI in C#", true),
        new TodoItem(Guid.Parse("22222222-2222-2222-2222-222222222202"), "Compose components with Build()", false),
        new TodoItem(Guid.Parse("22222222-2222-2222-2222-222222222203"), "Share state through Context", false),
        new TodoItem(Guid.Parse("22222222-2222-2222-2222-222222222204"), "Style with standard CSS", false),
    ];
}
