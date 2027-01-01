using System;
using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 方向键 / D-pad 空间焦点导航、容器焦点记忆、优先级策略（组件 / 文本编辑 / 滚动回退）与系统 Back 键路由测试（#361）。
/// </summary>
public class DirectionalFocusNavigationTests
{
    static PlatformIntegrationSupport.FakePlatformSettings TvSettings() => new()
    {
        DeviceFormFactor = DeviceFormFactor.Tv,
        PrimaryPointer = PointerCapability.None,
        AnyPointer = PointerCapability.None,
    };

    static void PressKey(PlatformIntegrationSupport.TestWindow window, PhysicalKey key, KeyModifiers mods = KeyModifiers.None)
    {
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, key, mods, isRepeat: false, nativeCode: 0, TimeSpan.Zero, null));
        window.SendKey(new RawKeyEvent(RawKeyEventType.Up, key, mods, isRepeat: false, nativeCode: 0, TimeSpan.Zero, null));
    }

    [Fact]
    public void Tv_grid_navigates_in_all_four_directions_and_establishes_initial_focus()
    {
        const string css = """
            #b1 { position: absolute; left: 10px; top: 10px; width: 80px; height: 40px; }
            #b2 { position: absolute; left: 110px; top: 10px; width: 80px; height: 40px; }
            #b3 { position: absolute; left: 10px; top: 70px; width: 80px; height: 40px; }
            #b4 { position: absolute; left: 110px; top: 70px; width: 80px; height: 40px; }
            """;
        var root = new Div
        {
            Children =
            [
                new Button { Id = "b1", Children = [new Text("1")] },
                new Button { Id = "b2", Children = [new Text("2")] },
                new Button { Id = "b3", Children = [new Text("3")] },
                new Button { Id = "b4", Children = [new Text("4")] },
            ],
        };
        using var host = PlatformIntegrationSupport.CreateHost(root, css, TvSettings(), size: new Size(400, 300));
        var win = (PlatformIntegrationSupport.TestWindow)host.Window;

        Assert.Null(host.Root.FocusManager.FocusedElement);

        // 无焦点时按任意方向键先建立初始焦点（最靠左上角的可见可聚焦元素）
        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("b1", host.Root.FocusManager.FocusedElement?.Id);
        Assert.True(host.Root.FocusManager.FocusedElement!.States.HasFlag(PseudoStates.FocusVisible));

        PressKey(win, PhysicalKey.ArrowRight);
        Assert.Equal("b2", host.Root.FocusManager.FocusedElement?.Id);

        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("b4", host.Root.FocusManager.FocusedElement?.Id);

        PressKey(win, PhysicalKey.ArrowLeft);
        Assert.Equal("b3", host.Root.FocusManager.FocusedElement?.Id);

        PressKey(win, PhysicalKey.ArrowUp);
        Assert.Equal("b1", host.Root.FocusManager.FocusedElement?.Id);
    }

    [Fact]
    public void Scoring_prefers_aligned_beam_handles_wide_headers_and_ignores_horizontal_baseline_jitter()
    {
        // 同列光束内元素（下方 60px）应优于虽垂直更近但水平远离 400px 的对角项
        var from = new Rect(0, 0, 100, 40);
        var farDiagonal = new Rect(500, 50, 100, 40);
        var alignedBelow = new Rect(0, 100, 100, 40);
        Assert.True(FocusManager.TryScoreDirectionalCandidate(from, farDiagonal, FocusDirection.Down, out double diagScore));
        Assert.True(FocusManager.TryScoreDirectionalCandidate(from, alignedBelow, FocusDirection.Down, out double alignedScore));
        Assert.True(alignedScore < diagScore);

        // 宽标题栏下方的紧邻左侧项不应被更远行的居中项跳过
        var wideHeader = new Rect(0, 0, 800, 40);
        var row1Left = new Rect(0, 50, 100, 40);
        var row2Mid = new Rect(350, 120, 100, 40);
        Assert.True(FocusManager.TryScoreDirectionalCandidate(wideHeader, row1Left, FocusDirection.Down, out double row1Score));
        Assert.True(FocusManager.TryScoreDirectionalCandidate(wideHeader, row2Mid, FocusDirection.Down, out double row2Score));
        Assert.True(row1Score < row2Score);

        // 同行相邻元素存在 2px 垂直偏移时，按 Down 不应误判为向下候选
        var leftItem = new Rect(0, 0, 100, 40);
        var slightlyLowerNeighbor = new Rect(110, 2, 100, 40);
        Assert.False(FocusManager.TryScoreDirectionalCandidate(leftItem, slightlyLowerNeighbor, FocusDirection.Down, out _));
        Assert.True(FocusManager.TryScoreDirectionalCandidate(leftItem, slightlyLowerNeighbor, FocusDirection.Right, out _));
    }

    [Fact]
    public void Focus_group_remembers_last_focused_descendant_when_reentering_from_outside()
    {
        const string css = """
            #sidebar { position: absolute; left: 10px; top: 10px; width: 120px; height: 220px; }
            #nav1 { position: absolute; left: 0; top: 0; width: 100px; height: 40px; }
            #nav2 { position: absolute; left: 0; top: 60px; width: 100px; height: 40px; }
            #nav3 { position: absolute; left: 0; top: 120px; width: 100px; height: 40px; }
            #content { position: absolute; left: 160px; top: 10px; width: 200px; height: 220px; }
            #card1 { position: absolute; left: 0; top: 0; width: 140px; height: 40px; }
            #card2 { position: absolute; left: 0; top: 60px; width: 140px; height: 40px; }
            """;
        var root = new Div
        {
            Children =
            [
                new Div
                {
                    Id = "sidebar",
                    Attributes = new AttributeMap { ["data-aw-focus-group"] = "nav" },
                    Children =
                    [
                        new Button { Id = "nav1", Children = [new Text("Home")] },
                        new Button { Id = "nav2", Children = [new Text("Movies")] },
                        new Button { Id = "nav3", Children = [new Text("Settings")] },
                    ],
                },
                new Div
                {
                    Id = "content",
                    Children =
                    [
                        new Button { Id = "card1", Children = [new Text("Card 1")] },
                        new Button { Id = "card2", Children = [new Text("Card 2")] },
                    ],
                },
            ],
        };
        using var host = PlatformIntegrationSupport.CreateHost(root, css, TvSettings(), size: new Size(400, 300));
        var win = (PlatformIntegrationSupport.TestWindow)host.Window;

        var nav3 = host.Root.RootElement.ById("nav3");
        Assert.True(host.Root.FocusManager.Focus(nav3, FocusOrigin.Keyboard));
        Assert.Equal("nav3", host.Root.FocusManager.FocusedElement?.Id);

        // 从 nav3 向右进入内容区，再到 card1（与 nav1 同行），再向左回到 sidebar：应恢复到 nav3 而非 nav1
        PressKey(win, PhysicalKey.ArrowRight);
        Assert.Equal("card2", host.Root.FocusManager.FocusedElement?.Id);

        PressKey(win, PhysicalKey.ArrowUp);
        Assert.Equal("card1", host.Root.FocusManager.FocusedElement?.Id);

        PressKey(win, PhysicalKey.ArrowLeft);
        Assert.Equal("nav3", host.Root.FocusManager.FocusedElement?.Id);
    }

    [Fact]
    public void Arrow_precedence_respects_widget_preventDefault_single_line_input_and_caret_boundaries()
    {
        const string css = """
            #top { position: absolute; left: 10px; top: 10px; width: 160px; height: 32px; }
            #field { position: absolute; left: 10px; top: 60px; width: 160px; height: 32px; }
            #side { position: absolute; left: 190px; top: 60px; width: 80px; height: 32px; }
            #submit { position: absolute; left: 10px; top: 110px; width: 160px; height: 32px; }
            """;
        bool blockRightOnTop = true;
        var root = new Div
        {
            Children =
            [
                new Button
                {
                    Id = "top",
                    OnKeyDown = e => { if (blockRightOnTop && e.PhysicalKey == PhysicalKey.ArrowDown) e.PreventDefault(); },
                    Children = [new Text("Top")],
                },
                new Input { Id = "field", Value = "ab" },
                new Button { Id = "side", Children = [new Text("Go")] },
                new Button { Id = "submit", Children = [new Text("Submit")] },
            ],
        };
        using var host = PlatformIntegrationSupport.CreateHost(root, css, TvSettings(), size: new Size(320, 200));
        var win = (PlatformIntegrationSupport.TestWindow)host.Window;

        var top = host.Root.RootElement.ById("top");
        var field = Assert.IsType<InputElement>(host.Root.RootElement.ById("field"));

        // 1. 组件自定义 OnKeyDown + PreventDefault 优先于空间导航
        Assert.True(host.Root.FocusManager.Focus(top, FocusOrigin.Keyboard));
        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("top", host.Root.FocusManager.FocusedElement?.Id);

        blockRightOnTop = false;
        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("field", host.Root.FocusManager.FocusedElement?.Id);

        // 2. 单行输入框：光标在文本内部时左右键移动光标；抵文本末尾时放行并移到右侧按钮
        field.SetSelectionRange(1, 1);
        PressKey(win, PhysicalKey.ArrowRight);
        Assert.Equal("field", host.Root.FocusManager.FocusedElement?.Id);
        Assert.Equal(2, field.SelectionStart);

        PressKey(win, PhysicalKey.ArrowRight);
        Assert.Equal("side", host.Root.FocusManager.FocusedElement?.Id);

        // 3. 回到输入框后，单行输入框不吞掉 ArrowDown/ArrowUp，直接切到上下表单项
        Assert.True(host.Root.FocusManager.Focus(field, FocusOrigin.Keyboard));
        field.SetSelectionRange(1, 1);
        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("submit", host.Root.FocusManager.FocusedElement?.Id);

        PressKey(win, PhysicalKey.ArrowUp);
        Assert.Equal("field", host.Root.FocusManager.FocusedElement?.Id);

        PressKey(win, PhysicalKey.ArrowUp);
        Assert.Equal("top", host.Root.FocusManager.FocusedElement?.Id);
    }

    [Fact]
    public void Scroll_container_steps_to_offscreen_items_before_escaping_and_falls_back_to_scrolling_when_no_target()
    {
        const string css = """
            #scroller { position: absolute; left: 10px; top: 10px; width: 200px; height: 90px; overflow-y: auto; }
            .item { display: block; width: 180px; height: 40px; margin-bottom: 10px; }
            #footer { position: absolute; left: 10px; top: 120px; width: 200px; height: 32px; }
            """;
        var scroll = new ScrollController();
        var root = new Div
        {
            Children =
            [
                new Div
                {
                    Id = "scroller",
                    ScrollController = scroll,
                    Children =
                    [
                        new Button { Id = "i1", Class = "item", Children = [new Text("1")] },
                        new Button { Id = "i2", Class = "item", Children = [new Text("2")] },
                        new Button { Id = "i3", Class = "item", Children = [new Text("3")] },
                        new Button { Id = "i4", Class = "item", Children = [new Text("4")] },
                    ],
                },
                new Button { Id = "footer", Children = [new Text("Footer")] },
            ],
        };
        using var host = PlatformIntegrationSupport.CreateHost(root, css, TvSettings(), size: new Size(300, 200));
        var win = (PlatformIntegrationSupport.TestWindow)host.Window;

        Assert.True(host.Root.FocusManager.Focus(host.Root.RootElement.ById("i1"), FocusOrigin.Keyboard));
        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("i2", host.Root.FocusManager.FocusedElement?.Id);

        // i3 在滚动容器视口下方，按 Down 应优先步进到容器内的 i3 而非跳出到 footer，并在下一帧滚入视口
        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("i3", host.Root.FocusManager.FocusedElement?.Id);
        host.RunFrame();
        Assert.True(scroll.OffsetY > 0, "Expected RevealFocused to scroll offscreen focused item into view.");

        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("i4", host.Root.FocusManager.FocusedElement?.Id);
        host.RunFrame();

        // 到达滚动容器最后一项后，再按 Down 才顺畅离开容器到达 footer
        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("footer", host.Root.FocusManager.FocusedElement?.Id);
    }

    [Fact]
    public void Desktop_auto_mode_preserves_arrow_scrolling_while_enabled_and_disabled_modes_override()
    {
        const string css = """
            #b1 { position: absolute; left: 10px; top: 10px; width: 80px; height: 40px; }
            #b2 { position: absolute; left: 10px; top: 70px; width: 80px; height: 40px; }
            """;
        var root = new Div
        {
            Children =
            [
                new Button { Id = "b1", Children = [new Text("1")] },
                new Button { Id = "b2", Children = [new Text("2")] },
            ],
        };
        var desktopSettings = new PlatformIntegrationSupport.FakePlatformSettings
        {
            DeviceFormFactor = DeviceFormFactor.Desktop,
            PrimaryPointer = PointerCapability.Fine,
            AnyPointer = PointerCapability.Fine,
        };
        using var host = PlatformIntegrationSupport.CreateHost(root, css, desktopSettings, size: new Size(300, 200));
        var win = (PlatformIntegrationSupport.TestWindow)host.Window;

        Assert.False(host.Root.FocusManager.IsDirectionalNavigationEnabled);
        Assert.True(host.Root.FocusManager.Focus(host.Root.RootElement.ById("b1"), FocusOrigin.Keyboard));

        // 桌面 Auto 模式下方向键不移动焦点
        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("b1", host.Root.FocusManager.FocusedElement?.Id);

        // 显式开启 Enabled 后，桌面也支持方向焦点导航
        host.Root.FocusManager.DirectionalNavigationMode = DirectionalFocusNavigationMode.Enabled;
        Assert.True(host.Root.FocusManager.IsDirectionalNavigationEnabled);
        PressKey(win, PhysicalKey.ArrowDown);
        Assert.Equal("b2", host.Root.FocusManager.FocusedElement?.Id);

        // 即使切到 TV，显式 Disabled 仍保持关闭
        desktopSettings.DeviceFormFactor = DeviceFormFactor.Tv;
        desktopSettings.PrimaryPointer = PointerCapability.None;
        desktopSettings.RaiseChanged();
        host.Root.FocusManager.DirectionalNavigationMode = DirectionalFocusNavigationMode.Disabled;
        Assert.False(host.Root.FocusManager.IsDirectionalNavigationEnabled);
        PressKey(win, PhysicalKey.ArrowUp);
        Assert.Equal("b2", host.Root.FocusManager.FocusedElement?.Id);
    }

    [Fact]
    public void Enter_activates_focusable_clickable_card_and_back_routes_escape_before_closing()
    {
        const string css = """
            #card { position: absolute; left: 10px; top: 10px; width: 120px; height: 60px; }
            """;
        int clicks = 0;
        bool consumeEscape = true;
        var root = new Div
        {
            Children =
            [
                new Div
                {
                    Id = "card",
                    TabIndex = 0,
                    OnClick = _ => clicks++,
                    OnKeyDown = e => { if (consumeEscape && e.Key == "Escape") e.PreventDefault(); },
                    Children = [new Text("TV Card")],
                },
            ],
        };
        using var host = PlatformIntegrationSupport.CreateHost(root, css, TvSettings(), size: new Size(300, 200));
        var win = (PlatformIntegrationSupport.TestWindow)host.Window;

        Assert.True(host.Root.FocusManager.Focus(host.Root.RootElement.ById("card"), FocusOrigin.Keyboard));
        PressKey(win, PhysicalKey.Enter);
        Assert.Equal(1, clicks);

        // IWindowLifecycleEvents.OnBackPressed 派发 Escape；被组件消费时返回 true，未消费时返回 false
        var lifecycle = (IWindowLifecycleEvents)host;
        Assert.True(lifecycle.OnBackPressed());

        consumeEscape = false;
        Assert.False(lifecycle.OnBackPressed());
    }

    [Fact]
    public void RestrictDirectionalFocus_keeps_dpad_navigation_inside_trapped_scope()
    {
        const string css = """
            #bg { position: absolute; left: 10px; top: 10px; width: 80px; height: 40px; }
            #modal { position: absolute; left: 10px; top: 80px; width: 220px; height: 100px; }
            #m1 { position: absolute; left: 10px; top: 10px; width: 80px; height: 40px; }
            #m2 { position: absolute; left: 110px; top: 10px; width: 80px; height: 40px; }
            """;
        var root = new Div
        {
            Children =
            [
                new Button { Id = "bg", Children = [new Text("Background")] },
                new Div
                {
                    Id = "modal",
                    Children =
                    [
                        new Button { Id = "m1", Children = [new Text("OK")] },
                        new Button { Id = "m2", Children = [new Text("Cancel")] },
                    ],
                },
            ],
        };
        using var host = PlatformIntegrationSupport.CreateHost(root, css, TvSettings(), size: new Size(300, 220));
        var win = (PlatformIntegrationSupport.TestWindow)host.Window;
        var modal = host.Root.RootElement.ById("modal");

        using (host.Root.FocusManager.RestrictDirectionalFocus(modal))
        {
            Assert.True(host.Root.FocusManager.Focus(host.Root.RootElement.ById("m1"), FocusOrigin.Keyboard));
            // 向上不应跳出模态作用域到达 bg
            PressKey(win, PhysicalKey.ArrowUp);
            Assert.Equal("m1", host.Root.FocusManager.FocusedElement?.Id);

            // 作用域内部左右移动正常
            PressKey(win, PhysicalKey.ArrowRight);
            Assert.Equal("m2", host.Root.FocusManager.FocusedElement?.Id);
        }

        // 释放限制后可以回到背景按钮
        PressKey(win, PhysicalKey.ArrowUp);
        Assert.Equal("bg", host.Root.FocusManager.FocusedElement?.Id);
    }
}
