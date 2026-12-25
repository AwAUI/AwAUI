using AwAUI.UI;

namespace $rootnamespace$;

[AwAuiPreview("Default", Width = 420, Height = 220)]
public sealed partial class $safeitemname$ : Component
{
    readonly State<int> _count = new(0);

    public string Title { get; set; } = "$safeitemname$";

    protected override Node Build() => new Div
    {
        Style = "display: flex; flex-direction: column; gap: 12px; padding: 20px; border-radius: 12px; border: 1px solid var(--aw-border, #e2e8f0); background-color: var(--aw-surface, #ffffff); color: var(--aw-text, #0f172a);",
        Children =
        [
            new Text(Title) { Style = "font-size: 18px; font-weight: 700;" },
            new Text($"Clicked {_count.Value} times") { Style = "font-size: 14px; color: var(--aw-text-muted, #64748b);" },
            new Button
            {
                Style = "align-self: flex-start; height: 34px; padding: 0 14px; border-radius: 8px; background-color: #2563eb; color: #ffffff; cursor: pointer;",
                OnClick = _ => _count.Value++,
                Children = [new Text("Increment")],
            },
        ],
    };
}
