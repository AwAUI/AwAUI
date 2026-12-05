using System.Text.Json;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

public unsafe class HarmonyOsDesktopAndEcosystemTests
{
    sealed class MenuAndTrayMockHostBridge : OhosHostBridge
    {
        public List<(int WindowId, string MenuJson)> MenuBarUpdates { get; } = new();
        public List<(int TrayId, string Tooltip, string? MenuJson)> ShowTrayCalls { get; } = new();
        public List<(int TrayId, string Tooltip, bool Visible, string? MenuJson)> UpdateTrayCalls { get; } = new();
        public List<int> HideTrayCalls { get; } = new();

        public override void SetWindowMenuBar(int windowId, string menuJson) =>
            MenuBarUpdates.Add((windowId, menuJson));

        public override void ShowTrayIcon(int trayId, string tooltip, string? menuJson) =>
            ShowTrayCalls.Add((trayId, tooltip, menuJson));

        public override void UpdateTrayIcon(int trayId, string tooltip, bool visible, string? menuJson) =>
            UpdateTrayCalls.Add((trayId, tooltip, visible, menuJson));

        public override void HideTrayIcon(int trayId) =>
            HideTrayCalls.Add(trayId);
    }

    [Fact]
    public void OhosNativeMenuBar_serializes_nested_tree_and_pushes_updates_on_notify_changed()
    {
        var bridge = new MenuAndTrayMockHostBridge();
        using var platform = new OhosPlatform(bridge, 2880, 1920, 2.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "PC Main" });

        var featureMenuBar = window.GetFeature<NativeMenuBar>();
        Assert.NotNull(featureMenuBar);
        Assert.Same(window.OhosMenuBar, featureMenuBar);
        var ohosMenuBar = Assert.IsType<OhosNativeMenuBar>(featureMenuBar);

        var fileSubmenu = new NativeMenu();
        var newItem = new NativeMenuItem("&New Project", null) { Gesture = "Control+N" };
        var sepItem = NativeMenuItem.Separator();
        var disabledItem = new NativeMenuItem("Export Legacy") { IsEnabled = false };
        var quitItem = new NativeMenuItem("Quit \"App\"") { Role = NativeMenuItemRole.Quit, Gesture = "Control+Q" };
        fileSubmenu.Items.Add(newItem);
        fileSubmenu.Items.Add(sepItem);
        fileSubmenu.Items.Add(disabledItem);
        fileSubmenu.Items.Add(quitItem);

        var viewSubmenu = new NativeMenu();
        var darkItem = new NativeMenuItem("Dark && High Contrast") { IsChecked = true, Gesture = "Control+D" };
        viewSubmenu.Items.Add(darkItem);

        var rootMenu = new NativeMenu();
        var fileRoot = new NativeMenuItem("&File") { Submenu = fileSubmenu };
        var viewRoot = new NativeMenuItem("&View") { Submenu = viewSubmenu };
        rootMenu.Items.Add(fileRoot);
        rootMenu.Items.Add(viewRoot);

        ohosMenuBar.Menu = rootMenu;

        Assert.Single(bridge.MenuBarUpdates);
        Assert.Equal(window.WindowId, bridge.MenuBarUpdates[0].WindowId);

        using (var doc = JsonDocument.Parse(bridge.MenuBarUpdates[0].MenuJson))
        {
            var topItems = doc.RootElement.GetProperty("items");
            Assert.Equal(2, topItems.GetArrayLength());

            var fileJson = topItems[0];
            Assert.Equal("File", fileJson.GetProperty("text").GetString());
            Assert.True(fileJson.GetProperty("enabled").GetBoolean());
            var fileChildren = fileJson.GetProperty("items");
            Assert.Equal(4, fileChildren.GetArrayLength());

            Assert.Equal("New Project", fileChildren[0].GetProperty("text").GetString());
            Assert.Equal("Control+N", fileChildren[0].GetProperty("shortcut").GetString());
            Assert.True(fileChildren[0].GetProperty("enabled").GetBoolean());

            Assert.True(fileChildren[1].GetProperty("separator").GetBoolean());

            Assert.Equal("Export Legacy", fileChildren[2].GetProperty("text").GetString());
            Assert.False(fileChildren[2].GetProperty("enabled").GetBoolean());

            Assert.Equal("Quit \"App\"", fileChildren[3].GetProperty("text").GetString());
            Assert.Equal("quit", fileChildren[3].GetProperty("role").GetString());

            var viewJson = topItems[1];
            Assert.Equal("View", viewJson.GetProperty("text").GetString());
            var darkJson = viewJson.GetProperty("items")[0];
            Assert.Equal("Dark & High Contrast", darkJson.GetProperty("text").GetString());
            Assert.True(darkJson.GetProperty("checked").GetBoolean());
        }

        // Modifying nested submenu and calling NotifyChanged() must re-push serialized JSON
        darkItem.IsChecked = false;
        viewSubmenu.NotifyChanged();
        Assert.Equal(2, bridge.MenuBarUpdates.Count);
        using (var doc = JsonDocument.Parse(bridge.MenuBarUpdates[1].MenuJson))
        {
            var darkJson = doc.RootElement.GetProperty("items")[1].GetProperty("items")[0];
            Assert.False(darkJson.GetProperty("checked").GetBoolean());
        }

        // Clearing Menu pushes empty items array and unsubscribes previous menus
        ohosMenuBar.Menu = null;
        Assert.Equal(3, bridge.MenuBarUpdates.Count);
        Assert.Equal("{\"items\":[]}", bridge.MenuBarUpdates[2].MenuJson);

        viewSubmenu.NotifyChanged();
        Assert.Equal(3, bridge.MenuBarUpdates.Count);
    }

    [Fact]
    public void OhosNativeMenuBar_dispatches_clicks_via_c_abi_and_ignores_disabled_or_missing_items()
    {
        var bridge = new MenuAndTrayMockHostBridge();
        using var platform = new OhosPlatform(bridge, 2880, 1920, 2.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "PC Main" });
        var menuBar = (OhosNativeMenuBar)window.GetFeature<NativeMenuBar>()!;

        int enabledClicks = 0;
        int disabledClicks = 0;
        int toggleClicks = 0;

        var sub = new NativeMenu();
        var enabledItem = new NativeMenuItem("Save", () => enabledClicks++) { Gesture = "Control+S" };
        var sep = NativeMenuItem.Separator();
        var disabledItem = new NativeMenuItem("Disabled", () => disabledClicks++) { IsEnabled = false };
        NativeMenuItem? toggleItem = null;
        toggleItem = new NativeMenuItem("Word Wrap", () =>
        {
            toggleClicks++;
            toggleItem!.IsChecked = !(toggleItem.IsChecked ?? false);
            sub.NotifyChanged();
        })
        { IsChecked = false };

        sub.Items.Add(enabledItem);
        sub.Items.Add(sep);
        sub.Items.Add(disabledItem);
        sub.Items.Add(toggleItem);

        var root = new NativeMenu();
        root.Items.Add(new NativeMenuItem("File") { Submenu = sub });
        menuBar.Menu = root;

        Assert.True(menuBar.TryGetItemId(enabledItem, out int enabledId));
        Assert.True(menuBar.TryGetItemId(disabledItem, out int disabledId));
        Assert.True(menuBar.TryGetItemId(toggleItem, out int toggleId));
        Assert.False(menuBar.TryGetItemId(sep, out _));

        OhosNativeHost.Attach(platform);
        try
        {
            delegate* unmanaged[Cdecl]<int, int, byte> fnMenuClick = &OhosMenuAndTrayExports.MenuItemClicked;

            // Enabled item dispatches click and returns 1
            Assert.Equal((byte)1, fnMenuClick(window.WindowId, enabledId));
            Assert.Equal(1, enabledClicks);

            // Disabled item is ignored and returns 0
            Assert.Equal((byte)0, fnMenuClick(window.WindowId, disabledId));
            Assert.Equal(0, disabledClicks);

            // Toggle item updates IsChecked and triggers JSON update
            Assert.Equal((byte)1, fnMenuClick(window.WindowId, toggleId));
            Assert.Equal(1, toggleClicks);
            Assert.True(toggleItem.IsChecked);
            Assert.Contains("\"checked\":true", menuBar.CurrentMenuJson);

            // Unknown item / unknown window returns 0
            Assert.Equal((byte)0, fnMenuClick(window.WindowId, 9999));
            Assert.Equal((byte)0, fnMenuClick(42, enabledId));

            // Closing window disposes menu bar and ignores subsequent callbacks
            window.Close();
            Assert.Equal((byte)0, fnMenuClick(window.WindowId, enabledId));
            Assert.Equal(1, enabledClicks);
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    [Fact]
    public void OhosNativeMenuBar_guards_against_cyclic_submenus()
    {
        var bridge = new MenuAndTrayMockHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var menuBar = window.OhosMenuBar;

        var cyclicMenu = new NativeMenu();
        cyclicMenu.Items.Add(new NativeMenuItem("Loop") { Submenu = cyclicMenu });

        menuBar.Menu = cyclicMenu;

        Assert.Single(bridge.MenuBarUpdates);
        using var doc = JsonDocument.Parse(bridge.MenuBarUpdates[0].MenuJson);
        var loopItem = doc.RootElement.GetProperty("items")[0];
        Assert.Equal("Loop", loopItem.GetProperty("text").GetString());
        Assert.Equal(0, loopItem.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public void OhosTrayIcon_lifecycle_and_c_abi_click_and_context_menu_dispatch()
    {
        var bridge = new MenuAndTrayMockHostBridge();
        using var platform = new OhosPlatform(bridge, 2880, 1920, 2.0);

        var provider = platform.GetService<TrayIconProvider>();
        Assert.NotNull(provider);
        Assert.Same(platform.TrayIconProvider, provider);

        var tray = Assert.IsType<OhosTrayIcon>(provider.Create());
        Assert.True(tray.TrayId > 0);
        Assert.True(tray.IsVisible);
        Assert.False(tray.IsDisposed);
        Assert.Single(bridge.ShowTrayCalls);
        Assert.Equal(tray.TrayId, bridge.ShowTrayCalls[0].TrayId);

        tray.ToolTip = "AwAUI Studio";
        Assert.Single(bridge.UpdateTrayCalls);
        Assert.Equal((tray.TrayId, "AwAUI Studio", true, (string?)null), bridge.UpdateTrayCalls[0]);

        int trayLeftClicks = 0;
        tray.Clicked += () => trayLeftClicks++;

        int showWindowClicks = 0;
        int disabledTrayItemClicks = 0;
        var trayMenu = new NativeMenu();
        var showItem = new NativeMenuItem("Show Main Window", () => showWindowClicks++);
        var disabledItem = new NativeMenuItem("Unavailable", () => disabledTrayItemClicks++) { IsEnabled = false };
        trayMenu.Items.Add(showItem);
        trayMenu.Items.Add(NativeMenuItem.Separator());
        trayMenu.Items.Add(disabledItem);
        tray.Menu = trayMenu;

        Assert.Equal(2, bridge.UpdateTrayCalls.Count);
        Assert.NotNull(bridge.UpdateTrayCalls[1].MenuJson);
        Assert.True(tray.TryGetMenuItemId(showItem, out int showItemId));
        Assert.True(tray.TryGetMenuItemId(disabledItem, out int disabledItemId));

        // Visibility toggle updates host bridge
        tray.IsVisible = false;
        Assert.Equal(3, bridge.UpdateTrayCalls.Count);
        Assert.False(bridge.UpdateTrayCalls[2].Visible);

        tray.IsVisible = true;
        Assert.Equal(4, bridge.UpdateTrayCalls.Count);
        Assert.True(bridge.UpdateTrayCalls[3].Visible);

        OhosNativeHost.Attach(platform);
        try
        {
            delegate* unmanaged[Cdecl]<int, byte> fnTrayClick = &OhosMenuAndTrayExports.TrayClicked;
            delegate* unmanaged[Cdecl]<int, int, byte> fnTrayMenuClick = &OhosMenuAndTrayExports.TrayMenuItemClicked;

            // Tray left-click
            Assert.Equal((byte)1, fnTrayClick(tray.TrayId));
            Assert.Equal(1, trayLeftClicks);
            Assert.Equal((byte)0, fnTrayClick(9999));

            // Tray context menu click
            Assert.Equal((byte)1, fnTrayMenuClick(tray.TrayId, showItemId));
            Assert.Equal(1, showWindowClicks);

            // Disabled tray context menu item is ignored
            Assert.Equal((byte)0, fnTrayMenuClick(tray.TrayId, disabledItemId));
            Assert.Equal(0, disabledTrayItemClicks);

            // Dispose removes tray icon and is idempotent
            tray.Dispose();
            tray.Dispose();
            Assert.True(tray.IsDisposed);
            Assert.False(tray.IsVisible);
            Assert.Single(bridge.HideTrayCalls);
            Assert.Equal(tray.TrayId, bridge.HideTrayCalls[0]);
            Assert.Null(platform.TrayIconProvider.FindTrayIcon(tray.TrayId));

            // Subsequent callbacks after dispose are ignored
            Assert.Equal((byte)0, fnTrayClick(tray.TrayId));
            Assert.Equal((byte)0, fnTrayMenuClick(tray.TrayId, showItemId));
            Assert.Equal(1, trayLeftClicks);
            Assert.Equal(1, showWindowClicks);
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    [Fact]
    public void OhosPlatform_dispose_hides_and_disposes_remaining_tray_icons()
    {
        var bridge = new MenuAndTrayMockHostBridge();
        var platform = new OhosPlatform(bridge);
        var tray1 = (OhosTrayIcon)platform.TrayIconProvider.Create();
        var tray2 = (OhosTrayIcon)platform.TrayIconProvider.Create();

        Assert.Equal(2, platform.TrayIconProvider.ActiveIcons.Count);

        platform.Dispose();

        Assert.True(tray1.IsDisposed);
        Assert.True(tray2.IsDisposed);
        Assert.Empty(platform.TrayIconProvider.ActiveIcons);
        Assert.Equal(2, bridge.HideTrayCalls.Count);
        Assert.Contains(tray1.TrayId, bridge.HideTrayCalls);
        Assert.Contains(tray2.TrayId, bridge.HideTrayCalls);
    }
}
