using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

/// <summary>X11 全局快捷键（XGrabKey）的修饰键 / keysym / evdev 映射与抓取表（design/59，D95）。</summary>
public class X11HotKeyLogicTests
{
    [Fact]
    public void Modifiers_map_to_x_masks()
    {
        Assert.Equal(0u, X11HotKeyLogic.MapModifiers(KeyModifiers.None));
        Assert.Equal(X11HotKeyLogic.ShiftMask, X11HotKeyLogic.MapModifiers(KeyModifiers.Shift));
        Assert.Equal(X11HotKeyLogic.ControlMask | X11HotKeyLogic.Mod1Mask,
            X11HotKeyLogic.MapModifiers(KeyModifiers.Control | KeyModifiers.Alt));
        Assert.Equal(X11HotKeyLogic.Mod4Mask, X11HotKeyLogic.MapModifiers(KeyModifiers.Meta));
        Assert.Equal(X11HotKeyLogic.Mod5Mask, X11HotKeyLogic.MapModifiers(KeyModifiers.AltGraph));
        // 与 X.h 的数值一致
        Assert.Equal(1u | 4u | 8u | 64u, X11HotKeyLogic.MapModifiers(KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta));
    }

    [Fact]
    public void Lock_variants_cover_capslock_and_numlock()
    {
        Assert.Equal(new uint[] { 0, 2, 16, 18 }, X11HotKeyLogic.LockVariants);
        // 事件 state 中的 CapsLock / NumLock / 鼠标按钮位不参与匹配
        uint state = X11HotKeyLogic.ControlMask | X11HotKeyLogic.LockMask | X11HotKeyLogic.Mod2Mask | (1u << 8);
        Assert.Equal(X11HotKeyLogic.ControlMask, X11HotKeyLogic.NormalizeState(state));
    }

    [Theory]
    [InlineData(PhysicalKey.KeyA, 0x61UL)]
    [InlineData(PhysicalKey.KeyZ, 0x7AUL)]
    [InlineData(PhysicalKey.Digit0, 0x30UL)]
    [InlineData(PhysicalKey.Digit9, 0x39UL)]
    [InlineData(PhysicalKey.F1, 0xFFBEUL)]
    [InlineData(PhysicalKey.F12, 0xFFC9UL)]
    [InlineData(PhysicalKey.F13, 0xFFCAUL)]
    [InlineData(PhysicalKey.F24, 0xFFD5UL)]
    [InlineData(PhysicalKey.Space, 0x20UL)]
    [InlineData(PhysicalKey.Enter, 0xFF0DUL)]
    [InlineData(PhysicalKey.Escape, 0xFF1BUL)]
    [InlineData(PhysicalKey.ArrowUp, 0xFF52UL)]
    [InlineData(PhysicalKey.PageDown, 0xFF56UL)]
    [InlineData(PhysicalKey.Delete, 0xFFFFUL)]
    [InlineData(PhysicalKey.PrintScreen, 0xFF61UL)]
    [InlineData(PhysicalKey.Backquote, 0x60UL)]
    [InlineData(PhysicalKey.Slash, 0x2FUL)]
    [InlineData(PhysicalKey.Numpad5, 0xFFB5UL)]
    [InlineData(PhysicalKey.NumpadEnter, 0xFF8DUL)]
    [InlineData(PhysicalKey.MetaLeft, 0xFFEBUL)]
    public void Physical_keys_map_to_us_layout_keysyms(PhysicalKey key, ulong keysym)
    {
        Assert.True(X11HotKeyLogic.TryMapKeysym(key, out ulong actual));
        Assert.Equal(keysym, actual);
    }

    [Fact]
    public void Keys_without_stable_keysym_fall_back_to_evdev_keycodes()
    {
        Assert.False(X11HotKeyLogic.TryMapKeysym(PhysicalKey.Unknown, out _));
        Assert.False(X11HotKeyLogic.TryMapKeysym(PhysicalKey.IntlBackslash, out _));
        // evdev：KEY_102ND = 86 → keycode 94；KEY_A = 30 → 38；KEY_F13 = 183 → 191
        Assert.True(X11HotKeyLogic.TryGetEvdevKeycode(PhysicalKey.IntlBackslash, out uint iso));
        Assert.Equal(94u, iso);
        Assert.True(X11HotKeyLogic.TryGetEvdevKeycode(PhysicalKey.KeyA, out uint a));
        Assert.Equal(38u, a);
        Assert.True(X11HotKeyLogic.TryGetEvdevKeycode(PhysicalKey.F13, out uint f13));
        Assert.Equal(191u, f13);
        Assert.False(X11HotKeyLogic.TryGetEvdevKeycode(PhysicalKey.Unknown, out _));
        // 反查与正向表一致
        Assert.Equal(PhysicalKey.KeyA, X11KeyCodes.Get(a));
    }

    [Fact]
    public void Every_physical_key_except_unknown_resolves_somehow()
    {
        for (var key = PhysicalKey.KeyA; key <= PhysicalKeys.Last; key++)
        {
            bool ok = X11HotKeyLogic.TryMapKeysym(key, out _) || X11HotKeyLogic.TryGetEvdevKeycode(key, out _);
            Assert.True(ok, key.ToString());
        }
    }

    [Fact]
    public void Table_rejects_duplicates_and_ignores_lock_bits()
    {
        var table = new X11HotKeyTable<string>();
        Assert.True(table.TryAdd(38, X11HotKeyLogic.ControlMask, "ctrl+a"));
        Assert.False(table.TryAdd(38, X11HotKeyLogic.ControlMask | X11HotKeyLogic.LockMask, "dup"));
        Assert.True(table.TryAdd(38, X11HotKeyLogic.ControlMask | X11HotKeyLogic.ShiftMask, "ctrl+shift+a"));
        Assert.Equal(2, table.Count);
        Assert.True(table.Contains(38, X11HotKeyLogic.ControlMask | X11HotKeyLogic.Mod2Mask));

        Assert.True(table.Remove(38, X11HotKeyLogic.ControlMask));
        Assert.False(table.Contains(38, X11HotKeyLogic.ControlMask));
        Assert.Equal(1, table.Count);
    }

    [Fact]
    public void Key_press_matches_once_until_release()
    {
        var table = new X11HotKeyTable<string>();
        table.TryAdd(38, X11HotKeyLogic.ControlMask | X11HotKeyLogic.Mod1Mask, "hit");

        // NumLock 打开时同样命中
        uint state = X11HotKeyLogic.ControlMask | X11HotKeyLogic.Mod1Mask | X11HotKeyLogic.Mod2Mask;
        Assert.Equal("hit", table.OnKeyPress(38, state));
        // 按住不放的自动重复：不再触发
        Assert.Null(table.OnKeyPress(38, state));
        Assert.True(table.OnKeyRelease(38));
        Assert.Equal("hit", table.OnKeyPress(38, X11HotKeyLogic.ControlMask | X11HotKeyLogic.Mod1Mask | X11HotKeyLogic.LockMask));
        Assert.True(table.OnKeyRelease(38));

        // 修饰键不同或未登记的键不匹配
        Assert.Null(table.OnKeyPress(38, X11HotKeyLogic.ControlMask));
        Assert.Null(table.OnKeyPress(39, state));
        Assert.False(table.OnKeyRelease(39));
    }
}

/// <summary>XRandR 多显示器布局（design/59 §4.2）：镜像合并、逐显示器工作区、主显示器选择与缩放。</summary>
public class X11MonitorLayoutTests
{
    [Fact]
    public void Side_by_side_monitors_become_separate_screens()
    {
        var monitors = new[]
        {
            new X11MonitorInfo("eDP-1", crtc: 0x40, x: 0, y: 0, width: 1920, height: 1080, isPrimary: false),
            new X11MonitorInfo("HDMI-1", crtc: 0x41, x: 1920, y: 0, width: 2560, height: 1440, isPrimary: true),
        };
        // 全局工作区：顶部 30px 面板横跨整个虚拟屏幕
        var work = new Rect(0, 30, 4480, 1410);
        var screens = X11MonitorLayout.Build(monitors, work, 1, out int primary);

        Assert.Equal(2, screens.Count);
        Assert.Equal(1, primary);
        Assert.Equal("eDP-1", screens[0].Name);
        Assert.False(screens[0].IsPrimary);
        Assert.Equal(new Rect(0, 0, 1920, 1080), screens[0].Bounds);
        Assert.Equal(new Rect(0, 30, 1920, 1050), screens[0].WorkingArea);
        Assert.True(screens[1].IsPrimary);
        Assert.Equal(new Rect(1920, 0, 2560, 1440), screens[1].Bounds);
        Assert.Equal(new Rect(1920, 30, 2560, 1410), screens[1].WorkingArea);
    }

    [Fact]
    public void Mirrored_outputs_sharing_a_crtc_are_merged()
    {
        var monitors = new[]
        {
            new X11MonitorInfo("eDP-1", crtc: 0x40, x: 0, y: 0, width: 1920, height: 1080, isPrimary: false),
            new X11MonitorInfo("DP-2", crtc: 0x40, x: 0, y: 0, width: 1920, height: 1080, isPrimary: true),
        };
        var screens = X11MonitorLayout.Build(monitors, Rect.Empty, 1, out int primary);
        var screen = Assert.Single(screens);
        Assert.Equal(0, primary);
        Assert.True(screen.IsPrimary);
        Assert.Equal("DP-2", screen.Name); // 组内主输出的名称优先
        Assert.Equal(screen.Bounds, screen.WorkingArea); // 没有 _NET_WORKAREA：工作区等于边界
    }

    [Fact]
    public void Primary_falls_back_to_origin_monitor_then_first()
    {
        var monitors = new[]
        {
            new X11MonitorInfo("DP-1", 1, -1920, 0, 1920, 1080, false),
            new X11MonitorInfo("DP-2", 2, 0, 0, 1920, 1080, false),
        };
        X11MonitorLayout.Build(monitors, Rect.Empty, 1, out int primary);
        Assert.Equal(1, primary);

        var detached = new[]
        {
            new X11MonitorInfo("DP-1", 1, 100, 100, 800, 600, false),
            new X11MonitorInfo("DP-2", 2, 900, 100, 800, 600, false),
        };
        var screens = X11MonitorLayout.Build(detached, Rect.Empty, 1, out primary);
        Assert.Equal(0, primary);
        Assert.True(screens[0].IsPrimary);
    }

    [Fact]
    public void Scale_converts_device_pixels_to_logical()
    {
        var monitors = new[] { new X11MonitorInfo("eDP-1", 1, 0, 0, 2880, 1800, true) };
        var screens = X11MonitorLayout.Build(monitors, new Rect(0, 64, 2880, 1736), 2, out _);
        var s = Assert.Single(screens);
        Assert.Equal(2, s.Scaling);
        Assert.Equal(new Rect(0, 0, 1440, 900), s.Bounds);
        Assert.Equal(new Rect(0, 32, 1440, 868), s.WorkingArea);
    }

    [Fact]
    public void Work_area_outside_a_monitor_leaves_full_bounds()
    {
        var monitors = new[]
        {
            new X11MonitorInfo("A", 1, 0, 0, 1000, 800, true),
            new X11MonitorInfo("B", 2, 1000, 0, 1000, 800, false),
        };
        // 工作区只覆盖第一台（某些窗口管理器的行为）：第二台退回完整边界
        var screens = X11MonitorLayout.Build(monitors, new Rect(0, 0, 1000, 760), 1, out _);
        Assert.Equal(new Rect(0, 0, 1000, 760), screens[0].WorkingArea);
        Assert.Equal(new Rect(1000, 0, 1000, 800), screens[1].WorkingArea);
    }

    [Fact]
    public void Empty_or_degenerate_input_yields_no_screens()
    {
        Assert.Empty(X11MonitorLayout.Build(Array.Empty<X11MonitorInfo>(), Rect.Empty, 1, out int p1));
        Assert.Equal(-1, p1);
        var zero = new[] { new X11MonitorInfo("X", 1, 0, 0, 0, 1080, true) };
        Assert.Empty(X11MonitorLayout.Build(zero, Rect.Empty, 1, out int p2));
        Assert.Equal(-1, p2);
        // 非法缩放按 1 处理；空名称给出默认名
        var unnamed = new[] { new X11MonitorInfo("", 1, 0, 0, 100, 100, true) };
        var s = Assert.Single(X11MonitorLayout.Build(unnamed, Rect.Empty, double.NaN, out _));
        Assert.Equal(1, s.Scaling);
        Assert.Equal("screen0", s.Name);
    }

    [Fact]
    public void Only_connected_outputs_with_a_crtc_are_active()
    {
        Assert.True(X11MonitorLayout.IsActiveOutput(X11MonitorLayout.RRConnected, 0x40));
        Assert.False(X11MonitorLayout.IsActiveOutput(X11MonitorLayout.RRConnected, 0)); // 已连接但被关闭
        Assert.False(X11MonitorLayout.IsActiveOutput(1, 0x40));                       // RR_Disconnected
        Assert.False(X11MonitorLayout.IsActiveOutput(2, 0x40));                       // RR_UnknownConnection
    }
}
