using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 框架侧的拖放（design/04）：UIHost 作为 <see cref="IWindowDragDropEvents"/> 把平台拖动派发到元素（冒泡、
/// 目标变化时成对的 dragenter / dragleave），以及没有平台 <see cref="DragSource"/> 时的应用内拖动会话。
/// </summary>
public class DragDropTests
{
    const string Css = """
        #panel { position: absolute; left: 0; top: 0; width: 280px; height: 120px; }
        #a { position: absolute; left: 0; top: 0; width: 100px; height: 100px; }
        #b { position: absolute; left: 150px; top: 0; width: 100px; height: 100px; }
        """;

    static DataTransfer Payload() => new() { Text = "payload" };

    static RawDragEvent DragAt(Point position, DragDropEffects allowed = DragDropEffects.Copy | DragDropEffects.Move) =>
        new(Payload(), position, allowed, KeyModifiers.None);

    static (UIHost Host, List<string> Log) CreateDragHost()
    {
        var log = new List<string>();
        Div Target(string id) => new()
        {
            Id = id,
            OnDragEnter = _ => log.Add("enter:" + id),
            OnDragOver = e => { log.Add("over:" + id); e.Effect = DragDropEffects.Copy; },
            OnDragLeave = _ => log.Add("leave:" + id),
            OnDrop = e => { log.Add("drop:" + id + ":" + (e.Data.Text ?? "")); e.Effect = DragDropEffects.Copy; },
        };
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "panel",
            OnDragEnter = _ => log.Add("enter:panel"),
            OnDragOver = _ => log.Add("over:panel"),
            OnDragLeave = _ => log.Add("leave:panel"),
            Children = [Target("a"), Target("b")],
        }, Css);
        return (host, log);
    }

    [Fact]
    public void Platform_drag_enter_over_drop_dispatches_bubbling_events_with_effects()
    {
        var (host, log) = CreateDragHost();
        using (host)
        {
            var drag = (IWindowDragDropEvents)host;

            // 进入：dragenter 只派发到最深目标，祖先经冒泡收到；没有处理器设置 Effect 时默认 None
            Assert.Equal(DragDropEffects.None, drag.OnDragEnter(DragAt(new Point(50, 50))));
            Assert.Equal(new[] { "enter:a", "enter:panel" }, log.ToArray());

            // 悬停：dragover 在目标上说 Copy
            Assert.Equal(DragDropEffects.Copy, drag.OnDragOver(DragAt(new Point(50, 50))));
            Assert.Equal(new[] { "enter:a", "enter:panel", "over:a", "over:panel" }, log.ToArray());

            // 从 a 移到 b：a 收到配对的 dragleave，b 收到 dragenter
            log.Clear();
            Assert.Equal(DragDropEffects.Copy, drag.OnDragOver(DragAt(new Point(200, 50))));
            Assert.Equal(new[] { "leave:a", "leave:panel", "enter:b", "enter:panel", "over:b", "over:panel" }, log.ToArray());

            // 放下：drop 在 b 上派发并带回数据；之后不再补发 dragleave
            log.Clear();
            Assert.Equal(DragDropEffects.Copy, drag.OnDrop(DragAt(new Point(200, 50))));
            Assert.Equal(new[] { "drop:b:payload" }, log.ToArray());
            Assert.DoesNotContain(log, l => l.StartsWith("leave:", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Platform_drag_leave_ends_the_operation_and_fires_dragleave()
    {
        var (host, log) = CreateDragHost();
        using (host)
        {
            var drag = (IWindowDragDropEvents)host;
            drag.OnDragEnter(DragAt(new Point(50, 50)));
            log.Clear();

            drag.OnDragLeave();
            Assert.Equal(new[] { "leave:a", "leave:panel" }, log.ToArray());

            // 已离开：再次离开或悬停都不会凭空派发事件
            log.Clear();
            drag.OnDragLeave();
            Assert.Empty(log);
        }
    }

    [Fact]
    public void Drag_effect_is_clamped_to_allowed_effects()
    {
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "a",
            OnDragOver = e => e.Effect = DragDropEffects.Move, // 源只允许 Copy
            OnDrop = e => e.Effect = DragDropEffects.Move,
        }, "#a { position: absolute; left: 0; top: 0; width: 100px; height: 100px; }");
        using (host)
        {
            var drag = (IWindowDragDropEvents)host;
            var allowed = DragDropEffects.Copy;
            Assert.Equal(DragDropEffects.None, drag.OnDragEnter(new RawDragEvent(Payload(), new Point(50, 50), allowed, KeyModifiers.None)));
            Assert.Equal(DragDropEffects.None, drag.OnDragOver(new RawDragEvent(Payload(), new Point(50, 50), allowed, KeyModifiers.None)));
            Assert.Equal(DragDropEffects.None, drag.OnDrop(new RawDragEvent(Payload(), new Point(50, 50), allowed, KeyModifiers.None)));
        }
    }

    [Fact]
    public void Drag_outside_any_element_rejects_the_drop()
    {
        var host = PlatformIntegrationSupport.CreateHost(new Div { Id = "a" },
            "#a { position: absolute; left: 0; top: 0; width: 40px; height: 40px; }");
        using (host)
        {
            var drag = (IWindowDragDropEvents)host;
            // 根元素铺满客户区，因此“没有元素”不会出现；点在一个没有处理器的位置时默认拒绝
            Assert.Equal(DragDropEffects.None, drag.OnDragEnter(DragAt(new Point(250, 180))));
            Assert.Equal(DragDropEffects.None, drag.OnDrop(DragAt(new Point(250, 180))));
        }
    }

    [Fact]
    public async Task In_process_drag_dispatches_enter_over_drop_and_returns_effect()
    {
        var log = new List<string>();
        Task<DragDropEffects>? task = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "panel",
            OnDragEnter = _ => log.Add("enter:panel"),
            OnDragOver = _ => log.Add("over:panel"),
            OnDragLeave = _ => log.Add("leave:panel"),
            Children =
            [
                new Div
                {
                    Id = "a",
                    OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(Payload(), DragDropEffects.Copy | DragDropEffects.Move),
                    OnDragLeave = _ => log.Add("leave:a"),
                },
                new Div
                {
                    Id = "b",
                    OnDragEnter = _ => log.Add("enter:b"),
                    OnDragOver = e => { log.Add("over:b"); e.Effect = DragDropEffects.Copy; },
                    OnDragLeave = _ => log.Add("leave:b"),
                    OnDrop = e => { log.Add("drop:b:" + (e.Data.Text ?? "")); e.Effect = DragDropEffects.Copy; },
                },
            ],
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            Assert.NotNull(task);
            // 应用内拖动一开始就在起点进入，并立即有一次 dragover（DOM 的 dragenter → dragover 顺序）
            Assert.Equal(new[] { "enter:panel", "over:panel" }, log.ToArray());

            window.SendPointer(Move(new Point(200, 50)));
            Assert.Equal(new[]
            {
                "enter:panel", "over:panel",
                "leave:a", "leave:panel", "enter:b", "enter:panel", "over:b", "over:panel",
            }, log.ToArray());

            window.SendPointer(Up(new Point(200, 50)));
            Assert.True(task!.IsCompleted);
            Assert.Equal(DragDropEffects.Copy, await task);
            Assert.Contains("drop:b:payload", log);
            Assert.Contains("leave:a", log);
            Assert.DoesNotContain(log, l => l.StartsWith("leave:b", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Escape_cancels_in_process_drag()
    {
        var log = new List<string>();
        Task<DragDropEffects>? task = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div
                {
                    Id = "a",
                    OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(Payload()),
                },
                new Div { Id = "b", OnDragEnter = _ => log.Add("enter:b"), OnDragLeave = _ => log.Add("leave:b"), OnDrop = _ => log.Add("drop:b") },
            ],
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            window.SendPointer(Move(new Point(200, 50)));
            Assert.Contains("enter:b", log);

            window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.FromMilliseconds(200)));
            Assert.True(task!.IsCompleted);
            Assert.Equal(DragDropEffects.None, await task);
            Assert.Contains("leave:b", log);
            Assert.DoesNotContain("drop:b", log);

            // 取消之后抬起不再产生 drop
            log.Clear();
            window.SendPointer(Up(new Point(200, 50)));
            Assert.Empty(log);
        }
    }

    [Fact]
    public async Task Pointer_cancel_cancels_in_process_drag()
    {
        Task<DragDropEffects>? task = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div { Id = "a", OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(Payload()) },
                new Div { Id = "b" },
            ],
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            window.SendPointer(Move(new Point(200, 50)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Cancel, PointerType.Mouse, 1, new Point(200, 50),
                PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(150)));
            Assert.True(task!.IsCompleted);
            Assert.Equal(DragDropEffects.None, await task);
        }
    }

    [Fact]
    public async Task Platform_drag_source_is_preferred_over_the_in_process_session()
    {
        var source = new PlatformIntegrationSupport.FakeDragSource { Result = DragDropEffects.Move };
        var enters = 0;
        Task<DragDropEffects>? task = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div { Id = "a", OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(Payload(), DragDropEffects.Copy | DragDropEffects.Move) },
                new Div { Id = "b", OnDragEnter = _ => enters++ },
            ],
        }, Css, dragSource: source);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            Assert.Equal(1, source.Starts);
            Assert.Equal("payload", source.Data!.Text);
            Assert.Equal(DragDropEffects.Copy | DragDropEffects.Move, source.Allowed);
            Assert.True(task!.IsCompleted);
            Assert.Equal(DragDropEffects.Move, await task);
            // 平台负责拖动：框架不启动应用内会话，也不在窗口内派发 dragenter
            window.SendPointer(Move(new Point(200, 50)));
            Assert.Equal(0, enters);
        }
    }

    [Theory]
    [InlineData(true)]  // StartDragAsync 同步抛出
    [InlineData(false)] // 返回出错的任务
    public async Task Faulting_platform_drag_source_falls_back_to_in_process_session(bool throwSynchronously)
    {
        var source = new PlatformIntegrationSupport.FaultingDragSource { ThrowSynchronously = throwSynchronously };
        var log = new List<string>();
        Task<DragDropEffects>? task = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "panel",
            OnDragOver = _ => log.Add("over:panel"),
            Children =
            [
                new Div
                {
                    Id = "a",
                    OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(Payload(), DragDropEffects.Copy | DragDropEffects.Move),
                },
                new Div
                {
                    Id = "b",
                    OnDragOver = e => { log.Add("over:b"); e.Effect = DragDropEffects.Copy; },
                    OnDrop = e => { log.Add("drop:b:" + (e.Data.Text ?? "")); e.Effect = DragDropEffects.Copy; },
                },
            ],
        }, Css, dragSource: source);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            Assert.Equal(1, source.Starts);
            Assert.NotNull(task);
            // 平台失败后立刻退回应用内会话：起点先进入并有一次 dragover
            Assert.Equal(new[] { "over:panel" }, log.ToArray());

            window.SendPointer(Move(new Point(200, 50)));
            window.SendPointer(Up(new Point(200, 50)));
            Assert.True(task!.IsCompleted);
            Assert.Equal(DragDropEffects.Copy, await task);
            Assert.Contains("drop:b:payload", log);
        }
    }

    [Fact]
    public async Task Platform_drag_source_completing_with_none_does_not_fall_back()
    {
        var source = new PlatformIntegrationSupport.FakeDragSource { Result = DragDropEffects.None };
        var enters = 0;
        Task<DragDropEffects>? task = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div
                {
                    Id = "a",
                    OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(Payload(), DragDropEffects.Copy),
                },
                new Div { Id = "b", OnDragEnter = _ => enters++ },
            ],
        }, Css, dragSource: source);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            Assert.Equal(1, source.Starts);
            Assert.True(task!.IsCompleted);
            Assert.Equal(DragDropEffects.None, await task);

            // None 是一次真实拖动的结果（用户取消 / 目标拒绝），不是平台不可用：不建立应用内会话
            window.SendPointer(Move(new Point(200, 50)));
            Assert.Equal(0, enters);
        }
    }

    [Fact]
    public async Task Drag_source_call_outside_pointer_handler_returns_none()
    {
        var host = PlatformIntegrationSupport.CreateHost(new Div { Id = "tree" }, Css);
        using (host)
        {
            // 元素尚未挂载（没有根）/ 根元素没有活动指针：安全返回 None，不抛异常
            Assert.Equal(DragDropEffects.None, await new Element("div").StartDragAsync(Payload()));
            Assert.Equal(DragDropEffects.None, await host.Root.RootElement.StartDragAsync(Payload()));
        }
    }

    [Fact]
    public async Task StartDragAsync_with_visual_forwards_visual_to_platform_drag_source()
    {
        var source = new PlatformIntegrationSupport.FakeDragSource { Result = DragDropEffects.Copy };
        var visual = new DragVisual
        {
            Image = new Bitmap(new PixelSize(32, 16)),
            Anchor = new Point(10, 6),
        };
        Task<DragDropEffects>? task = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div
                {
                    Id = "a",
                    OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(Payload(), DragDropEffects.Copy, visual),
                },
            ],
        }, Css, dragSource: source);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            Assert.Equal(1, source.Starts);
            Assert.Same(visual, source.Visual);
            Assert.Equal(DragDropEffects.Copy, await task!);
        }
    }

    [Fact]
    public async Task In_process_drag_mounts_updates_and_removes_drag_visual_overlay()
    {
        var visual = new DragVisual
        {
            Image = new Bitmap(new PixelSize(40, 20)),
            Anchor = new Point(10, 5),
        };
        Task<DragDropEffects>? task = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div
                {
                    Id = "a",
                    OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(Payload(), DragDropEffects.Copy, visual),
                },
                new Div
                {
                    Id = "b",
                    OnDragOver = e => e.Effect = DragDropEffects.Copy,
                    OnDrop = e => e.Effect = DragDropEffects.Copy,
                },
            ],
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));

            var img = FindDragVisualElement(host.Root.RootElement);
            Assert.NotNull(img);
            Assert.Contains("left:40px", img!.InlineStyle);
            Assert.Contains("top:45px", img.InlineStyle);
            Assert.Contains("width:40px", img.InlineStyle);
            Assert.Contains("height:20px", img.InlineStyle);

            window.SendPointer(Move(new Point(200, 60)));
            Assert.Contains("left:190px", img.InlineStyle);
            Assert.Contains("top:55px", img.InlineStyle);

            window.SendPointer(Up(new Point(200, 60)));
            Assert.Equal(DragDropEffects.Copy, await task!);
            Assert.Null(FindDragVisualElement(host.Root.RootElement));
        }
    }

    [Fact]
    public async Task In_process_drag_cancel_removes_drag_visual_overlay()
    {
        var visual = new DragVisual
        {
            Image = new Bitmap(new PixelSize(24, 24)),
            Anchor = new Point(12, 12),
        };
        Task<DragDropEffects>? task = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div
                {
                    Id = "a",
                    OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(Payload(), DragDropEffects.Copy, visual),
                },
            ],
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            Assert.NotNull(FindDragVisualElement(host.Root.RootElement));

            window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.FromMilliseconds(200)));
            Assert.Equal(DragDropEffects.None, await task!);
            Assert.Null(FindDragVisualElement(host.Root.RootElement));
        }
    }

    static ImageElement? FindDragVisualElement(Element root)
    {
        if (root is ImageElement img && img.GetAttribute("data-drag-visual") == "true")
            return img;
        for (int i = 0; i < root.Children.Count; i++)
        {
            var found = FindDragVisualElement(root.Children[i]);
            if (found is not null) return found;
        }
        return null;
    }

    static RawPointerEvent Down(Point position, TimeSpan timestamp) =>
        new(RawPointerEventType.Down, PointerType.Mouse, 1, position, PointerButtons.Left, PointerButtons.Left,
            KeyModifiers.None, timestamp);

    static RawPointerEvent Move(Point position) =>
        new(RawPointerEventType.Move, PointerType.Mouse, 1, position, PointerButtons.None, PointerButtons.Left,
            KeyModifiers.None, TimeSpan.FromMilliseconds(120));

    static RawPointerEvent Up(Point position) =>
        new(RawPointerEventType.Up, PointerType.Mouse, 1, position, PointerButtons.Left, PointerButtons.None,
            KeyModifiers.None, TimeSpan.FromMilliseconds(130));
}
