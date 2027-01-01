using AwAUI.Controls.Primitives;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls.UnitTests.Integration;

/// <summary>
/// Android TV / D-pad 与原语集成测试：<see cref="FocusScope"/> 陷阱（含嵌套）阻止方向键越界，
/// 以及系统 Back 键（<see cref="IWindowLifecycleEvents.OnBackPressed"/>）优先关闭 <see cref="DismissableLayer"/>。
/// </summary>
public class AndroidTvControlsIntegrationTests
{
    [Fact]
    public void Trapped_focus_scope_keeps_directional_navigation_inside_dialog_and_handles_nested_scopes()
    {
        var nestedOpen = new State<bool>(true);
        var h = new UIHarness(() => new Div
        {
            Children =
            [
                new UIButton { Id = "outside", Style = "position:absolute;left:10px;top:10px;width:100px;height:40px;", Children = [new UIText("Outside")] },
                new FocusScope
                {
                    Trapped = true,
                    Children =
                    [
                        new Div
                        {
                            Id = "outerDialog",
                            TabIndex = -1,
                            Style = "position:absolute;left:10px;top:80px;width:300px;height:200px;",
                            Children =
                            [
                                new UIButton { Id = "o1", Style = "position:absolute;left:10px;top:10px;width:90px;height:40px;", Children = [new UIText("Outer 1")] },
                                new UIButton { Id = "o2", Style = "position:absolute;left:120px;top:10px;width:90px;height:40px;", Children = [new UIText("Outer 2")] },
                                nestedOpen.Value
                                    ? new FocusScope
                                    {
                                        Trapped = true,
                                        Children =
                                        [
                                            new Div
                                            {
                                                Id = "innerDialog",
                                                TabIndex = -1,
                                                Style = "position:absolute;left:10px;top:80px;width:240px;height:80px;",
                                                Children =
                                                [
                                                    new UIButton { Id = "i1", Style = "position:absolute;left:10px;top:10px;width:90px;height:40px;", Children = [new UIText("Inner 1")] },
                                                    new UIButton { Id = "i2", Style = "position:absolute;left:120px;top:10px;width:90px;height:40px;", Children = [new UIText("Inner 2")] },
                                                ],
                                            },
                                        ],
                                    }
                                    : new Fragment(),
                            ],
                        },
                    ],
                },
            ],
        });

        h.Root.FocusManager.DirectionalNavigationMode = DirectionalFocusNavigationMode.Enabled;
        h.Frame();

        // 嵌套内层 Trapped FocusScope 优先：向上不能跳出到 outerDialog 或 outside
        Assert.Equal("i1", h.Focused?.Id);
        h.Key(PhysicalKey.ArrowUp, "ArrowUp");
        Assert.Equal("i1", h.Focused?.Id);

        // 内层内部左右移动正常
        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Equal("i2", h.Focused?.Id);

        // 关闭内层后，外层 Trapped FocusScope 重新生效：焦点回到外层且不能越界到 outside
        nestedOpen.Value = false;
        h.Frame();
        Assert.True(h.Root.FocusManager.Focus(h.ById("o1"), FocusOrigin.Keyboard));
        h.Key(PhysicalKey.ArrowUp, "ArrowUp");
        Assert.Equal("o1", h.Focused?.Id);
        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Equal("o2", h.Focused?.Id);
    }

    [Fact]
    public void Back_pressed_dismisses_open_dismissable_layer_before_returning_unhandled()
    {
        var open = new State<bool>(true);
        int dismissedCount = 0;

        var window = new StubWindow(new Size(400, 300));
        using var host = new UIHost(window, new SoftwareRenderBackend(), new TestTextEngine());
        window.Show();
        host.Mount(new Host
        {
            Render = () => new Div
            {
                Children =
                [
                    new UIButton { Id = "main", Children = [new UIText("Main")] },
                    open.Value
                        ? new DismissableLayer
                        {
                            OnDismiss = _ =>
                            {
                                dismissedCount++;
                                open.Value = false;
                            },
                            Children = [new Div { Id = "sheet", Children = [new UIText("Sheet")] }],
                        }
                        : new Fragment(),
                ],
            },
        });
        host.RunFrame();

        var lifecycle = (IWindowLifecycleEvents)host;
        Assert.True(lifecycle.OnBackPressed());
        host.RunFrame();
        Assert.Equal(1, dismissedCount);
        Assert.False(open.Value);

        // 所有弹层关闭后，Back 不再被 UI 拦截，应返回 false 交由导航层或退出 Activity
        Assert.False(lifecycle.OnBackPressed());
    }

    sealed class StubWindow : WindowImpl
    {
        readonly StubSurface _surface;
        readonly Size _size;

        public StubWindow(Size size)
        {
            _size = size;
            _surface = new StubSurface(PixelSize.FromSize(size, 1));
        }

        public override NativeSurface Surface => _surface;
        public override Size ClientSize => _size;
        public override double RenderScale => 1;
        public override void Show() { }
        public override void Close() { }
        public override void SetTitle(string title) { }
        public override void RequestFrame() { }
    }

    sealed class StubSurface : NativeSurface, IFramebufferSurface
    {
        readonly PixelSize _size;
        Bitmap? _bitmap;

        public StubSurface(PixelSize size) => _size = size;
        public override PixelSize Size => _size;
        public override double Scale => 1;

        public ILockedFramebuffer Lock()
        {
            _bitmap ??= new Bitmap(_size);
            return new Locked(_bitmap);
        }

        sealed class Locked(Bitmap bitmap) : ILockedFramebuffer
        {
            public IntPtr Address => bitmap.Address;
            public PixelSize Size => bitmap.Size;
            public int RowBytes => bitmap.RowBytes;
            public PixelFormat Format => bitmap.Format;
            public void Dispose() { }
        }
    }
}
