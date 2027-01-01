using System;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 第十五批平台契约（拖放 / 平台设置）的测试装配：内存表面 + 可脚本化指针按键的窗口，
/// 以及只提供测试需要的成员的 <see cref="PlatformSettings"/> / <see cref="DragSource"/> 假实现。
/// 不依赖 Headless 平台正在并行添加的 API。
/// </summary>
static class PlatformIntegrationSupport
{
    internal static UIHost CreateHost(Node root, string? css = null, PlatformSettings? settings = null,
        DragSource? dragSource = null, Size? size = null)
    {
        var window = new TestWindow(size ?? new Size(300, 200), dragSource);
        var host = new UIHost(window, new SoftwareRenderBackend(), new TestTextEngine(), dispatcher: null, settings);
        if (css is not null) host.AddStyleSheet(css, "test.css");
        window.Show();
        host.Mount(root);
        return host;
    }

    internal sealed class FakeDragSource : DragSource
    {
        public int Starts { get; private set; }
        public DataTransfer? Data { get; private set; }
        public DragDropEffects Allowed { get; private set; }
        public DragVisual? Visual { get; private set; }
        public DragDropEffects Result { get; set; } = DragDropEffects.Copy;

        public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects) =>
            StartDragAsync(data, allowedEffects, null);

        public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
        {
            Starts++;
            Data = data;
            Allowed = allowedEffects;
            Visual = visual;
            return Task.FromResult(Result);
        }
    }

    /// <summary>
    /// 未能开始拖动的平台源：<see cref="ThrowSynchronously"/> 为 true 时同步抛出，否则返回出错的任务。
    /// 用来验证框架退回应用内拖动会话。
    /// </summary>
    internal sealed class FaultingDragSource : DragSource
    {
        public bool ThrowSynchronously { get; set; }
        public int Starts { get; private set; }

        public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects)
        {
            Starts++;
            if (ThrowSynchronously) throw new InvalidOperationException("platform drag failed");
            return Task.FromException<DragDropEffects>(new InvalidOperationException("platform drag failed"));
        }
    }

    internal sealed class FakePlatformSettings : PlatformSettings
    {
        public Color? Accent { get; set; }
        public bool Contrast { get; set; }
        public TimeSpan ClickTime { get; set; } = TimeSpan.FromMilliseconds(500);
        public double ClickDistance { get; set; } = 4;
        public PointerCapability PrimaryPointer { get; set; } = PointerCapability.Fine;
        public PointerCapability AnyPointer { get; set; } = PointerCapability.Fine;
        public DeviceFormFactor DeviceFormFactor { get; set; } = DeviceFormFactor.Desktop;

        public override DeviceFormFactor FormFactor => DeviceFormFactor;
        public override Color? AccentColor => Accent;
        public override bool HighContrast => Contrast;
        public override TimeSpan DoubleClickTime => ClickTime;
        public override double DoubleClickDistance => ClickDistance;
        public override PointerCapability PrimaryPointerCapability => PrimaryPointer;
        public override PointerCapability AnyPointerCapability => AnyPointer;

        public void RaiseChanged() => OnChanged();
    }

    internal sealed class TestWindow : WindowImpl
    {
        readonly TestSurface _surface;
        readonly DragSource? _dragSource;
        readonly Size _size;

        public TestWindow(Size size, DragSource? dragSource)
        {
            _size = size;
            _dragSource = dragSource;
            _surface = new TestSurface(PixelSize.FromSize(size, 1));
        }

        public override NativeSurface Surface => _surface;
        public override Size ClientSize => _size;
        public override double RenderScale => 1;

        public override void Show() { }
        public override void Close() { }
        public override void SetTitle(string title) { }
        public override void RequestFrame() { }

        public override T? GetFeature<T>() where T : class
            => _dragSource is T dragSource ? dragSource : base.GetFeature<T>();

        public void SendPointer(in RawPointerEvent e) => Events?.OnPointer(e);
        public void SendKey(in RawKeyEvent e) => Events?.OnKey(e);
        public void SendFocusChanged(bool focused) => Events?.OnFocusChanged(focused);
    }

    sealed class TestSurface : NativeSurface, IFramebufferSurface
    {
        readonly PixelSize _size;
        Bitmap? _bitmap;

        public TestSurface(PixelSize size) => _size = size;

        public override PixelSize Size => _size;
        public override double Scale => 1;

        public ILockedFramebuffer Lock()
        {
            if (_bitmap is null || _bitmap.Size != _size)
            {
                _bitmap?.Dispose();
                _bitmap = new Bitmap(_size);
            }
            return new Locked(_bitmap);
        }

        sealed class Locked : ILockedFramebuffer
        {
            readonly Bitmap _bitmap;
            public Locked(Bitmap bitmap) => _bitmap = bitmap;
            public IntPtr Address => _bitmap.Address;
            public PixelSize Size => _bitmap.Size;
            public int RowBytes => _bitmap.RowBytes;
            public PixelFormat Format => _bitmap.Format;
            public void Dispose() { }
        }
    }
}
