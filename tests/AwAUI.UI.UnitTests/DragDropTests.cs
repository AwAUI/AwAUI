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
    public void Drag_over_styles_follow_the_hit_path_and_clear_on_drop_or_leave()
    {
        using var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "panel", Children = [new Div { Id = "a" }, new Div { Id = "b" }],
        }, Css + "#panel { color: red } #panel:drag-over { color: blue } #panel > div:drag-over { color: green }");
        var drag = (IWindowDragDropEvents)host;
        var panel = host.Root.RootElement.ById("panel");
        var a = panel.ById("a");
        var b = panel.ById("b");
        var original = panel.ComputedStyle!.Color;
        var left = DragAt(new Point(50, 50));
        var right = DragAt(new Point(200, 50));
        drag.OnDragEnter(left);
        host.Root.RunFrame();
        var over = panel.ComputedStyle!.Color;
        var hit = a.ComputedStyle!.Color;
        Assert.NotEqual(original, over);
        Assert.NotEqual(hit, over);
        Assert.Equal(over, b.ComputedStyle!.Color);
        drag.OnDragOver(right);
        host.Root.RunFrame();
        Assert.Equal(over, a.ComputedStyle!.Color);
        Assert.Equal(hit, b.ComputedStyle!.Color);
        drag.OnDrop(right);
        host.Root.RunFrame();
        Assert.Equal(original, b.ComputedStyle!.Color);
        drag.OnDragEnter(left);
        drag.OnDragLeave();
        host.Root.RunFrame();
        Assert.Equal(original, a.ComputedStyle!.Color);
    }

    [Fact]
    public void Edge_scrolling_requires_an_accepted_drag_and_stops_on_leave()
    {
        var effect = DragDropEffects.None;
        bool autoScroll = true;
        using var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "panel",
            OnDragOver = e => { e.Effect = effect; e.AutoScroll = autoScroll; },
            Children = [new Div { Id = "tall" }],
        }, Css + "#panel { overflow-y: auto; } #tall { height: 900px; width: 250px; }");
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        var drag = (IWindowDragDropEvents)host;
        var scroller = host.Root.RootElement.ById("panel").ScrollController;
        var edge = DragAt(new Point(50, 117));
        drag.OnDragEnter(edge);
        drag.OnDragOver(edge);
        Assert.Equal(0, scroller.OffsetY);
        effect = DragDropEffects.Copy;
        autoScroll = false;
        drag.OnDragOver(edge);
        Assert.Equal(0, scroller.OffsetY);
        autoScroll = true;
        drag.OnDragOver(edge);
        Assert.True(scroller.OffsetY > 0);
        drag.OnDragLeave();
        double after = scroller.OffsetY;
        clock.Advance(TimeSpan.FromMilliseconds(32));
        Assert.Equal(after, scroller.OffsetY);
    }

    [Fact]
    public async Task Virtual_file_drags_keep_streams_readable_after_a_local_drop()
    {
        var platform = new PlatformIntegrationSupport.FakeDragSource();
        int reads = 0;
        var file = new VirtualStorageFile("clip.png", () =>
        {
            reads++;
            return Task.FromResult<System.IO.Stream>(new System.IO.MemoryStream([1, 2]));
        }, 2, "image/png");
        StorageFile? received = null;
        Task<DragDropEffects>? task = null;
        using var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div { Id = "a", OnPointerDown = e => task = e.CurrentTarget!.StartDragAsync(
                    new DataTransfer { Files = [file] }, DragDropEffects.Copy) },
                new Div { Id = "b", OnDrop = e => { received = e.Data.Files[0]; e.Effect = DragDropEffects.Copy; } },
            ],
        }, Css, dragSource: platform);
        var window = (PlatformIntegrationSupport.TestWindow)host.Window;
        window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
        window.SendPointer(Move(new Point(200, 50)));
        window.SendPointer(Up(new Point(200, 50)));
        Assert.Equal(0, platform.Starts);
        Assert.Equal(DragDropEffects.Copy, await task!);
        Assert.Equal(0, reads);
        Assert.Same(file, received);
        using var first = await received!.OpenReadAsync();
        using var second = await received.OpenReadAsync();
        Assert.Equal(1, first.ReadByte());
        Assert.Equal(1, second.ReadByte());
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

    // ------------------------------------------------------------ 声明式拖动源（draggable / dragstart / dragend）

    [Fact]
    public void Draggable_element_starts_drag_after_threshold_and_reports_final_effect_on_dragend()
    {
        var log = new List<string>();
        int clicks = 0;
        DragDropEffects endEffect = (DragDropEffects)(-1);
        string? endData = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "panel",
            Children =
            [
                new Div
                {
                    Id = "a",
                    Draggable = true,
                    OnClick = _ => clicks++,
                    OnDragStart = e =>
                    {
                        log.Add("start:" + e.Target!.Id);
                        e.Data.Text = "from-dragstart";
                        e.AllowedEffects = DragDropEffects.Copy | DragDropEffects.Move;
                    },
                    OnDragEnd = e =>
                    {
                        log.Add("end:" + e.Target!.Id + ":" + e.Effect);
                        endEffect = e.Effect;
                        endData = e.Data.Text;
                    },
                },
                new Div
                {
                    Id = "b",
                    OnDragOver = e => { log.Add("over:b"); e.Effect = DragDropEffects.Move; },
                    OnDrop = e => { log.Add("drop:b:" + e.Data.Text); e.Effect = DragDropEffects.Move; },
                },
            ],
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            // 未超过阈值不触发 dragstart
            window.SendPointer(Move(new Point(53, 50)));
            Assert.Empty(log);

            // 超过阈值后触发 dragstart 并复用 StartDragAsync
            window.SendPointer(Move(new Point(60, 50)));
            Assert.Equal(new[] { "start:a" }, log.ToArray());

            window.SendPointer(Move(new Point(200, 50)));
            window.SendPointer(Up(new Point(200, 50)));

            Assert.Equal(new[] { "start:a", "over:b", "drop:b:from-dragstart", "end:a:Move" }, log.ToArray());
            Assert.Equal(DragDropEffects.Move, endEffect);
            Assert.Equal("from-dragstart", endData);
            Assert.Equal(0, clicks);
        }
    }

    [Fact]
    public void Draggable_click_within_threshold_triggers_click_without_drag()
    {
        int clicks = 0, starts = 0, ends = 0;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "a",
            Draggable = true,
            OnClick = _ => clicks++,
            OnDragStart = _ => starts++,
            OnDragEnd = _ => ends++,
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            window.SendPointer(Move(new Point(52, 51)));
            window.SendPointer(Up(new Point(52, 51)));

            Assert.Equal(1, clicks);
            Assert.Equal(0, starts);
            Assert.Equal(0, ends);
        }
    }

    [Fact]
    public void Dragstart_prevent_default_cancels_drag_and_does_not_fire_dragend()
    {
        int starts = 0, ends = 0, enters = 0;
        var source = new PlatformIntegrationSupport.FakeDragSource { Result = DragDropEffects.Copy };
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div
                {
                    Id = "a",
                    Draggable = true,
                    OnDragStart = e => { starts++; e.PreventDefault(); },
                    OnDragEnd = _ => ends++,
                },
                new Div { Id = "b", OnDragEnter = _ => enters++ },
            ],
        }, Css, dragSource: source);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            window.SendPointer(Move(new Point(60, 50)));
            window.SendPointer(Move(new Point(200, 50)));
            window.SendPointer(Up(new Point(200, 50)));

            Assert.Equal(1, starts);
            Assert.Equal(0, ends);
            Assert.Equal(0, enters);
            Assert.Equal(0, source.Starts);
        }
    }

    [Fact]
    public void Cancelling_declarative_drag_with_escape_fires_dragend_with_none()
    {
        var log = new List<string>();
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Children =
            [
                new Div
                {
                    Id = "a",
                    Draggable = true,
                    OnDragStart = e => { log.Add("start"); e.Data.Text = "item"; },
                    OnDragEnd = e => log.Add("end:" + e.Effect),
                },
                new Div
                {
                    Id = "b",
                    OnDragEnter = _ => log.Add("enter:b"),
                    OnDragLeave = _ => log.Add("leave:b"),
                    OnDrop = _ => log.Add("drop:b"),
                },
            ],
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            window.SendPointer(Move(new Point(200, 50)));
            window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.FromMilliseconds(200)));
            window.SendPointer(Up(new Point(200, 50)));

            Assert.Equal(new[] { "start", "enter:b", "leave:b", "end:None" }, log.ToArray());
        }
    }

    [Fact]
    public void Draggable_is_off_by_default_and_false_blocks_ancestor_draggable()
    {
        int starts = 0, childClicks = 0;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "panel",
            Children =
            [
                new Div
                {
                    Id = "a",
                    OnDragStart = _ => starts++,
                },
                new Div
                {
                    Id = "b",
                    Draggable = true,
                    OnDragStart = _ => starts++,
                    Children =
                    [
                        new Div
                        {
                            Id = "no-drag",
                            Draggable = false,
                            Style = "position: absolute; left: 0; top: 0; width: 100px; height: 100px;",
                            OnClick = _ => childClicks++,
                        },
                    ],
                },
            ],
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            var a = host.Root.RootElement.FindAll(e => e.Id == "a").Single();
            var b = host.Root.RootElement.FindAll(e => e.Id == "b").Single();
            var noDrag = host.Root.RootElement.FindAll(e => e.Id == "no-drag").Single();
            Assert.False(a.Draggable);
            Assert.True(b.Draggable);
            Assert.False(noDrag.Draggable);

            // 默认关闭：拖动 #a 不触发 dragstart
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            window.SendPointer(Move(new Point(80, 50)));
            window.SendPointer(Up(new Point(80, 50)));
            Assert.Equal(0, starts);

            // draggable="false" 阻断祖先的 draggable="true"，且不影响点击
            window.SendPointer(Down(new Point(180, 50), TimeSpan.FromMilliseconds(200)));
            window.SendPointer(Move(new Point(220, 50)));
            window.SendPointer(Up(new Point(220, 50)));
            Assert.Equal(0, starts);
            Assert.Equal(1, childClicks);
        }
    }

    [Fact]
    public void Declarative_drag_reuses_platform_drag_source_and_fires_dragend_when_async_completes()
    {
        var tcs = new TaskCompletionSource<DragDropEffects>();
        var source = new AsyncDragSource(tcs);
        var visual = new DragVisual { Image = new Bitmap(new PixelSize(16, 16)), Anchor = new Point(4, 4) };
        DragDropEffects? endEffect = null;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "a",
            Draggable = true,
            OnDragStart = e =>
            {
                e.Data.Text = "cross-app";
                e.AllowedEffects = DragDropEffects.Copy;
                e.Visual = visual;
            },
            OnDragEnd = e => endEffect = e.Effect,
        }, Css, dragSource: source);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(50, 50), TimeSpan.FromMilliseconds(100)));
            window.SendPointer(Move(new Point(70, 50)));

            Assert.Equal(1, source.Starts);
            Assert.Equal("cross-app", source.Data!.Text);
            Assert.Equal(DragDropEffects.Copy, source.Allowed);
            Assert.Same(visual, source.Visual);
            Assert.Null(endEffect);

            tcs.SetResult(DragDropEffects.Copy);
            Assert.Equal(DragDropEffects.Copy, endEffect);
        }
    }

    [Fact]
    public void Dragging_inside_input_within_draggable_ancestor_keeps_text_selection_and_does_not_drag()
    {
        int starts = 0;
        var host = PlatformIntegrationSupport.CreateHost(new Div
        {
            Id = "a",
            Draggable = true,
            OnDragStart = _ => starts++,
            Children =
            [
                new Input
                {
                    Id = "field",
                    Value = "hello world",
                    Style = "position: absolute; left: 0; top: 0; width: 100px; height: 40px;",
                },
            ],
        }, Css);
        using (host)
        {
            var window = (PlatformIntegrationSupport.TestWindow)host.Window;
            window.SendPointer(Down(new Point(10, 20), TimeSpan.FromMilliseconds(100)));
            window.SendPointer(Move(new Point(80, 20)));
            window.SendPointer(Up(new Point(80, 20)));

            Assert.Equal(0, starts);
            var input = Assert.IsType<InputElement>(host.Root.RootElement.FindAll(e => e.Id == "field").Single());
            Assert.True(input.IsFocused);
        }
    }

    [Fact]
    public void ElementNode_draggable_property_and_merge_attributes_share_attribute_storage()
    {
        var node = new Div();
        Assert.Null(node.Draggable);
        node.Draggable = true;
        Assert.True(node.Draggable);
        Assert.Equal("true", node.Attributes["draggable"]);
        node.Draggable = false;
        Assert.False(node.Draggable);
        Assert.Equal("false", node.Attributes["draggable"]);

        int starts = 0, ends = 0;
        var splatted = new Div();
        splatted.MergeAttributes(new AttributeDictionary
        {
            ["draggable"] = true,
            ["ondragstart"] = new Action(() => starts++),
            ["ondragend"] = new Action(() => ends++),
        });
        Assert.True(splatted.Draggable);
        Assert.NotNull(splatted.OnDragStart);
        Assert.NotNull(splatted.OnDragEnd);

        // 显式 draggable="false" 优先于展开值
        var explicitFalse = new Div { Draggable = false };
        explicitFalse.MergeAttributes(new AttributeDictionary { ["draggable"] = true });
        Assert.False(explicitFalse.Draggable);
    }

    sealed class AsyncDragSource(TaskCompletionSource<DragDropEffects> completion) : DragSource
    {
        public int Starts { get; private set; }
        public DataTransfer? Data { get; private set; }
        public DragDropEffects Allowed { get; private set; }
        public DragVisual? Visual { get; private set; }

        public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects) =>
            StartDragAsync(data, allowedEffects, null);

        public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
        {
            Starts++;
            Data = data;
            Allowed = allowedEffects;
            Visual = visual;
            return completion.Task;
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
