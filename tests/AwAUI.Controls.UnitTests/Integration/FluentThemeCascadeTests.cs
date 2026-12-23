using System;
using System.Linq;
using AwAUI.Css.Values;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using Xunit;

namespace AwAUI.Controls.UnitTests.Integration;

/// <summary>
/// Regression tests verifying that <see cref="FluentTheme"/>'s <c>aw-fluent-controls</c> layer wins over
/// lazily mounted controls' <c>aw-controls-defaults</c> stylesheets regardless of registration order.
/// </summary>
public class FluentThemeCascadeTests
{
    static UIHarness FluentHarness(Func<Node> render, FluentThemeVariant variant = FluentThemeVariant.Light) =>
        new(render, width: 960, height: 1000, beforeMount: root =>
        {
            ((RenderPipeline)root.Pipeline!).AddStyleSheet(FluentTheme.StyleSheet);
            root.RootElement.SetAttributeOverride("data-aw-fluent", "");
            FluentTheme.SetVariant(root, variant);
        });

    [Theory]
    [InlineData(FluentThemeVariant.Light, "rgb(0, 95, 184)", "rgb(0, 84, 159)", "rgb(255, 255, 255)")]
    [InlineData(FluentThemeVariant.Dark, "rgb(96, 205, 255)", "rgb(130, 216, 255)", "rgb(8, 39, 57)")]
    public void Selected_picker_and_calendar_items_use_fluent_accent_background_and_text(
        FluentThemeVariant variant, string expectedAccent, string expectedAccentHover, string expectedAccentText)
    {
        var selectedDate = new DateTime(2026, 11, 18);
        var h = FluentHarness(() => new StackPanel
        {
            Spacing = 12,
            Children =
            [
                new DatePicker { DefaultSelectedDate = selectedDate, MinYear = 2020, MaxYear = 2030 },
                new TimePicker { DefaultSelectedTime = new TimeSpan(9, 15, 0), MinuteIncrement = 5 },
                new Calendar { DisplayDate = new DateTime(2026, 11, 1), DefaultSelectedDate = selectedDate },
            ],
        }, variant);

        var selectedYear = h.FindAll(e =>
            e.GetAttribute("part") == "option" &&
            e.GetAttribute("data-column") == "year" &&
            e.GetAttribute("data-value") == "2026").Single();
        var selectedMinute = h.FindAll(e =>
            e.GetAttribute("part") == "option" &&
            e.GetAttribute("data-column") == "minute" &&
            e.GetAttribute("data-value") == "15").Single();
        var selectedDay = h.FindAll(e =>
            e.GetAttribute("part") == "day" &&
            e.GetAttribute("data-date") == "2026-11-18").Single();

        foreach (var item in new[] { selectedYear, selectedMinute, selectedDay })
        {
            Assert.Equal(expectedAccent, item.ComputedStyle!.BackgroundColor.ToString());
            Assert.Equal(expectedAccentText, item.ComputedStyle!.Color.ToString());
        }

        // Hovering a selected calendar day or picker option must keep a contrasting accent hover fill.
        h.PointerMove(selectedDay.GetBoundingClientRect().Center, PointerButtons.None);
        Assert.Equal(expectedAccentHover, selectedDay.ComputedStyle!.BackgroundColor.ToString());
        Assert.Equal(expectedAccentText, selectedDay.ComputedStyle!.Color.ToString());

        h.PointerMove(selectedYear.GetBoundingClientRect().Center, PointerButtons.None);
        Assert.Equal(expectedAccentHover, selectedYear.ComputedStyle!.BackgroundColor.ToString());
        Assert.Equal(expectedAccentText, selectedYear.ComputedStyle!.Color.ToString());
    }

    [Fact]
    public void Calendar_today_and_range_selection_use_fluent_styles()
    {
        var today = DateTime.Today;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var h = FluentHarness(() => new StackPanel
        {
            Spacing = 12,
            Children =
            [
                new Calendar { Id = "single-cal", DisplayDate = monthStart },
                new Calendar
                {
                    Id = "range-cal",
                    SelectionMode = CalendarSelectionMode.Range,
                    DisplayDate = new DateTime(2024, 2, 1),
                    DefaultRangeStart = new DateTime(2024, 2, 10),
                    DefaultRangeEnd = new DateTime(2024, 2, 12),
                },
            ],
        });

        var singleCal = h.ById("single-cal");
        var todayCell = h.FindAll(e =>
            singleCal.IsInclusiveAncestorOf(e) &&
            e.GetAttribute("part") == "day" &&
            e.GetAttribute("data-today") is not null).Single();
        Assert.Equal("rgb(0, 95, 184)", todayCell.ComputedStyle!.BorderTopColor.ToString());
        Assert.Equal(CssLineStyle.None, todayCell.ComputedStyle!.OutlineStyle);

        var rangeDay = h.FindAll(e =>
            e.GetAttribute("part") == "day" &&
            e.GetAttribute("data-date") == "2024-02-11").Single();
        Assert.Equal("rgb(27, 27, 27)", rangeDay.ComputedStyle!.Color.ToString());
        Assert.NotEqual("rgba(0, 0, 0, 0)", rangeDay.ComputedStyle!.BackgroundColor.ToString());
    }

    [Fact]
    public void Fluent_theme_overrides_control_defaults_even_when_added_after_mount()
    {
        var h = new UIHarness(() => new DatePicker
        {
            DefaultSelectedDate = new DateTime(2026, 11, 18),
            MinYear = 2020,
            MaxYear = 2030,
        });

        h.Pipeline.AddStyleSheet(FluentTheme.StyleSheet);
        h.Root.RootElement.SetAttributeOverride("data-aw-fluent", "");
        FluentTheme.SetVariant(h.Root, FluentThemeVariant.Light);
        h.Frame();

        var selectedYear = h.FindAll(e =>
            e.GetAttribute("part") == "option" &&
            e.GetAttribute("data-column") == "year" &&
            e.GetAttribute("data-value") == "2026").Single();

        Assert.Equal("rgb(0, 95, 184)", selectedYear.ComputedStyle!.BackgroundColor.ToString());
        Assert.Equal("rgb(255, 255, 255)", selectedYear.ComputedStyle!.Color.ToString());
    }

    [Fact]
    public void Fluent_theme_overrides_feedback_separator_and_preserves_split_button_chrome()
    {
        var h = FluentHarness(() => new StackPanel
        {
            Spacing = 12,
            Children =
            [
                new ProgressBar { Value = 50 },
                new ProgressRing { Value = 50 },
                new InfoBar { Severity = InfoBarSeverity.Success, Title = "Done", Message = "Saved." },
                new Separator(),
                new SplitButton
                {
                    Children = ["Build"],
                    Items = [new MenuItem { Header = "Rebuild" }],
                },
            ],
        });

        var progressIndicator = h.FindAll(e =>
            e.GetAttribute("part") == "indicator" &&
            e.Parent?.GetAttribute("part") == "track").Single();
        Assert.Equal("rgb(0, 95, 184)", progressIndicator.ComputedStyle!.BackgroundColor.ToString());

        var ringSvg = h.FindAll(e => e.GetAttribute("part") == "svg").Single();
        Assert.Equal("rgb(0, 95, 184)", ringSvg.ComputedStyle!.Color.ToString());

        var infoIcon = h.FindAll(e => e.GetAttribute("part") == "icon").Single();
        Assert.Equal("rgb(15, 123, 15)", infoIcon.ComputedStyle!.Color.ToString());

        var separator = h.FindAll(e => e.HasClass("aw-separator")).Single();
        Assert.Equal("rgb(209, 209, 209)", separator.ComputedStyle!.BackgroundColor.ToString());
        Assert.Equal(1f, separator.ComputedStyle!.Opacity);

        var splitPrimary = h.FindAll(e => e.HasClass("aw-split-button-primary")).Single();
        var splitToggle = h.FindAll(e => e.HasClass("aw-split-button-toggle")).Single();
        Assert.True(splitPrimary.ComputedStyle!.BorderTopRightRadius.IsZero);
        Assert.True(splitToggle.ComputedStyle!.BorderTopLeftRadius.IsZero);
        Assert.Equal(0f, splitToggle.ComputedStyle!.BorderLeftWidth);
    }

    [Fact]
    public void Fluent_theme_beats_tailwind_base_preflight_while_utilities_can_still_override_fluent()
    {
        const string tailwindLikeCss = """
            @layer theme, base, components, utilities;
            @layer base {
              button { background-color: transparent; border-radius: 0; }
            }
            @layer utilities {
              .custom-accent { background-color: rgb(220, 38, 38); }
            }
            """;

        var h = new UIHarness(() => new StackPanel
        {
            Children =
            [
                new Calendar { DisplayDate = new DateTime(2026, 11, 1), DefaultSelectedDate = new DateTime(2026, 11, 18) },
                new Button { Id = "util-btn", Class = "custom-accent", IsAccent = true, Children = ["Override"] },
            ],
        }, width: 960, height: 720, beforeMount: root =>
        {
            var pipeline = (RenderPipeline)root.Pipeline!;
            pipeline.AddStyleSheet(FluentTheme.StyleSheet);
            pipeline.AddStyleSheet(tailwindLikeCss, "tailwind-like.css");
            root.RootElement.SetAttributeOverride("data-aw-fluent", "");
            FluentTheme.SetVariant(root, FluentThemeVariant.Light);
        });

        var selectedDay = h.FindAll(e =>
            e.GetAttribute("part") == "day" &&
            e.GetAttribute("data-date") == "2026-11-18").Single();
        Assert.Equal("rgb(0, 95, 184)", selectedDay.ComputedStyle!.BackgroundColor.ToString());
        Assert.Equal("rgb(255, 255, 255)", selectedDay.ComputedStyle!.Color.ToString());

        var utilBtn = h.ById("util-btn");
        Assert.Equal("rgb(220, 38, 38)", utilBtn.ComputedStyle!.BackgroundColor.ToString());
    }

    [Fact]
    public void Fluent_theme_plain_items_repeater_omits_frame_and_item_chrome()
    {
        var items = new[] { "A", "B" };
        var h = FluentHarness(() => new StackPanel
        {
            Spacing = 12,
            Children =
            [
                new ItemsRepeater { Id = "framed", ItemsSource = items, ItemHeight = 32, Style = "height:80px" },
                new ItemsRepeater { Id = "plain-prop", Plain = true, ItemsSource = items, ItemHeight = 32, Style = "height:80px" },
                new ItemsRepeater { Id = "plain-class", Class = "aw-items-repeater--plain", ItemsSource = items, ItemHeight = 32, Style = "height:80px" },
            ],
        });

        var framed = h.ById("framed");
        var framedItem = h.FindAll(e => framed.IsInclusiveAncestorOf(e) && e.GetAttribute("part") == "item").First();
        Assert.Equal(1f, framed.ComputedStyle!.BorderTopWidth);
        Assert.Equal(1f, framedItem.ComputedStyle!.BorderBottomWidth);
        Assert.True(framedItem.ComputedStyle!.PaddingLeft.Resolve(0) > 0);

        foreach (var id in new[] { "plain-prop", "plain-class" })
        {
            var plain = h.ById(id);
            var plainItem = h.FindAll(e => plain.IsInclusiveAncestorOf(e) && e.GetAttribute("part") == "item").First();
            Assert.Equal(0f, plain.ComputedStyle!.BorderTopWidth);
            Assert.Equal("rgba(0, 0, 0, 0)", plain.ComputedStyle!.BackgroundColor.ToString());
            Assert.Equal(0f, plainItem.ComputedStyle!.BorderBottomWidth);
            Assert.Equal(0f, plainItem.ComputedStyle!.PaddingLeft.Resolve(0));
        }
    }
}
