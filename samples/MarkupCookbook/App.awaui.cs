using System.Collections.Generic;
using AwAUI.UI;

namespace MarkupCookbook;

public sealed partial class App
{
    public static readonly IReadOnlyList<RecipeMeta> Recipes =
    [
        new("direct-binding", "01", "Direct Bindings", "State<T>, Computed<T>, zero rebuild"),
        new("forms", "02", "Forms & @bind", "@bind, @bind:event, @bind-Property"),
        new("control-flow", "03", "Control Flow & @key", "@foreach, @switch, @{ }, @:"),
        new("slots", "04", "Slots & Fragments", "Header/Footer slots, <></>, @ref"),
        new("generics", "05", "Generics & Templates", "@typeparam & Context=\"order\""),
        new("splatting", "06", "Attribute Splatting", "@attributes & CaptureUnmatched"),
        new("styles", "07", "Scoped CSS & ::deep", "*.awaui.css & child penetration"),
        new("svg", "08", "Inline SVG & Dynamic", "Static cache vs <Svg Document>"),
        new("imports", "09", "_Imports & Code-Behind", "Layered usings & disambiguation"),
        new("interop", "10", "C# Interop & MVVM", "Pure Component & ObservableState"),
    ];

    public string InitialRecipe { get; set; } = "direct-binding";
    public bool InitialDark { get; set; }

    readonly State<string> _active = new("direct-binding");
    readonly State<bool> _dark = new(false);
    bool _initialized;

    protected override void OnMount()
    {
        if (_initialized) return;
        _initialized = true;
        if (!string.IsNullOrWhiteSpace(InitialRecipe))
            _active.Value = InitialRecipe;
        _dark.Value = InitialDark;
    }

    void SelectRecipe(string id) => _active.Value = id;
    void ToggleTheme() => _dark.Value = !_dark.Value;
}
