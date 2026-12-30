using System.Globalization;
using AwAUI.UI;

namespace MarkupCookbook.Recipes.ImportsAndNamespaces;

internal sealed partial class ImportsNamespacesRecipe
{
    int _count;

    public State<string> LastAction { get; } = new("No button clicked yet.");

    void RecordFluent()
    {
        _count++;
        LastAction.Value = string.Create(CultureInfo.InvariantCulture, $"#{_count}: AwAUI.Controls.Button invoked (code-behind)");
    }

    void RecordPrimitive()
    {
        _count++;
        LastAction.Value = string.Create(CultureInfo.InvariantCulture, $"#{_count}: AwAUI.UI.Button invoked (code-behind)");
    }
}
