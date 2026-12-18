using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Wayland;
using static AwAUI.WebView.Linux.Interop.WebKitGtkNative;
using static AwAUI.WebView.Linux.Interop.WpeNative;

namespace AwAUI.WebView.Linux;

internal static unsafe partial class WpeDisplay
{
    // WebKit 按 display ID 缓存 DisplayLink 的标称帧率。同一输出切换模式时要选用对应的 ID。
    static readonly Dictionary<(uint Output, int Hz), uint> s_ids = new();
    static readonly Dictionary<IntPtr, Screen> s_toplevels = new();
    static readonly List<Screen> s_screens = new();
    static nuint s_topType, s_screenType, s_observerType;
    static readonly Lazy<IntPtr> s_preferNear60 = new(FindRefreshPreference);

    static void InitializeScreens()
    {
        s_topType = Register(wpe_toplevel_get_type(), "AwAUIWpeTop"u8, &InitTop, sizeof(ToplevelClass));
        s_screenType = Register(wpe_screen_get_type(), "AwAUIWpeScreen"u8, &InitScreen, sizeof(ScreenClass));
        s_observerType = Register(wpe_screen_sync_observer_get_type(), "AwAUIWpeObserver"u8, &InitObserver, sizeof(ObserverClass));
    }

    static IntPtr FindRefreshPreference()
    {
        // 只枚举一次进程级的特性列表，各视图仍然使用各自的 WebKitSettings。
        IntPtr list = webkit_settings_get_all_features();
        if (list == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            fixed (byte* name = "PreferPageRenderingUpdatesNear60FPS"u8)
            {
                IntPtr feature = webkit_feature_list_find(list, name);
                return feature != IntPtr.Zero ? webkit_feature_ref(feature) : IntPtr.Zero;
            }
        }
        finally { webkit_feature_list_unref(list); }
    }

    internal static void ConfigureRefresh(IntPtr settings)
    {
        // 旧版 WPE 沿用引擎的调度。后台、低电量和高温时的节流仍由 WebKit 控制。
        if (s_screenType != 0 && s_preferNear60.Value != IntPtr.Zero)
            webkit_settings_set_feature_enabled(settings, s_preferNear60.Value, 0);
    }

    internal static int RefreshRate(int milliHz) =>
        milliHz is >= 1000 and <= 1000000 ? (milliHz + 500) / 1000 : 60;

    internal static void SetScreen(IntPtr top, WaylandOutputState output)
    {
        if (s_screenType == 0) return;
        int hz = RefreshRate(output.RefreshMilliHz);
        var key = (output.GlobalName, hz);
        if (!s_ids.TryGetValue(key, out uint id))
        {
            id = (uint)s_ids.Count + 1;
            s_ids.Add(key, id);
        }
        s_toplevels.TryGetValue(top, out var old);
        Screen? screen = null;
        foreach (var item in s_screens)
            if (item.Id == id) { screen = item; break; }
        if (screen is null)
        {
            screen = new Screen(id, hz);
            screen.Update(output);
            s_screens.Add(screen);
            wpe_display_screen_added(s_display.Value, screen.Handle);
        }
        else screen.Update(output);
        if (old == screen) return;
        screen.Users++;
        s_toplevels[top] = screen;
        wpe_toplevel_screen_changed(top);
        old?.Release();
    }

    internal static void RemoveScreen(IntPtr top)
    {
        if (s_toplevels.Remove(top, out var screen)) screen.Release();
    }

    sealed class Screen
    {
        internal readonly uint Id;
        internal readonly IntPtr Handle;
        internal readonly FrameClock Clock;
        internal int Users;

        internal Screen(uint id, int hz)
        {
            Id = id;
            Clock = FrameClock.Get(hz);
            fixed (byte* property = "id"u8)
            {
                byte* name = property;
                GValue value = default;
                g_value_init(&value, 7 << 2); // G_TYPE_UINT
                g_value_set_uint(&value, id);
                Handle = g_object_new_with_properties(s_screenType, 1, &name, &value);
                g_value_unset(&value);
            }
            wpe_screen_set_refresh_rate(Handle, hz * 1000);
        }

        internal void Update(WaylandOutputState output)
        {
            var bounds = output.LogicalBounds;
            var physical = output.PhysicalMillimetres;
            wpe_screen_set_position(Handle, (int)bounds.X, (int)bounds.Y);
            wpe_screen_set_size(Handle, (int)bounds.Width, (int)bounds.Height);
            wpe_screen_set_scale(Handle, output.Scaling);
            // 无物理尺寸的虚拟输出按 96 DPI 换算，避免 WebKit 在计算 DPI 时除以零。
            wpe_screen_set_physical_size(Handle,
                physical.Width > 0 ? physical.Width : Math.Max(1, (int)Math.Round(bounds.Width * 25.4 / 96)),
                physical.Height > 0 ? physical.Height : Math.Max(1, (int)Math.Round(bounds.Height * 25.4 / 96)));
        }

        internal void Release()
        {
            if (--Users != 0) return;
            s_screens.Remove(this);
            wpe_display_screen_removed(s_display.Value, Handle);
            g_object_unref(Handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ToplevelClass
    {
        public IntPtr SetTitle;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr> GetScreen;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ScreenClass
    {
        public IntPtr Invalidate;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr> GetSyncObserver;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void InitTop(IntPtr type, IntPtr data) =>
        ((ToplevelClass*)((byte*)type + s_parentSize))->GetScreen = &FromTop;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void InitScreen(IntPtr type, IntPtr data) =>
        ((ScreenClass*)((byte*)type + s_parentSize))->GetSyncObserver = &GetObserver;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr FromTop(IntPtr top) =>
        s_toplevels.TryGetValue(top, out var screen) ? screen.Handle : IntPtr.Zero;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr GetObserver(IntPtr screen)
    {
        foreach (var item in s_screens)
            if (item.Handle == screen) return item.Clock.Handle;
        return IntPtr.Zero;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static uint GetScreenCount(IntPtr display) => (uint)s_screens.Count;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr GetScreen(IntPtr display, uint index) =>
        index < s_screens.Count ? s_screens[(int)index].Handle : IntPtr.Zero;
}
