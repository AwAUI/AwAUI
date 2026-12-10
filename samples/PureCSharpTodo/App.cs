using AwAUI.UI;
using PureCSharpTodo.Components;

namespace PureCSharpTodo;

/// <summary>
/// 根组件：对应 SwiftUI 的 <c>body</c>，这里是 <see cref="Component.Build"/>。
/// 每次重建返回一棵新的描述树，协调器把它与上一次比较后只写入发生变化的部分。
/// </summary>
public sealed partial class App : Component
{
    readonly TodoStore _store = new();

    /// <summary>手写组件也可以自带全局样式：首次挂载时登记到当前 <see cref="UIRoot"/>。</summary>
    protected override string? GlobalStyleSheet => AppStyles.Css;

    protected override Node Build() => Provide(_store, new Div
    {
        Class = "page",
        Children =
        [
            new Div
            {
                Class = "panel",
                Children =
                [
                    new AppHeader(),
                    new Composer(),
                    new FilterBar(),
                    new TodoList(),
                    new AppFooter(),
                ],
            },
        ],
    });
}
