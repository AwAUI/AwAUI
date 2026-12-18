using System;
using AwAUI;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using Xunit;

namespace AwAUI.WebView.UnitTests;

public sealed class NativeViewHostTests
{
    static (HeadlessPlatform Platform, HeadlessWindow Window, UIHost Host) CreateTestHost(
        Node root,
        string? css = null,
        Size? size = null,
        double scale = 1.0)
    {
        var platform = new HeadlessPlatform { DefaultScale = scale };
        var options = new WindowOptions { Size = size ?? new Size(800, 600) };
        var window = (HeadlessWindow)platform.CreateWindow(options);
        var backend = new SoftwareRenderBackend();
        var textEngine = new DefaultTextEngine(new FontCollection());
        var host = new UIHost(window, backend, textEngine, platform.Dispatcher, platform.HeadlessSettings, options);
        if (!string.IsNullOrEmpty(css)) host.AddStyleSheet(StyleSheet.Parse(css!));
        window.Show();
        host.Mount(root);
        host.RunFrame();
        return (platform, window, host);
    }

    [Fact]
    public void Syncs_bounds_and_skips_idle_frames_with_zero_transactions()
    {
        var handle = new NativeViewHandle(new IntPtr(0x1234), "slot_1");
        var root = new Div
        {
            Style = "padding: 20px;",
            Children =
            [
                new NativeViewHost
                {
                    Handle = handle,
                    Style = "width: 300px; height: 200px; border-radius: 12px;",
                },
            ],
        };

        var (_, window, host) = CreateTestHost(root, scale: 2.0);
        using (host)
        {
            var mgr = window.NativeViewHostManager;
            Assert.Single(mgr.ActiveSlots);
            var slot = mgr.ActiveSlots[0];
            Assert.Equal(handle, slot.Handle);
            Assert.True(slot.LastUpdateInTransaction);
            Assert.NotNull(slot.LastLayout);

            var layout = slot.LastLayout!.Value;
            Assert.True(layout.IsVisible);
            Assert.Equal(new Rect(20, 20, 300, 200), layout.Bounds);
            Assert.Equal(new Rect(20, 20, 300, 200), layout.ClipRect);
            Assert.Equal(new NativeViewCornerRadius(12f), layout.ClipRadius);
            Assert.Equal(0, layout.ZOrder);
            Assert.Equal(2.0, layout.RenderScale);

            int txBeforeIdle = mgr.TransactionCount;
            int updatesBeforeIdle = slot.UpdateCount;

            // 连续空帧：几何未变化时必须零事务、零 UpdateLayout（design/31 §2.2）
            host.RunFrame();
            host.RunFrame();
            Assert.Equal(txBeforeIdle, mgr.TransactionCount);
            Assert.Equal(updatesBeforeIdle, slot.UpdateCount);
        }
    }

    [Fact]
    public void Content_scale_maps_native_view_geometry_back_to_window_coordinates()
    {
        var root = new Div
        {
            Style = "padding: 20px;",
            Children =
            [
                new NativeViewHost
                {
                    Handle = new NativeViewHandle(new IntPtr(0x5678), "slot_zoom"),
                    Style = "width: 300px; height: 200px; border-radius: 12px;",
                },
            ],
        };

        var (_, window, host) = CreateTestHost(root, scale: 2.0);
        using (host)
        {
            host.ContentScale = 1.5;
            host.RunFrame();

            var layout = window.NativeViewHostManager.ActiveSlots[0].LastLayout!.Value;
            Assert.True(layout.IsVisible);
            // 内容坐标 (20, 20, 300, 200) → 窗口客户区坐标 ×1.5；RenderScale 仍是窗口 DPI
            Assert.Equal(new Rect(30, 30, 450, 300), layout.Bounds);
            Assert.Equal(new Rect(30, 30, 450, 300), layout.ClipRect);
            Assert.Equal(new NativeViewCornerRadius(18f), layout.ClipRadius);
            Assert.Equal(2.0, layout.RenderScale);
        }
    }

    [Fact]
    public void Intersects_ancestor_overflow_hidden_clip_and_sorts_z_order()
    {
        var h1 = new NativeViewHandle(new IntPtr(0x10), "first");
        var h2 = new NativeViewHandle(new IntPtr(0x20), "second");

        var root = new Div
        {
            Style = "display: flex; flex-direction: column;",
            Children =
            [
                new Div
                {
                    Style = "width: 150px; height: 100px; overflow: hidden;",
                    Children =
                    [
                        new NativeViewHost
                        {
                            Handle = h1,
                            Style = "width: 300px; height: 200px;",
                        },
                    ],
                },
                new NativeViewHost
                {
                    Handle = h2,
                    Style = "width: 200px; height: 100px;",
                },
            ],
        };

        var (_, window, host) = CreateTestHost(root);
        using (host)
        {
            var slots = window.NativeViewHostManager.ActiveSlots;
            Assert.Equal(2, slots.Count);

            var s1 = Assert.Single(slots, s => s.Handle == h1);
            var s2 = Assert.Single(slots, s => s.Handle == h2);

            Assert.Equal(new Rect(0, 0, 300, 200), s1.LastLayout!.Value.Bounds);
            Assert.Equal(new Rect(0, 0, 150, 100), s1.LastLayout!.Value.ClipRect);
            Assert.True(s1.LastLayout!.Value.IsVisible);
            Assert.Equal(0, s1.LastLayout!.Value.ZOrder);
            Assert.Equal(1, s2.LastLayout!.Value.ZOrder);
        }
    }

    [Fact]
    public void Native_focus_detaches_awaui_ime_and_tab_exit_moves_focus_back()
    {
        var inputRef = new Ref<Element>();
        var hostRef = new Ref<Element>();
        var buttonRef = new Ref<Element>();
        var handle = new NativeViewHandle(new IntPtr(0x55), "focus_slot");

        var root = new Div
        {
            Children =
            [
                new Input { Ref = inputRef, Style = "width: 200px; height: 32px;" },
                new NativeViewHost { Ref = hostRef, Handle = handle, Style = "width: 200px; height: 120px;" },
                new Button { Ref = buttonRef, Style = "width: 100px; height: 32px;" },
            ],
        };

        var (_, window, host) = CreateTestHost(root);
        using (host)
        {
            // 先聚焦 AwAUI 输入框，确认 IME 客户端已挂载
            Assert.True(host.Root.FocusManager.Focus(inputRef.Current!));
            Assert.NotNull(window.HeadlessTextInput.Client);

            // 模拟用户点击原生子视图：AwAUI 焦点切换到 NativeViewHost，并立即断开 AwAUI IME
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            slot.SimulateNativeFocus();

            Assert.Same(hostRef.Current, host.Root.FocusManager.FocusedElement);
            Assert.Null(window.HeadlessTextInput.Client);
            // 原生回调引发的聚焦不应重入调用 slot.Focus()
            Assert.Equal(0, slot.FocusCount);

            // 模拟在原生控件内按 Tab 离开：焦点顺移到下一个可聚焦按钮，同时通知原生槽位 Blur
            slot.SimulateNativeFocusExit(forward: true);
            Assert.Same(buttonRef.Current, host.Root.FocusManager.FocusedElement);
            Assert.Equal(1, slot.BlurCount);
            Assert.False(slot.IsFocused);

            // 程序聚焦回 NativeViewHost：应主动调用 slot.Focus()
            Assert.True(host.Root.FocusManager.Focus(hostRef.Current!));
            Assert.Equal(1, slot.FocusCount);
            Assert.True(slot.IsFocused);
        }
    }

    [Fact]
    public void Native_key_capture_can_handle_a_shortcut_without_stealing_native_tab_navigation()
    {
        var handle = new NativeViewHandle(new IntPtr(0x55), "shortcut_slot");
        var hostRef = new Ref<Element>();
        var root = new Div
        {
            OnKeyDownCapture = e =>
            {
                if (e.PhysicalKey == PhysicalKey.F1) e.PreventDefault();
            },
            Children =
            [
                new NativeViewHost { Ref = hostRef, Handle = handle, Style = "width: 200px; height: 120px;" },
                new Button { Style = "width: 80px; height: 30px;" },
            ],
        };

        var (_, window, host) = CreateTestHost(root);
        using (host)
        {
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            slot.SimulateNativeFocus();
            var events = Assert.IsAssignableFrom<INativeViewSlotEvents>(slot.Events);
            Assert.True(events.OnNativeKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.F1, default, false, 0, default)));
            Assert.False(events.OnNativeKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Tab, default, false, 0, default)));
            Assert.Same(hostRef.Current, host.Root.FocusManager.FocusedElement);
        }
    }

    [Fact]
    public void Snapshot_freeze_hides_native_slot_and_unmount_disposes_slot()
    {
        var hostRef = new Ref<Element>();
        var handle = new NativeViewHandle(new IntPtr(0x77), "snap_slot");
        var root = new NativeViewHost
        {
            Ref = hostRef,
            Handle = handle,
            Style = "width: 200px; height: 150px;",
        };

        var (_, window, host) = CreateTestHost(root);
        using (host)
        {
            var el = (NativeViewHostElement)hostRef.Current!;
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            Assert.True(slot.LastLayout!.Value.IsVisible);

            using var bmp = new Bitmap(new PixelSize(8, 8), PixelFormat.Rgba8888);
            el.SetSnapshot(bmp);
            host.RunFrame();
            Assert.False(slot.LastLayout!.Value.IsVisible);

            el.SetSnapshot(null);
            host.RunFrame();
            Assert.True(slot.LastLayout!.Value.IsVisible);

            host.Root.Unmount();
            Assert.True(slot.IsDisposed);
            Assert.Empty(window.NativeViewHostManager.ActiveSlots);
        }
    }
}
