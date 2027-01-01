using AwAUI.Controls.Primitives;
using AwAUI.UI;

namespace AwAUI.Controls.UnitTests.Integration;

/// <summary>Variable-height virtualization in <see cref="ItemsRepeater"/>, plus the fixed-height regression path.</summary>
public class ItemsRepeaterTests
{
    static List<Element> Rows(UIHarness h) =>
        h.FindAll(e => e.GetAttribute("part") == "item")
            .OrderBy(e => int.Parse(e.GetAttribute("aria-posinset")!))
            .ToList();

    static int RowHeight(int index) => 10 + index % 4 * 10;

    [Fact]
    public void Horizontal_mode_virtualizes_on_the_x_axis_and_scrolls_to_the_end()
    {
        var items = Enumerable.Range(0, 1_000).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            Orientation = Orientation.Horizontal,
            ItemWidth = 20,
            EstimatedItemWidth = 20,
            Overscan = 0,
            ColumnGap = 2,
            ItemTemplate = _ => new Div { Style = "height:20px" },
        }, height: 600);

        var extent = h.FindAll(e => e.GetAttribute("part") == "extent").Single();
        Assert.Equal(1_000 * 20 + 999 * 2, extent.GetBoundingClientRect().Width, 1);
        var rows = Rows(h);
        Assert.InRange(rows.Count, 1, 30);
        Assert.Equal(0, rows[0].GetBoundingClientRect().Left - extent.GetBoundingClientRect().Left, 1);
        Assert.Equal(rows[0].GetBoundingClientRect().Height, extent.GetBoundingClientRect().Height, 1);

        var viewport = extent.Parent!;
        viewport.ScrollController!.JumpTo(new Point(viewport.ScrollController.MaxOffset.X, 0));
        h.Frame();
        Assert.NotNull(Rows(h).SingleOrDefault(r => r.GetAttribute("aria-posinset") == "1000"));
        Assert.True(viewport.ScrollController.Offset.X > 19_000, $"offset {viewport.ScrollController.Offset.X}");
    }

    [Fact]
    public void Horizontal_variable_width_items_are_measured_by_their_content_width()
    {
        var items = Enumerable.Range(0, 20).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            Orientation = Orientation.Horizontal,
            ItemWidth = null,
            EstimatedItemWidth = 10,
            Overscan = 0,
            ItemTemplate = _ => new Div { Style = "width:20px;height:20px" },
        }, height: 600);

        var rows = Rows(h);
        Assert.True(rows.Count >= 10, $"realized {rows.Count}");
        Assert.All(rows, r => Assert.Equal(20, r.GetBoundingClientRect().Width, 1));
        var extent = h.FindAll(e => e.GetAttribute("part") == "extent").Single();
        Assert.Equal(400, extent.GetBoundingClientRect().Width, 1);
    }

    [Fact]
    public void Variable_height_rows_are_measured_and_stacked_by_their_content()
    {
        var items = Enumerable.Range(0, 20).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = null,
            EstimatedItemHeight = 10,
            Overscan = 0,
            ItemTemplate = value => new Div { Style = "height:" + RowHeight((int)value!) + "px" },
        }, height: 600);

        var rows = Rows(h);
        Assert.True(rows.Count >= 4, $"realized {rows.Count} rows");

        // 行高来自内容测量，后一行紧接前一行
        for (int i = 0; i < rows.Count; i++)
        {
            int index = int.Parse(rows[i].GetAttribute("aria-posinset")!) - 1;
            Assert.Equal(RowHeight(index), rows[i].GetBoundingClientRect().Height, 3);
            if (i > 0)
                Assert.Equal(rows[i - 1].GetBoundingClientRect().Bottom, rows[i].GetBoundingClientRect().Top, 3);
        }

        // 总尺寸反映测量结果（初始估计 10 像素/行会被实测值替换）
        var extent = h.FindAll(e => e.GetAttribute("part") == "extent").Single();
        Assert.True(extent.GetBoundingClientRect().Height > rows.Count * 10,
            $"extent {extent.GetBoundingClientRect().Height} should exceed the estimate-only minimum");
    }

    [Fact]
    public void Variable_height_repeater_reaches_the_end_with_measured_positions()
    {
        var items = Enumerable.Range(0, 200).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = null,
            EstimatedItemHeight = 20,
            Overscan = 1,
            ItemTemplate = value => new Div { Style = "height:" + RowHeight((int)value!) + "px" },
        }, height: 600);

        var list = h.FindAll(e => e.Role == Role.List).Single();
        var center = list.GetBoundingClientRect().Center;
        // 内容尺寸随测量增长，滚动多次直到末尾
        for (int i = 0; i < 40; i++) h.Wheel(center, -2_000);

        var rows = Rows(h);
        Assert.True(rows.Any(r => r.GetAttribute("aria-posinset") == "200"),
            $"realized: {string.Join(",", rows.Select(r => r.GetAttribute("aria-posinset")))} extent={h.FindAll(e => e.GetAttribute("part") == "extent").Single().GetBoundingClientRect().Height}");
        foreach (var row in rows)
        {
            int index = int.Parse(row.GetAttribute("aria-posinset")!) - 1;
            Assert.Equal(RowHeight(index), row.GetBoundingClientRect().Height, 3);
        }
    }

    [Fact]
    public void Dragging_the_scrollbar_thumb_over_unmeasured_rows_keeps_it_under_the_pointer()
    {
        var items = Enumerable.Range(0, 200).ToList();
        var controller = new ScrollController();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = null,
            EstimatedItemHeight = 20,
            Overscan = 1,
            ScrollController = controller,
            Style = "width:300px; height:400px",
            ItemTemplate = value => new Div { Style = "height:" + (60 + (int)value! % 5 * 60) + "px" },
        }, height: 600);
        // 停在已测量的末尾
        for (int i = 0; i < 20; i++)
        {
            controller.JumpTo(0, controller.MaxOffset.Y);
            h.Frame();
        }

        var box = h.FindAll(e => e.Role == Role.List).Single().GetBoundingClientRect();
        var grab = new Point(box.Right - 4, box.Bottom - 5);
        double startMax = controller.MaxOffset.Y;
        h.PointerDown(grab);
        Assert.True(controller.IsScrolling);
        for (int moved = 4; moved <= 320; moved += 4)
        {
            h.PointerMove(new Point(grab.X, grab.Y - moved));
            h.Frame();
            double max = controller.MaxOffset.Y;
            double free = 400 - Math.Max(20, 400.0 * 400 / (max + 400));
            Assert.True(Math.Abs(controller.OffsetY / max - (1 - moved / free)) < 0.01,
                $"moved {moved}: thumb at {controller.OffsetY / max:0.000}, pointer at {1 - moved / free:0.000}");
        }

        h.PointerUp(new Point(grab.X, grab.Y - 320));
        Assert.True(controller.MaxOffset.Y > startMax * 1.5, "rows should have been measured during the drag");
    }

    [Fact]
    public void Per_item_estimates_keep_the_extent_stable_while_rows_are_measured()
    {
        var items = Enumerable.Range(0, 200).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = null,
            EstimatedItemHeight = 20,
            EstimateItemSize = value => (int)value! == 0 ? double.NaN : RowHeight((int)value!),
            Overscan = 1,
            ItemTemplate = value => new Div { Style = "height:" + RowHeight((int)value!) + "px" },
        }, height: 600);

        float Extent() => h.FindAll(e => e.GetAttribute("part") == "extent").Single().GetBoundingClientRect().Height;
        // 第 0 项给出无效估计：退回统一估计值，测量后修正
        int expected = items.Sum(RowHeight);
        Assert.Equal(expected, Extent(), 1);
        var center = h.FindAll(e => e.Role == Role.List).Single().GetBoundingClientRect().Center;
        for (int i = 0; i < 10; i++)
        {
            h.Wheel(center, -400);
            Assert.Equal(expected, Extent(), 1);
        }
    }

    [Fact]
    public void Per_item_estimates_survive_a_shrinking_source_and_an_estimate_change()
    {
        var source = new State<List<int>>(Enumerable.Range(0, 100).ToList());
        var fallback = new State<int>(20);
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = source.Value,
            ItemHeight = null,
            EstimatedItemHeight = fallback.Value,
            EstimateItemSize = value => RowHeight((int)value!),
            ItemTemplate = value => new Div { Style = "height:" + RowHeight((int)value!) + "px" },
        }, height: 600);

        source.Value = Enumerable.Range(0, 5).ToList();
        fallback.Value = 30;
        h.Frame();
        Assert.Equal(5, Rows(h).Count);
        Assert.Equal(source.Value.Sum(RowHeight), h.FindAll(e => e.GetAttribute("part") == "extent").Single().GetBoundingClientRect().Height, 1);
    }

    [Fact]
    public void Fixed_height_rows_keep_their_configured_height()
    {
        var items = Enumerable.Range(0, 50).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = 30,
            Overscan = 0,
            ItemTemplate = _ => new Div { Style = "height:100px" },
        }, height: 600);

        var rows = Rows(h);
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Equal(30, row.GetBoundingClientRect().Height, 3));
    }

    [Fact]
    public void Lanes_lay_realized_items_out_in_a_virtualized_grid()
    {
        var items = Enumerable.Range(0, 1_000).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = 20,
            Lanes = 4,
            Overscan = 0,
            ItemTemplate = _ => new Div(),
        }, height: 600);

        var rows = Rows(h);
        Assert.InRange(rows.Count, 40, 52); // 240px viewport / 20px rows = 12 rows × 4 lanes
        var first = rows.Single(r => r.GetAttribute("aria-posinset") == "1");
        var second = rows.Single(r => r.GetAttribute("aria-posinset") == "2");
        var nextRow = rows.Single(r => r.GetAttribute("aria-posinset") == "5");

        var box = first.GetBoundingClientRect();
        Assert.Equal(200, box.Width, 1);
        Assert.Equal(box.Top, second.GetBoundingClientRect().Top, 1);
        Assert.Equal(box.Left, nextRow.GetBoundingClientRect().Left, 1);
        Assert.Equal(box.Top + 20, nextRow.GetBoundingClientRect().Top, 1);
        Assert.Equal(box.Left + 200, second.GetBoundingClientRect().Left, 1);

        var extent = h.FindAll(e => e.GetAttribute("part") == "extent").Single();
        Assert.Equal(5_000, extent.GetBoundingClientRect().Height, 1);
    }

    [Fact]
    public void Grid_row_and_column_gaps_are_applied()
    {
        var items = Enumerable.Range(0, 20).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = 20,
            Lanes = 4,
            RowGap = 6,
            ColumnGap = 8,
            Overscan = 0,
            ItemTemplate = _ => new Div(),
        }, height: 600);

        var rows = Rows(h);
        var first = rows.Single(r => r.GetAttribute("aria-posinset") == "1");
        var second = rows.Single(r => r.GetAttribute("aria-posinset") == "2");
        var nextRow = rows.Single(r => r.GetAttribute("aria-posinset") == "5");
        var box = first.GetBoundingClientRect();

        Assert.Equal(194, box.Width, 1); // (800 − 3 × 8) / 4
        Assert.Equal(box.Left + 202, second.GetBoundingClientRect().Left, 1); // column width + gap
        Assert.Equal(box.Top + 26, nextRow.GetBoundingClientRect().Top, 1);   // row height + gap

        var extent = h.FindAll(e => e.GetAttribute("part") == "extent").Single();
        Assert.Equal(5 * 20 + 4 * 6, extent.GetBoundingClientRect().Height, 1);
    }

    [Fact]
    public void Variable_height_grid_rows_take_the_tallest_item_in_each_row()
    {
        var items = Enumerable.Range(0, 3).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = null,
            EstimatedItemHeight = 10,
            Lanes = 3,
            Overscan = 0,
            ItemTemplate = value => new Div { Style = "height:" + (10 + (int)value! * 10) + "px" },
        }, height: 600);

        var rows = Rows(h);
        Assert.Equal(3, rows.Count);
        var top = rows[0].GetBoundingClientRect().Top;
        Assert.All(rows, row => Assert.Equal(top, row.GetBoundingClientRect().Top, 1));
        Assert.Equal(10, rows[0].GetBoundingClientRect().Height, 3);
        Assert.Equal(30, rows[2].GetBoundingClientRect().Height, 3);

        var extent = h.FindAll(e => e.GetAttribute("part") == "extent").Single();
        Assert.Equal(30, extent.GetBoundingClientRect().Height, 1);
    }

    [Fact]
    public void Scrolling_realizes_later_grid_rows()
    {
        var items = Enumerable.Range(0, 1_000).ToList();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = 20,
            Lanes = 3,
            Overscan = 1,
            ItemTemplate = _ => new Div(),
        }, height: 600);

        var list = h.FindAll(e => e.Role == Role.List).Single();
        h.Wheel(list.GetBoundingClientRect().Center, -2_000);

        var rows = Rows(h);
        Assert.Contains(rows, r => int.Parse(r.GetAttribute("aria-posinset")!) > 150);
        Assert.All(rows, row => Assert.InRange(row.GetBoundingClientRect().Width, 266, 267));
    }

    [Fact]
    public void Changing_lanes_recomputes_the_grid()
    {
        var items = Enumerable.Range(0, 40).ToList();
        var lanes = new State<int>(2);
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = 20,
            Lanes = lanes.Value,
            Overscan = 0,
            ItemTemplate = _ => new Div(),
        }, height: 600);

        Assert.Equal(400, Rows(h)[0].GetBoundingClientRect().Width, 1);
        Assert.Equal(400, h.FindAll(e => e.GetAttribute("part") == "extent").Single().GetBoundingClientRect().Height, 1);

        lanes.Value = 4;
        h.Frame();

        Assert.Equal(200, Rows(h)[0].GetBoundingClientRect().Width, 1);
        Assert.Equal(200, h.FindAll(e => e.GetAttribute("part") == "extent").Single().GetBoundingClientRect().Height, 1);
    }

    [Theory]
    [InlineData(10, 150, false, null)]
    [InlineData(8, 150, false, null)]
    [InlineData(6, 150, false, null)]
    [InlineData(4, 150, false, null)]
    [InlineData(10, 70, false, null)]
    [InlineData(10, 150, true, null)]
    [InlineData(10, 150, false, "height: 640px")]
    public void Issue146_lanes_grid_in_flex_column_page_fills_viewport_and_scrolls(int lanes, int count, bool withFluentTheme, string? inlineStyle)
    {
        const string css = """
            .sb-shell { display: flex; flex-direction: column; height: 100%; }
            .sb-header { height: 82px; flex-shrink: 0; }
            .sb-page { display: flex; flex-direction: column; flex: 1; min-height: 0; overflow: auto; }
            .sb-page .sb-chapter-grid { flex: 1; min-height: 240px; border: 0; border-radius: 0; padding: 0; background-color: transparent; }
            .sb-page .sb-chapter-grid [part="item"] { display: flex; align-items: stretch; padding-inline: 0; border-bottom: 0; background-color: transparent; }
            .sb-chapter { height: 100%; width: 100%; }
            """;
        var items = Enumerable.Range(1, count).ToList();
        var h = new UIHarness(() => new Div
        {
            Class = "sb-shell",
            Children =
            [
                new Div { Class = "sb-header" },
                new Div
                {
                    Class = "sb-page",
                    Children =
                    [
                        new ItemsRepeater
                        {
                            Class = "sb-chapter-grid",
                            Style = inlineStyle,
                            ItemsSource = items,
                            ItemTemplate = item => new Div { Class = "sb-chapter", Children = [item!.ToString()!] },
                            ItemKey = item => (int)item!,
                            Lanes = lanes,
                            RowGap = 8,
                            ColumnGap = 8,
                            ItemHeight = 44,
                        },
                    ],
                },
            ],
        }, css: css, width: 800, height: 600, beforeMount: withFluentTheme
            ? (Action<UIRoot>)(root =>
            {
                ((RenderPipeline)root.Pipeline!).AddStyleSheet(AwAUI.Themes.Fluent.FluentTheme.StyleSheet);
                root.RootElement.SetAttributeOverride("data-aw-fluent", "");
            })
            : null);

        // Simulate resizing window to 1120x760 after initial mount (like xdotool windowsize)
        h.Pipeline.SetViewport(new Size(1120, 760), 1f);
        h.Frame();

        int expectedRows = (count + lanes - 1) / lanes;
        double expectedExtent = expectedRows * 44 + (expectedRows - 1) * 8;
        var list = h.FindAll(e => e.Role == Role.List).Single();
        var extent = h.FindAll(e => e.GetAttribute("part") == "extent").Single();
        var rows = Rows(h);

        Assert.Equal(expectedExtent, extent.GetBoundingClientRect().Height, 1);
        Assert.True(list.GetBoundingClientRect().Height >= 600,
            $"lanes={lanes} count={count} listHeight={list.GetBoundingClientRect().Height}");

        int expectedMinItems = Math.Min(count, 13 * lanes);
        Assert.True(rows.Count >= expectedMinItems,
            $"lanes={lanes} count={count} rows={rows.Count} expected>={expectedMinItems} vp={list.ScrollController!.ViewportSize.Height}");

        if (expectedExtent > list.GetBoundingClientRect().Height + 1)
        {
            Assert.True(list.ScrollController!.MaxOffset.Y > 0,
                $"lanes={lanes} count={count} maxOffset={list.ScrollController!.MaxOffset.Y}");
            h.Wheel(list.GetBoundingClientRect().Center, -120);
            Assert.True(list.ScrollController!.Offset.Y > 0,
                $"lanes={lanes} count={count} offset={list.ScrollController!.Offset.Y}");
        }
    }

    [Fact]
    public void Public_scroll_to_index_and_jump_to_index_work_before_and_after_mount()
    {
        var items = Enumerable.Range(0, 200).ToList();
        var controller = new ScrollController();
        var listRef = new Ref<Element>();

        // Before first paint: pre-seed offset synchronously using JumpToIndex
        var repeater = new ItemsRepeater
        {
            Ref = listRef,
            ItemsSource = items,
            ItemHeight = 30,
            Overscan = 1,
            ScrollController = controller,
            Style = "height:150px",
            ItemTemplate = v => new Div { Children = [$"Item {v}"] },
        };
        Assert.Equal(50 * 30, repeater.GetOffsetForIndex(50, ScrollAlignment.Start), 1);
        repeater.JumpToIndex(50, ScrollAlignment.Start);

        var h = new UIHarness(() => repeater, height: 600);
        var mounted = Assert.IsType<ItemsRepeater>(listRef.Current!.Owner);
        Assert.Equal(50 * 30, controller.OffsetY, 1);
        Assert.Contains(Rows(h), r => r.GetAttribute("aria-posinset") == "51");

        // After mount: ScrollToIndex (instant) and JumpToIndex navigate to arbitrary items
        var task = mounted.ScrollToIndex(120, ScrollAlignment.Start, ScrollAnimation.Instant);
        Assert.True(task.IsCompletedSuccessfully);
        h.Frame();
        Assert.Equal(120 * 30, controller.OffsetY, 1);
        Assert.Contains(Rows(h), r => r.GetAttribute("aria-posinset") == "121");

        mounted.JumpToIndex(10, ScrollAlignment.Start);
        h.Frame();
        Assert.Equal(10 * 30, controller.OffsetY, 1);
        Assert.Contains(Rows(h), r => r.GetAttribute("aria-posinset") == "11");
    }

    [Fact]
    public void Growing_the_visible_partially_scrolled_row_below_the_viewport_does_not_jump()
    {
        var items = Enumerable.Range(0, 20).ToList();
        var expanded = new State<bool>(false);
        var controller = new ScrollController();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = null,
            EstimatedItemHeight = 100,
            Overscan = 1,
            ScrollController = controller,
            Style = "width:600px;height:400px",
            ItemTemplate = value => (int)value! == 0
                ? new Host
                {
                    Render = () => new Div
                    {
                        Id = "expanding-content",
                        Style = $"height:{(expanded.Value ? 1600 : 1000)}px",
                    },
                }
                : new Div { Style = "height:100px" },
        }, height: 600);

        controller.JumpTo(0, 700);
        h.Frame();
        Assert.Equal(700, controller.OffsetY, 1);

        expanded.Value = true;
        h.Frame();
        Assert.Equal(700, controller.OffsetY, 1);

        // 收起时同样保持滚动位置稳定
        expanded.Value = false;
        h.Frame();
        Assert.Equal(700, controller.OffsetY, 1);
    }

    [Fact]
    public void Interactive_expansion_inside_partially_visible_tall_row_keeps_clicked_control_in_view()
    {
        var items = Enumerable.Range(0, 20).ToList();
        var expanded = new State<bool>(false);
        var controller = new ScrollController();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = null,
            EstimatedItemHeight = 100,
            Overscan = 1,
            ScrollController = controller,
            Style = "width:600px;height:400px",
            ItemTemplate = value => (int)value! == 0
                ? new Host
                {
                    Render = () => new Div
                    {
                        Children =
                        [
                            new Div { Style = "height:800px" },
                            new Button
                            {
                                Id = "toggle-code",
                                Style = "height:40px",
                                OnClick = _ => expanded.Value = !expanded.Value,
                                Children = [expanded.Value ? "Show less" : "Show all"],
                            },
                            new Div { Style = $"height:{(expanded.Value ? 760 : 160)}px" },
                        ],
                    },
                }
                : new Div { Style = "height:100px" },
        }, height: 600);

        controller.JumpTo(0, 700);
        h.Frame();

        var button = h.ById("toggle-code");
        var beforeTop = button.GetBoundingClientRect().Top;
        h.Click(button);
        h.Frame();

        Assert.True(expanded.Value);
        Assert.Equal(700, controller.OffsetY, 1);
        Assert.Equal(beforeTop, h.ById("toggle-code").GetBoundingClientRect().Top, 1);
    }

    [Fact]
    public void Resizing_row_wholly_above_viewport_still_anchors_scroll()
    {
        var items = Enumerable.Range(0, 20).ToList();
        var tall = new State<bool>(false);
        var controller = new ScrollController();
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = items,
            ItemHeight = null,
            EstimatedItemHeight = 100,
            Overscan = 2,
            ScrollController = controller,
            Style = "width:600px;height:400px",
            ItemTemplate = value => (int)value! == 0
                ? new Host
                {
                    Render = () => new Div { Style = $"height:{(tall.Value ? 250 : 100)}px" },
                }
                : new Div { Id = $"row-{(int)value!}", Style = "height:100px" },
        }, height: 600);

        controller.JumpTo(0, 200);
        h.Frame();
        Assert.Equal(200, controller.OffsetY, 1);
        var row2Before = h.ById("row-2").GetBoundingClientRect().Top;

        tall.Value = true;
        h.Frame();

        Assert.Equal(350, controller.OffsetY, 1);
        Assert.Equal(row2Before, h.ById("row-2").GetBoundingClientRect().Top, 1);
    }

    [Theory]
    [InlineData(true, 2, true)]
    [InlineData(true, 0, false)]
    [InlineData(false, 2, false)]
    public void Fixed_recycling_keeps_one_outgoing_slot_only_until_the_next_row_enters(
        bool recycle, int overscan, bool keepSlot)
    {
        var scroll = new ScrollController { ScrollAnchoring = false };
        var h = new UIHarness(() => new ItemsRepeater
        {
            ItemsSource = Enumerable.Range(0, 100).ToArray(),
            ScrollController = scroll, ItemHeight = 20, Overscan = overscan, RecycleItems = recycle,
            Style = "height:100px;width:300px", ItemTemplate = i => new AwAUI.UI.Text($"row-{i}"),
        });
        scroll.JumpTo(0, 119);
        h.Frame();
        var before = Rows(h);
        Assert.Equal(6 + 2 * overscan, before.Count);
        scroll.JumpTo(0, 120);
        h.Frame();
        var aligned = Rows(h);
        Assert.Equal(keepSlot ? before.Count : before.Count - 1, aligned.Count);
        if (keepSlot) Assert.Same(before[0], aligned[0]);
        scroll.JumpTo(0, 121);
        h.Frame();
        var after = Rows(h);
        Assert.Equal(before.Count, after.Count);
        if (keepSlot) Assert.Same(before[0], after[^1]);
        for (int i = 0; i < after.Count; i++)
        {
            int index = 6 - overscan + i;
            Assert.Equal((index + 1).ToString(), after[i].GetAttribute("aria-posinset"));
            Assert.Equal($"row-{index}", after[i].TextContent);
        }
        scroll.JumpTo(0, 119);
        h.Frame();
        Assert.Equal("row-5", Rows(h)[overscan].TextContent);
        scroll.JumpTo(0, 1800);
        h.Frame();
        Assert.Equal("row-90", Rows(h)[overscan].TextContent);
    }
}
