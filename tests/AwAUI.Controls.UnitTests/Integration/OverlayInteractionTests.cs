using AwAUI.Platform;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls.UnitTests.Integration;

/// <summary>
/// Focus, dismissal and timing coverage for the menu / overlay, tooltip and repeating button surfaces
/// called out by the 9c handoff: outside dismissal, disabled items, delayed tooltips and hold-to-repeat.
/// </summary>
public class OverlayInteractionTests
{
    static List<Element> Popups(UIHarness h) =>
        h.FindAll(e => e.Role == Role.Menu && e.IsVisible);

    [Fact]
    public void MenuFlyout_closes_on_escape_and_outside_pointer()
    {
        var h = new UIHarness(() => new MenuFlyout
        {
            Trigger = "Actions",
            Children =
            [
                new MenuFlyoutItem { Children = [new UIText("Rename")] },
                new MenuFlyoutItem { Children = [new UIText("Archive")] },
            ],
        });

        var trigger = h.FindAll(e => e.GetAttribute("part") == "trigger").Single();
        h.Click(trigger);
        Assert.Single(Popups(h));

        h.Escape();
        Assert.Empty(Popups(h));
        Assert.True(trigger.IsFocused);

        h.Click(trigger);
        Assert.Single(Popups(h));
        h.ClickAt(new Point(5, 595));
        Assert.Empty(Popups(h));
    }

    [Fact]
    public void MenuFlyout_keyboard_skips_disabled_items()
    {
        var h = new UIHarness(() => new MenuFlyout
        {
            Trigger = "Actions",
            Children =
            [
                new MenuFlyoutItem { Id = "disabled", IsEnabled = false, Children = [new UIText("Archive")] },
                new MenuFlyoutItem { Id = "enabled", Children = [new UIText("Rename")] },
            ],
        });

        var trigger = h.FindAll(e => e.GetAttribute("part") == "trigger").Single();
        trigger.Focus();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");

        Assert.Single(Popups(h));
        Assert.Equal("enabled", h.Focused?.Id);
    }

    [Fact]
    public void ToolTip_waits_for_the_show_delay_and_closes_on_escape()
    {
        var clock = new ManualUIClock();
        var h = new UIHarness(() => new ToolTip
        {
            Content = "More information",
            Children = [new UIButton { Id = "tip", Children = [new UIText("Hover")] }],
        });
        h.Root.Clock = clock;

        h.PointerMove(h.ById("tip").GetBoundingClientRect().Center, PointerButtons.None);
        Assert.Empty(h.FindAll(e => e.Role == Role.Tooltip && e.IsVisible));

        clock.Advance(TimeSpan.FromMilliseconds(520));
        h.Frame();
        Assert.Single(h.FindAll(e => e.Role == Role.Tooltip && e.IsVisible));

        h.Escape();
        Assert.Empty(h.FindAll(e => e.Role == Role.Tooltip && e.IsVisible));
    }

    [Fact]
    public void RepeatButton_repeats_while_held_and_stops_on_release()
    {
        int clicks = 0;
        var clock = new ManualUIClock();
        var h = new UIHarness(() => new RepeatButton
        {
            Delay = 200,
            Interval = 100,
            OnClick = _ => clicks++,
            Children = [new UIText("Hold")],
        });
        h.Root.Clock = clock;

        var button = h.FindAll(e => e.GetAttribute("part") == "button").Single();
        var center = button.GetBoundingClientRect().Center;
        h.PointerDown(center);
        Assert.Equal(0, clicks);

        clock.Advance(TimeSpan.FromMilliseconds(210));
        h.Frame();
        Assert.Equal(1, clicks);

        clock.Advance(TimeSpan.FromMilliseconds(250));
        h.Frame();
        Assert.Equal(3, clicks);

        h.PointerUp(center);
        int settled = clicks;
        clock.Advance(TimeSpan.FromMilliseconds(500));
        h.Frame();
        Assert.Equal(settled, clicks);
    }

    [Fact]
    public void SplitButton_dropdown_activates_a_menu_item_with_the_keyboard()
    {
        int selected = 0;
        var h = new UIHarness(() => new SplitButton
        {
            Children = [new UIText("Save")],
            Items = [new MenuItem { Header = "Save as", OnClick = _ => selected++ }],
        });

        h.Click(h.FindAll(e => e.GetAttribute("part") == "toggle").Single());
        Assert.Single(Popups(h));

        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal(1, selected);
        Assert.Empty(Popups(h));
    }

    [Theory]
    [InlineData("width: 0; height: 0;")]
    [InlineData("width: 0; height: 20px;")]
    [InlineData("width: 24px; height: 0;")]
    public void Popup_opens_for_zero_area_element_anchor_inside_visible_clip(string anchorStyle)
    {
        var anchorRef = new Ref<Element>();
        var h = new UIHarness(() => new Div
        {
            Style = "padding: 24px;",
            Children =
            [
                new Div { Id = "zero-anchor", Ref = anchorRef, Style = anchorStyle },
                new Popup
                {
                    Id = "zero-popup",
                    Anchor = anchorRef,
                    IsOpen = true,
                    Content = new Div { Style = "width: 100px; height: 32px;", Children = [new UIText("BUBBLE")] },
                },
            ],
        });

        var popup = h.FindAll(e => e.Id == "zero-popup" && e.IsVisible).SingleOrDefault();
        Assert.NotNull(popup);
        Assert.Equal("open", popup!.GetAttribute("data-state"));
        Assert.True(popup.GetBoundingClientRect().Width > 0);
    }

    [Fact]
    public void Popup_zero_area_and_positive_anchors_outside_clip_remain_hidden()
    {
        // Per-axis clip predicate checks: zero-area inside/outside, empty clip, positive anchor flush off edge
        var clip = new Rect(0, 0, 200, 200);
        Assert.True(Popup.IsVisibleInClip(new Rect(24, 76, 0, 0), clip));
        Assert.True(Popup.IsVisibleInClip(new Rect(0, 0, 0, 20), clip));
        Assert.True(Popup.IsVisibleInClip(new Rect(200, 100, 0, 0), clip));
        Assert.False(Popup.IsVisibleInClip(new Rect(201, 100, 0, 0), clip));
        Assert.False(Popup.IsVisibleInClip(new Rect(50, -1, 0, 0), clip));
        Assert.False(Popup.IsVisibleInClip(new Rect(10, 10, 0, 0), new Rect(10, 10, 0, 0))); // empty clip
        Assert.False(Popup.IsVisibleInClip(new Rect(10, 200, 80, 30), clip)); // positive anchor scrolled flush past bottom
        Assert.False(Popup.IsVisibleInClip(new Rect(10, 10, -5, 10), clip));
        Assert.False(Popup.IsVisibleInClip(new Rect(float.NaN, 10, 0, 0), clip));

        // Zero-area anchor scrolled/positioned outside overflow:hidden container stays hidden
        var clippedAnchor = new Ref<Element>();
        var h = new UIHarness(() => new Div
        {
            Style = "width: 120px; height: 80px; overflow: hidden; position: relative;",
            Children =
            [
                new Div { Ref = clippedAnchor, Style = "position: absolute; left: 20px; top: 150px; width: 0; height: 0;" },
                new Popup
                {
                    Id = "clipped-popup",
                    Anchor = clippedAnchor,
                    IsOpen = true,
                    Content = new UIText("HIDDEN"),
                },
            ],
        });

        Assert.Empty(h.FindAll(e => e.Id == "clipped-popup" && e.IsVisible));
    }

    [Fact]
    public void Popup_anchors_to_AnchorRect_and_VirtualAnchor_without_element_ref()
    {
        var anchorRect = new State<Rect?>(new Rect(120, 80, 40, 20));
        var h = new UIHarness(() => new Div
        {
            Children =
            [
                new Popup
                {
                    Id = "rect-popup",
                    AnchorRect = anchorRect.Value,
                    IsOpen = true,
                    Side = AwAUI.Controls.Primitives.Side.Bottom,
                    SideOffset = 6,
                    Content = new Div { Style = "width: 80px; height: 28px;", Children = [new UIText("MENU")] },
                },
            ],
        });

        var popup = h.FindAll(e => e.Id == "rect-popup" && e.IsVisible).Single();
        var firstPos = popup.GetBoundingClientRect();
        Assert.True(firstPos.Top >= 100f);

        // Moving AnchorRect (including to a zero-area caret rect) repositions the popup
        anchorRect.Value = new Rect(260, 180, 0, 18);
        h.Frame();
        var movedPos = h.FindAll(e => e.Id == "rect-popup" && e.IsVisible).Single().GetBoundingClientRect();
        Assert.True(movedPos.Top > firstPos.Top + 50f);
        Assert.True(movedPos.Left > firstPos.Left + 50f);

        // VirtualAnchor callback takes precedence and works with 0x0 point
        var vh = new UIHarness(() => new Div
        {
            Children =
            [
                new Popup
                {
                    Id = "virtual-popup",
                    VirtualAnchor = () => new Rect(200, 140, 0, 0),
                    IsOpen = true,
                    Content = new Div { Style = "width: 60px; height: 24px;", Children = [new UIText("CARET")] },
                },
            ],
        });

        var vPopup = vh.FindAll(e => e.Id == "virtual-popup" && e.IsVisible).Single();
        Assert.Equal("open", vPopup.GetAttribute("data-state"));
        Assert.True(vPopup.GetBoundingClientRect().Top >= 140f);
    }
}
