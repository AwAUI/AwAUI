using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Headless;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// 无窗口平台对第十五批平台契约的参考实现（design/04「拖放、原生菜单、托盘、平台设置、所有者窗口」）：
/// 偏好 / 设置可脚本化并带 Changed，拖放目标可模拟，菜单可按路径调用，托盘图标可记录，
/// <see cref="WindowOptions.Owner"/> / <see cref="WindowOptions.IsModal"/> / <see cref="WindowStartupLocation.CenterOwner"/>
/// 参与窗口几何。
/// </summary>
public class HeadlessDesktopPreferencesTests
{
    [Fact]
    public void AppearancePreference_raises_only_when_the_value_changes()
    {
        var preference = new HeadlessAppearancePreference();
        var seen = new List<bool>();
        preference.PrefersDarkChanged += value => seen.Add(value);

        preference.PrefersDark = false; // 初始就是 false：不触发
        preference.PrefersDark = true;
        preference.PrefersDark = true;
        preference.PrefersDark = false;

        Assert.False(preference.PrefersDark);
        Assert.Equal(new[] { true, false }, seen);
    }

    [Fact]
    public void ReducedMotionPreference_raises_only_when_the_value_changes()
    {
        var preference = new HeadlessReducedMotionPreference();
        var seen = new List<bool>();
        preference.PrefersReducedMotionChanged += value => seen.Add(value);

        preference.PrefersReducedMotion = true;
        preference.PrefersReducedMotion = true;
        preference.PrefersReducedMotion = false;

        Assert.False(preference.PrefersReducedMotion);
        Assert.Equal(new[] { true, false }, seen);
    }

    [Fact]
    public void PlatformSettings_have_base_defaults()
    {
        var settings = new HeadlessPlatformSettings();

        Assert.Null(settings.AccentColor);
        Assert.False(settings.HighContrast);
        Assert.Equal(TimeSpan.FromMilliseconds(500), settings.DoubleClickTime);
        Assert.Equal(4.0, settings.DoubleClickDistance);
        Assert.Equal(16.0, settings.TouchDoubleClickDistance);
        Assert.Equal(PointerCapability.Fine, settings.PrimaryPointerCapability);
        Assert.Equal(PointerCapability.Fine, settings.AnyPointerCapability);
    }

    [Fact]
    public void PlatformSettings_setters_raise_changed_and_are_visible_through_the_base_class()
    {
        var settings = new HeadlessPlatformSettings();
        int changed = 0;
        settings.Changed += () => changed++;

        var accent = Color.FromRgb(10, 20, 30);
        settings.SetAccentColor(accent);
        settings.SetHighContrast(true);
        settings.SetDoubleClickTime(TimeSpan.FromMilliseconds(400));
        settings.SetDoubleClickDistance(8);
        settings.SetTouchDoubleClickDistance(24);
        settings.SetPointerCapabilities(PointerCapability.Coarse, PointerCapability.Coarse);

        PlatformSettings baseView = settings;
        Assert.Equal(accent, baseView.AccentColor);
        Assert.True(baseView.HighContrast);
        Assert.Equal(TimeSpan.FromMilliseconds(400), baseView.DoubleClickTime);
        Assert.Equal(8.0, baseView.DoubleClickDistance);
        Assert.Equal(24.0, baseView.TouchDoubleClickDistance);
        Assert.Equal(PointerCapability.Coarse, baseView.PrimaryPointerCapability);
        Assert.Equal(PointerCapability.Coarse, baseView.AnyPointerCapability);
        Assert.Equal(6, changed);

        // 相同值不再触发
        settings.SetHighContrast(true);
        Assert.Equal(6, changed);

        settings.RaiseChanged();
        Assert.Equal(7, changed);
    }

    [Fact]
    public void Platform_registers_preferences_settings_menus_and_tray_as_services()
    {
        var platform = new HeadlessPlatform();

        Assert.Same(platform.HeadlessSettings, platform.GetService<PlatformSettings>());
        Assert.Same(platform.AppearancePreference, platform.GetService<IAppearancePreference>());
        Assert.Same(platform.ReducedMotionPreference, platform.GetService<IReducedMotionPreference>());
        Assert.Same(platform.AppMenuBar, platform.GetService<NativeMenuBar>());
        Assert.Same(platform.TrayIcons, platform.GetService<TrayIconProvider>());
        Assert.Null(platform.GetService<StorageFolder>());
    }

    [Fact]
    public void Window_exposes_platform_preferences_and_its_own_menu_bar_and_drag_source()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions());

        Assert.Same(platform.AppearancePreference, window.GetFeature<IAppearancePreference>());
        Assert.Same(platform.ReducedMotionPreference, window.GetFeature<IReducedMotionPreference>());
        Assert.Same(window.MenuBar, window.GetFeature<NativeMenuBar>());
        Assert.Same(window.DragSource, window.GetFeature<DragSource>());
        Assert.Same(window, window.GetFeature<IWindowChrome>());
        Assert.Null(window.GetFeature<IRecordingProbe>());
    }

    interface IRecordingProbe
    {
    }
}

/// <summary>拖放目标 / 拖动源的脚本化行为。</summary>
public class HeadlessDesktopDragDropTests
{
    sealed class DragTarget : IWindowEvents, IWindowDragDropEvents
    {
        public readonly List<string> Calls = new();
        public readonly List<RawDragEvent> Events = new();
        public DragDropEffects Result { get; set; } = DragDropEffects.Copy;

        public void OnFrame(TimeSpan timestamp) { }
        public void OnResized(Size clientSize, double scale) { }
        public void OnPointer(in RawPointerEvent e) { }
        public void OnKey(in RawKeyEvent e) { }
        public void OnTextInput(string text) { }
        public void OnFocusChanged(bool focused) { }
        public bool OnCloseRequested() => true;
        public void OnClosed() { }

        public DragDropEffects OnDragEnter(RawDragEvent e)
        {
            Calls.Add("enter");
            Events.Add(e);
            return Result;
        }

        public DragDropEffects OnDragOver(RawDragEvent e)
        {
            Calls.Add("over");
            Events.Add(e);
            return Result;
        }

        public void OnDragLeave() => Calls.Add("leave");

        public DragDropEffects OnDrop(RawDragEvent e)
        {
            Calls.Add("drop");
            Events.Add(e);
            return Result;
        }
    }

    [Fact]
    public void Drag_events_forward_to_the_target_and_return_its_effect()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions());
        var target = new DragTarget { Result = DragDropEffects.Move };
        window.Events = target;

        var data = new DataTransfer { Text = "hello" };
        var position = new Point(12, 34);

        Assert.Equal(DragDropEffects.Move, window.SendDragEnter(data, position, DragDropEffects.Copy | DragDropEffects.Move));
        Assert.Equal(DragDropEffects.Move, window.SendDragOver(data, position, DragDropEffects.Copy | DragDropEffects.Move));
        window.SendDragLeave();
        Assert.Equal(DragDropEffects.Move, window.SendDrop(data, position, DragDropEffects.Move, KeyModifiers.Control));

        Assert.Equal(new[] { "enter", "over", "leave", "drop" }, target.Calls);
        Assert.Equal(3, target.Events.Count);
        Assert.Same(data, target.Events[0].Data);
        Assert.Equal(position, target.Events[0].Position);
        Assert.Equal(DragDropEffects.Copy | DragDropEffects.Move, target.Events[0].AllowedEffects);
        Assert.Equal(KeyModifiers.Control, target.Events[2].Modifiers);
    }

    [Fact]
    public void Without_a_drag_drop_target_every_operation_returns_none_and_does_nothing()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions());
        var data = new DataTransfer { Text = "x" };

        Assert.Equal(DragDropEffects.None, window.SendDragEnter(data, new Point(1, 2)));
        Assert.Equal(DragDropEffects.None, window.SendDragOver(data, new Point(1, 2)));
        Assert.Equal(DragDropEffects.None, window.SendDrop(data, new Point(1, 2)));
        window.SendDragLeave();
    }

    [Fact]
    public async Task DragSource_records_starts_and_intersects_the_result_with_allowed_effects()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions());
        var source = window.DragSource;
        Assert.Same(source, window.GetFeature<DragSource>());

        source.Result = DragDropEffects.Move;
        var data = new DataTransfer { Text = "drag me" };
        var effect = await source.StartDragAsync(data, DragDropEffects.Copy | DragDropEffects.Move);
        Assert.Equal(DragDropEffects.Move, effect);
        Assert.Equal(1, source.StartCount);
        Assert.Same(data, source.Starts[0].Data);
        Assert.Equal(DragDropEffects.Copy | DragDropEffects.Move, source.Starts[0].AllowedEffects);

        // 结果不在允许集合内：退化为 None
        source.Result = DragDropEffects.Link;
        Assert.Equal(DragDropEffects.None, await source.StartDragAsync(new DataTransfer(), DragDropEffects.Copy));
    }

    [Fact]
    public async Task DragSource_handler_can_reject_or_choose_dynamically()
    {
        var source = new HeadlessDragSource
        {
            Handler = (data, allowed) => data.Text == "yes" ? DragDropEffects.Copy : DragDropEffects.None,
        };

        Assert.Equal(DragDropEffects.Copy, await source.StartDragAsync(new DataTransfer { Text = "yes" }, DragDropEffects.Copy));
        Assert.Equal(DragDropEffects.None, await source.StartDragAsync(new DataTransfer { Text = "no" }, DragDropEffects.Copy));
        Assert.Equal(2, source.StartCount);
    }
}

/// <summary>原生菜单栏与托盘图标的脚本化行为。</summary>
public class HeadlessDesktopMenuTests
{
    static NativeMenu BuildMenu()
    {
        var menu = new NativeMenu();
        var file = new NativeMenu { };
        var open = new NativeMenuItem("&Open");
        var save = new NativeMenuItem("Save");
        save.IsEnabled = false;
        file.Items.Add(open);
        file.Items.Add(NativeMenuItem.Separator());
        file.Items.Add(save);
        file.Items.Add(new NativeMenuItem("Recent") { Submenu = new NativeMenu() });
        menu.Items.Add(new NativeMenuItem("&File") { Submenu = file });
        menu.Items.Add(new NativeMenuItem("Help"));
        return menu;
    }

    [Fact]
    public void MenuBar_stores_the_menu_and_invokes_items_by_path()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions());
        var menuBar = window.MenuBar;

        int opened = 0;
        var menu = new NativeMenu();
        var file = new NativeMenu();
        var open = new NativeMenuItem("Open", () => opened++);
        file.Items.Add(open);
        file.Items.Add(new NativeMenuItem("Save") { IsEnabled = false });
        menu.Items.Add(new NativeMenuItem("File") { Submenu = file });
        menu.Items.Add(new NativeMenuItem("Quit", () => opened += 10));

        menuBar.Menu = menu;
        Assert.Same(menu, menuBar.Menu);
        Assert.Equal(1, menuBar.MenuSetCount);

        Assert.True(menuBar.InvokeItem("File/Open"));
        Assert.Equal(1, opened);
        Assert.Equal(new[] { "File/Open" }, menuBar.InvokedPaths);

        Assert.False(menuBar.InvokeItem("File/Save")); // 禁用项
        Assert.False(menuBar.InvokeItem("File/Missing"));
        Assert.False(menuBar.InvokeItem(""));
        Assert.False(menuBar.InvokeItem("File/Open/Extra")); // Open 没有子菜单

        Assert.True(menuBar.InvokeItem("Quit"));
        Assert.Equal(11, opened);

        menuBar.ClearInvocations();
        Assert.Empty(menuBar.InvokedPaths);
    }

    [Fact]
    public void Menu_paths_ignore_mnemonics_and_separators()
    {
        var menuBar = new HeadlessMenuBar { Menu = BuildMenu() };

        NativeMenuItem? open = menuBar.FindItem("File/Open");
        Assert.NotNull(open);
        Assert.Equal("&Open", open!.Text);
        Assert.NotNull(menuBar.FindItem("File"));
        Assert.NotNull(menuBar.FindItem("File/Recent"));
        Assert.Null(menuBar.FindItem("Open")); // 只在子菜单里
    }

    [Fact]
    public void App_level_menu_bar_is_a_platform_service()
    {
        var platform = new HeadlessPlatform();
        var menuBar = platform.GetService<NativeMenuBar>();
        Assert.Same(platform.AppMenuBar, menuBar);
        Assert.NotNull(menuBar);

        int count = 0;
        var menu = new NativeMenu();
        menu.Items.Add(new NativeMenuItem("About", () => count++));
        menuBar!.Menu = menu;

        Assert.True(platform.AppMenuBar.InvokeItem("About"));
        Assert.Equal(1, count);
    }

    [Fact]
    public void Tray_icon_provider_records_icons_and_supports_click_and_dispose()
    {
        var platform = new HeadlessPlatform();
        var provider = platform.GetService<TrayIconProvider>();
        Assert.Same(platform.TrayIcons, provider);
        Assert.NotNull(provider);

        var icon = (HeadlessTrayIcon)provider!.Create();
        Assert.Equal(1, platform.TrayIcons.CreateCount);
        Assert.Same(icon, Assert.Single(platform.TrayIcons.Icons));

        int clicks = 0;
        icon.Clicked += () => clicks++;
        icon.ToolTip = "AwAUI";
        icon.IsVisible = false;
        icon.Menu = new NativeMenu();

        icon.RaiseClick();
        Assert.Equal(1, clicks);
        Assert.Equal(1, icon.ClickCount);
        Assert.Equal("AwAUI", icon.ToolTip);
        Assert.False(icon.IsVisible);
        Assert.NotNull(icon.Menu);

        icon.Dispose();
        Assert.True(icon.IsDisposed);
        icon.RaiseClick();
        Assert.Equal(1, clicks); // 已释放的图标不再响应
    }
}

/// <summary>所有者窗口、模态与 CenterOwner 的几何。</summary>
public class HeadlessDesktopWindowGeometryTests
{
    [Fact]
    public void CenterOwner_centres_over_the_owner_window()
    {
        var platform = new HeadlessPlatform();
        var owner = (HeadlessWindow)platform.CreateWindow(new WindowOptions
        {
            Position = new Point(100, 50),
            Size = new Size(400, 300),
            StartupLocation = WindowStartupLocation.Manual,
        });

        var child = (HeadlessWindow)platform.CreateWindow(new WindowOptions
        {
            Size = new Size(200, 100),
            StartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            IsModal = true,
            TransparentBackground = true,
        });

        Assert.Equal(200f, child.Position.X); // 100 + (400 - 200) / 2
        Assert.Equal(150f, child.Position.Y); // 50 + (300 - 100) / 2
        Assert.Same(owner, child.Owner);
        Assert.True(child.IsModal);
        Assert.True(child.IsModalActive);
        Assert.True(child.TransparentBackground);
        Assert.Same(owner, child.Options.Owner);
    }

    [Fact]
    public void CenterOwner_without_an_owner_falls_back_to_the_primary_screen_center()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions
        {
            Size = new Size(200, 100),
            StartupLocation = WindowStartupLocation.CenterOwner,
        });

        Assert.Equal((1920 - 200) / 2f, window.Position.X);
        Assert.Equal((1080 - 100) / 2f, window.Position.Y);
        Assert.Null(window.Owner);
        Assert.False(window.IsModal);
        Assert.False(window.IsModalActive);
    }

    [Fact]
    public void Modal_without_an_owner_is_recorded_but_not_active()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { IsModal = true });

        Assert.True(window.IsModal);
        Assert.False(window.IsModalActive);
    }

    [Fact]
    public void Manual_position_is_used_as_given()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions
        {
            Position = new Point(-20, 30),
            StartupLocation = WindowStartupLocation.Manual,
        });

        Assert.Equal(-20f, window.Position.X);
        Assert.Equal(30f, window.Position.Y);
    }
}
