using System;
using System.Linq;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration;

/// <summary>Coarse-pointer density and mobile bottom-sheet behavior for Select and ComboBox.</summary>
public class TouchTargetBottomSheetTests
{
    static TouchTargetBottomSheetTests() => ShadcnTheme.Register();

    static string? A(Element e, string name) => e.GetAttribute(name);

    static Element SlotOrThrow(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot).FirstOrDefault()
        ?? throw new Xunit.Sdk.XunitException($"no element with data-slot=\"{slot}\"");

    static void MakeCoarse(UIRoot root) =>
        ((RenderPipeline)root.Pipeline!).SetPointerCapabilities(PointerCapability.Coarse, PointerCapability.Coarse);

    static UIHarness CoarseShadcnHarness(Func<Node> render) =>
        new(render, appStyleSheets: true, width: 390, height: 700, beforeMount: MakeCoarse);

    static UIHarness FineShadcnHarness(Func<Node> render) =>
        new(render, appStyleSheets: true, width: 390, height: 700);

    static Node SelectNode() => new Select
    {
        Children =
        [
            new SelectTrigger { Children = [new SelectValue { Placeholder = "Choose" }] },
            new SelectContent
            {
                Children =
                [
                    new SelectItem { Value = "one", Children = [new UIText("One")] },
                    new SelectItem { Value = "two", Children = [new UIText("Two")] },
                ],
            },
        ],
    };

    static void OpenSelect(UIHarness h) => h.Click(h.FindAll(e => e.Role == Role.ComboBox).Single());

    [Fact]
    public void Coarse_pointer_enlarges_shadcn_buttons_triggers_and_options_to_44px()
    {
        var h = CoarseShadcnHarness(() => new AwAUI.Controls.StackPanel
        {
            Children =
            [
                new Button { Children = [new UIText("Go")] },
                SelectNode(),
            ],
        });

        var button = SlotOrThrow(h, "button");
        Assert.True(button.GetBoundingClientRect().Width >= 44, button.GetBoundingClientRect().ToString());
        Assert.True(button.GetBoundingClientRect().Height >= 44, button.GetBoundingClientRect().ToString());

        var trigger = SlotOrThrow(h, "select-trigger");
        Assert.True(trigger.GetBoundingClientRect().Height >= 44, trigger.GetBoundingClientRect().ToString());

        OpenSelect(h);
        foreach (var option in h.FindAll(e => e.Role == Role.Option && e.IsVisible))
            Assert.True(option.GetBoundingClientRect().Height >= 44, option.GetBoundingClientRect().ToString());
    }

    [Fact]
    public void Fine_pointer_keeps_the_desktop_popper_form()
    {
        var h = FineShadcnHarness(() => SelectNode());
        var trigger = SlotOrThrow(h, "select-trigger");
        OpenSelect(h);

        var content = SlotOrThrow(h, "select-content");
        var overlay = h.FindAll(e => A(e, "data-slot") == "select-overlay").Single();
        var handle = SlotOrThrow(h, "select-sheet-handle");
        Assert.False(overlay.IsVisible);
        Assert.False(handle.IsVisible);
        Assert.True(content.GetBoundingClientRect().Y >= trigger.GetBoundingClientRect().Bottom - 1,
            $"desktop popup should remain anchored below the trigger: {content.GetBoundingClientRect()}");
        Assert.True(content.GetBoundingClientRect().Width < 390,
            $"desktop popup should not be forced full width: {content.GetBoundingClientRect()}");
    }

    [Fact]
    public void Coarse_pointer_positions_select_as_a_bottom_sheet_with_overlay_and_handle()
    {
        var h = CoarseShadcnHarness(() => SelectNode());
        OpenSelect(h);

        var content = SlotOrThrow(h, "select-content");
        var overlay = h.FindAll(e => A(e, "data-slot") == "select-overlay").Single();
        var handle = SlotOrThrow(h, "select-sheet-handle");
        var box = content.GetBoundingClientRect();
        var scrim = overlay.GetBoundingClientRect();

        Assert.True(overlay.IsVisible);
        Assert.True(handle.IsVisible);
        Assert.Equal(0, scrim.X, 1);
        Assert.Equal(0, scrim.Y, 1);
        Assert.Equal(390, scrim.Width, 1);
        Assert.Equal(700, scrim.Height, 1);
        Assert.Equal(0, box.X, 1);
        Assert.Equal(390, box.Width, 1);
        Assert.Equal(700, box.Bottom, 1);
        Assert.True(box.Height < 700, box.ToString());
    }

    [Fact]
    public void Clicking_the_select_sheet_overlay_closes_it()
    {
        var h = CoarseShadcnHarness(() => SelectNode());
        OpenSelect(h);
        Assert.NotEmpty(h.FindAll(e => e.Role == Role.ListBox));

        h.ClickAt(new Point(195, 8));

        Assert.Empty(h.FindAll(e => e.Role == Role.ListBox));
    }

    [Fact]
    public void Dragging_the_select_sheet_handle_down_past_the_threshold_closes_it()
    {
        var h = CoarseShadcnHarness(() => SelectNode());
        OpenSelect(h);
        var handle = SlotOrThrow(h, "select-sheet-handle");
        var start = handle.GetBoundingClientRect().Center;

        h.PointerDown(start);
        h.PointerMove(new Point(start.X, start.Y + 180));
        h.PointerUp(new Point(start.X, start.Y + 180));

        Assert.Empty(h.FindAll(e => e.Role == Role.ListBox));
    }

    [Fact]
    public void A_short_select_sheet_drag_snaps_back_without_closing()
    {
        var h = CoarseShadcnHarness(() => SelectNode());
        OpenSelect(h);
        var handle = SlotOrThrow(h, "select-sheet-handle");
        var content = SlotOrThrow(h, "select-content");
        var start = handle.GetBoundingClientRect().Center;

        h.PointerDown(start);
        h.PointerMove(new Point(start.X, start.Y + 12));
        h.PointerUp(new Point(start.X, start.Y + 12));

        Assert.NotEmpty(h.FindAll(e => e.Role == Role.ListBox));
        Assert.Null(A(content, "data-dragging"));
    }

    static UIHarness CoarseFluentHarness(Func<Node> render) =>
        new(render, width: 390, height: 700, beforeMount: root =>
        {
            ((RenderPipeline)root.Pipeline!).AddStyleSheet(FluentTheme.StyleSheet);
            root.RootElement.SetAttributeOverride("data-aw-fluent", "");
            FluentTheme.SetVariant(root, FluentThemeVariant.Light);
            MakeCoarse(root);
        });

    static AwAUI.Controls.ComboBox ComboNode() => new()
    {
        Placeholder = "Choose",
        ItemsSource = new[] { "One", "Two", "Three" },
    };

    [Fact]
    public void Coarse_pointer_positions_combobox_as_a_bottom_sheet_and_enlarges_options()
    {
        var h = CoarseFluentHarness(() => ComboNode());
        var trigger = h.FindAll(e => e.Role == Role.ComboBox).Single();
        h.Click(trigger);

        var popup = h.FindAll(e => e.Role == Role.ListBox && e.IsVisible).Single();
        var overlay = h.FindAll(e => e.HasClass("aw-combobox-sheet-overlay")).Single();
        var handle = h.FindAll(e => e.HasClass("aw-combobox-sheet-handle")).Single();
        var box = popup.GetBoundingClientRect();

        Assert.True(overlay.IsVisible);
        Assert.True(handle.IsVisible);
        Assert.Equal(0, box.X, 1);
        Assert.Equal(390, box.Width, 1);
        Assert.Equal(700, box.Bottom, 1);
        Assert.True(trigger.GetBoundingClientRect().Height >= 44, trigger.GetBoundingClientRect().ToString());
        foreach (var option in h.FindAll(e => e.Role == Role.Option && e.IsVisible))
            Assert.True(option.GetBoundingClientRect().Height >= 44, option.GetBoundingClientRect().ToString());
    }

    [Fact]
    public void Dragging_the_combobox_sheet_handle_down_closes_it()
    {
        var h = CoarseFluentHarness(() => ComboNode());
        h.Click(h.FindAll(e => e.Role == Role.ComboBox).Single());
        var handle = h.FindAll(e => e.HasClass("aw-combobox-sheet-handle")).Single();
        var start = handle.GetBoundingClientRect().Center;

        h.PointerDown(start);
        h.PointerMove(new Point(start.X, start.Y + 180));
        h.PointerUp(new Point(start.X, start.Y + 180));

        Assert.Empty(h.FindAll(e => e.Role == Role.ListBox));
    }
}
