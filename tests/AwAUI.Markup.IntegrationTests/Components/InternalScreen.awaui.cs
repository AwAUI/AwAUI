namespace AwAUI.Markup.IntegrationTests.Components;

internal sealed record InternalBadgeData(string Code, string Label);

internal sealed partial class InternalScreen : AwAUI.UI.Component
{
    public InternalBadgeData Data { get; set; } = new("INT", "Internal");
}
