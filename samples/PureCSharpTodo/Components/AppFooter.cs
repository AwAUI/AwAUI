using AwAUI.Themes.Fluent;
using AwAUI.UI;
using ButtonCtl = AwAUI.Controls.Button;

namespace PureCSharpTodo.Components;

/// <summary>底部：主题切换演示——命令式调用 FluentTheme，状态仍由 State&lt;bool&gt; 驱动重建。</summary>
public sealed partial class AppFooter : Component
{
    readonly State<bool> _dark = new(false);

    protected override Node Build() =>
        new Div
        {
            Class = "footer",
            Children =
            [
                new Text("Every element above is described by C# code. Try the filters, add a task, or toggle the theme.")
                {
                    Class = "hint",
                },
                new ButtonCtl
                {
                    Id = "theme-toggle",
                    OnClick = _ => ToggleTheme(),
                    Children = [new Text(_dark.Value ? "Light theme" : "Dark theme")],
                },
            ],
        };

    void ToggleTheme()
    {
        _dark.Value = !_dark.Value;
        if (Root is { } root)
            FluentTheme.SetVariant(root, _dark.Value ? FluentThemeVariant.Dark : FluentThemeVariant.Light);
    }
}
