using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Headless;
using AwAUI.Media;
using AwAUI.Media.Linux;
using AwAUI.Media.Linux.Interop;
using AwAUI.Media.MacOS;
using AwAUI.Media.MacOS.Interop;
using AwAUI.Media.Win32;
using AwAUI.Media.Win32.Interop;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using Xunit;

namespace AwAUI.Media.UnitTests;

[Collection("MediaRegistry")]
public sealed class CompositedVideoTests : IDisposable
{
    public CompositedVideoTests() => MediaRegistry.Reset();
    public void Dispose() => MediaRegistry.Reset();

    static (HeadlessPlatform Platform, HeadlessWindow Window, UIHost Host) CreateSoftwareHost(Node rootNode, int width = 200, int height = 120)
    {
        var platform = new HeadlessPlatform();
        var options = new WindowOptions { Size = new Size(width, height) };
        var window = (HeadlessWindow)platform.CreateWindow(options);
        var host = new UIHost(window, new SoftwareRenderBackend(), new DefaultTextEngine(new FontCollection()), platform.Dispatcher, platform.HeadlessSettings, options);
        window.Show();
        host.Mount(rootNode);
        host.RunFrame();
        return (platform, window, host);
    }

    static unsafe Bitmap CreateSolidBgraBitmap(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var bmp = new Bitmap(new PixelSize(width, height), PixelFormat.Bgra8888);
        uint px = (uint)(b | (g << 8) | (r << 16) | (a << 24));
        byte* basePtr = (byte*)bmp.Address;
        for (int y = 0; y < height; y++)
        {
            uint* row = (uint*)(basePtr + (long)y * bmp.RowBytes);
            for (int x = 0; x < width; x++) row[x] = px;
        }
        bmp.Invalidate();
        GC.KeepAlive(bmp);
        return bmp;
    }

    static unsafe (byte R, byte G, byte B, byte A) ReadPixelRgba(Bitmap bmp, int x, int y)
    {
        byte* p = (byte*)bmp.Address + (long)y * bmp.RowBytes + (long)x * 4;
        byte c0 = p[0], c1 = p[1], c2 = p[2], c3 = p[3];
        GC.KeepAlive(bmp);
        return bmp.Format == PixelFormat.Bgra8888
            ? (c2, c1, c0, c3)
            : (c0, c1, c2, c3);
    }

    [Fact]
    public async Task Video_composited_renders_frames_into_software_framebuffer_with_overlay_on_top()
    {
        var backend = new HeadlessMediaBackend { DefaultDuration = TimeSpan.FromSeconds(60) };
        var controller = new MediaController(MediaKind.Video);
        var receivedFrames = new List<Bitmap>();

        var videoNode = new Video
        {
            Width = 200,
            Height = 120,
            PresentationMode = MediaPresentationMode.Composited,
            Source = MediaSource.FromUri(new Uri("https://cdn.example.com/composited.mp4")),
            AutoPlay = true,
            Stretch = VideoStretch.Fill,
            ShowControls = false,
            Controller = controller,
            Backend = backend,
            OnVideoFrame = bmp => receivedFrames.Add(bmp),
            Children = new NodeList
            {
                new Div
                {
                    Style = "position: absolute; left: 20px; top: 20px; width: 60px; height: 40px; background: #ff0000;",
                },
            },
        };

        var (_, window, host) = CreateSoftwareHost(videoNode, 200, 120);
        using (host)
        using (controller)
        {
            host.RunFrame();

            // 自绘合成模式不得创建任何原生子窗口槽位（无 Airspace 遮挡）
            Assert.Empty(window.NativeViewHostManager.Slots);
            Assert.Equal(MediaPresentationMode.Composited, controller.PresentationMode);

            var inst = Assert.Single(backend.CreatedInstances);
            Assert.True(inst.NativeHandle.IsEmpty);
            Assert.NotNull(inst.AttachedVideoSurface);
            Assert.Null(inst.AttachedGpuInterop); // SoftwareRenderBackend 无 GPU 互操作特征

            // 第 1 帧：纯蓝视频帧
            using var blueFrame = CreateSolidBgraBitmap(64, 64, r: 0, g: 0, b: 255);
            inst.SimulateVideoFrame(blueFrame);
            host.RunFrame();

            Assert.Single(receivedFrames);
            var fb = window.Framebuffer;
            Assert.NotNull(fb);

            // 视频纯画区域（150, 60）应呈现蓝色视频像素
            var videoPx = ReadPixelRgba(fb!, 150, 60);
            Assert.InRange(videoPx.R, 0, 5);
            Assert.InRange(videoPx.G, 0, 5);
            Assert.InRange(videoPx.B, 250, 255);
            Assert.Equal(255, videoPx.A);

            // 叠层 UI 区域（40, 35）必须绘制在视频像素上方，呈现红色
            var overlayPx = ReadPixelRgba(fb!, 40, 35);
            Assert.InRange(overlayPx.R, 250, 255);
            Assert.InRange(overlayPx.G, 0, 5);
            Assert.InRange(overlayPx.B, 0, 5);
            Assert.Equal(255, overlayPx.A);

            // 第 2 帧：切换为纯绿视频帧，验证零重录/动态刷新与叠层保持
            using var greenFrame = CreateSolidBgraBitmap(64, 64, r: 0, g: 255, b: 0);
            inst.SimulateVideoFrame(greenFrame);
            host.RunFrame();

            Assert.Equal(2, receivedFrames.Count);
            var videoPx2 = ReadPixelRgba(fb!, 150, 60);
            Assert.InRange(videoPx2.R, 0, 5);
            Assert.InRange(videoPx2.G, 250, 255);
            Assert.InRange(videoPx2.B, 0, 5);

            var overlayPx2 = ReadPixelRgba(fb!, 40, 35);
            Assert.InRange(overlayPx2.R, 250, 255);
            Assert.InRange(overlayPx2.G, 0, 5);
            Assert.InRange(overlayPx2.B, 0, 5);

            // 截图捕获应直接回读当前合成帧
            using var snapshot = await controller.CaptureSnapshotAsync();
            Assert.NotNull(snapshot);
            var snapPx = ReadPixelRgba(snapshot!, 10, 10);
            Assert.InRange(snapPx.G, 250, 255);
            Assert.InRange(snapPx.R, 0, 5);
        }
    }

    [Fact]
    public void Video_composited_keeps_playing_and_ticking_frames_after_late_ready_callback()
    {
        var backend = new HeadlessMediaBackend
        {
            AutoReadyOnOpen = false,
            DefaultDuration = TimeSpan.FromSeconds(60),
        };
        var controller = new MediaController(MediaKind.Video);
        var stateTransitions = new List<MediaPlaybackState>();
        controller.StateChanged += e => stateTransitions.Add(e.CurrentState);

        var videoNode = new Video
        {
            Width = 160,
            Height = 100,
            PresentationMode = MediaPresentationMode.Composited,
            Source = MediaSource.FromUri(new Uri("https://cdn.example.com/late-ready.mp4")),
            AutoPlay = true,
            Stretch = VideoStretch.Fill,
            ShowControls = false,
            Controller = controller,
            Backend = backend,
        };

        var (_, window, host) = CreateSoftwareHost(videoNode, 160, 100);
        using (host)
        using (controller)
        {
            var inst = Assert.Single(backend.CreatedInstances);
            Assert.Equal(MediaPlaybackState.Opening, controller.State);

            // 首个 Ready（如 LOADEDDATA）到达，冲刷 AutoPlay 进入 Playing
            inst.SimulateReady(TimeSpan.FromSeconds(60), new MediaVideoSize(64, 64));
            Assert.Equal(MediaPlaybackState.Playing, controller.State);

            using var firstFrame = CreateSolidBgraBitmap(64, 64, r: 0, g: 0, b: 255);
            inst.SimulateVideoFrame(firstFrame);
            host.RunFrame();

            int ticksBeforeLateReady = inst.FrameTickCount;
            Assert.True(ticksBeforeLateReady > 0);

            // 模拟 Win32 IMFMediaEngine 在 Playing 后迟到的 FIRSTFRAMEREADY / CANPLAY Ready 回调（Issue #371）
            ((IMediaPlayerEvents)controller).OnStateChanged(MediaPlaybackState.Ready);
            ((IMediaPlayerEvents)controller).OnStateChanged(MediaPlaybackState.Ready);
            host.RunFrame();

            // 控制器必须保持 Playing，不得回退到 Ready 关闭 GpuViewport.ContinuousRendering
            Assert.Equal(MediaPlaybackState.Playing, controller.State);
            Assert.Equal(
                new[] { MediaPlaybackState.Opening, MediaPlaybackState.Ready, MediaPlaybackState.Playing },
                stateTransitions);

            int ticksAfterFirstFrame = inst.FrameTickCount;
            Assert.True(ticksAfterFirstFrame > ticksBeforeLateReady);

            // 即使没有外部主动推送帧，ContinuousRendering 仍应持续驱动 OnFrameTick 拉取后续视频帧
            host.RunFrame();
            int ticksAfterContinuousFrame = inst.FrameTickCount;
            Assert.True(ticksAfterContinuousFrame > ticksAfterFirstFrame);

            // 后续帧节拍继续推进且新视频帧正常刷新到合成帧缓冲（不再冻结在首帧）
            using var secondFrame = CreateSolidBgraBitmap(64, 64, r: 0, g: 255, b: 0);
            inst.SimulateVideoFrame(secondFrame);
            host.RunFrame();

            Assert.True(inst.FrameTickCount > ticksAfterContinuousFrame);
            var fb = window.Framebuffer;
            Assert.NotNull(fb);
            var px = ReadPixelRgba(fb!, 80, 50);
            Assert.InRange(px.R, 0, 5);
            Assert.InRange(px.G, 250, 255);
            Assert.InRange(px.B, 0, 5);
        }
    }

    [Fact]
    public void Video_composited_displays_poster_before_first_frame_and_updates_when_frame_arrives()
    {
        var backend = new HeadlessMediaBackend();
        var controller = new MediaController(MediaKind.Video);
        using var poster = CreateSolidBgraBitmap(32, 32, r: 220, g: 40, b: 200);

        var videoNode = new Video
        {
            Width = 160,
            Height = 100,
            PresentationMode = MediaPresentationMode.Composited,
            Source = MediaSource.FromUri(new Uri("https://cdn.example.com/poster.mp4")),
            Poster = poster,
            Stretch = VideoStretch.Fill,
            ShowControls = false,
            Controller = controller,
            Backend = backend,
        };

        var (_, window, host) = CreateSoftwareHost(videoNode, 160, 100);
        using (host)
        using (controller)
        {
            host.RunFrame();
            var fb = window.Framebuffer;
            Assert.NotNull(fb);

            // 首帧到达前呈现 Poster 品红色
            var before = ReadPixelRgba(fb!, 80, 50);
            Assert.InRange(before.R, 215, 225);
            Assert.InRange(before.G, 35, 45);
            Assert.InRange(before.B, 195, 205);

            // 首帧到达后自动替换为青色视频帧
            var inst = Assert.Single(backend.CreatedInstances);
            using var cyan = CreateSolidBgraBitmap(32, 32, r: 0, g: 240, b: 240);
            inst.SimulateVideoFrame(cyan);
            host.RunFrame();

            var after = ReadPixelRgba(fb!, 80, 50);
            Assert.InRange(after.R, 0, 5);
            Assert.InRange(after.G, 235, 245);
            Assert.InRange(after.B, 235, 245);
        }
    }

    [Fact]
    public void Video_composited_inside_retained_opacity_layer_invalidates_and_repaints_on_new_frame()
    {
        var backend = new HeadlessMediaBackend();
        var controller = new MediaController(MediaKind.Video);

        var root = new Div
        {
            Style = "width: 160px; height: 100px; background: #000000;",
            Children = new NodeList
            {
                new Div
                {
                    Style = "width: 160px; height: 100px; opacity: 0.5;",
                    Children = new NodeList
                    {
                        new Video
                        {
                            Width = 160,
                            Height = 100,
                            PresentationMode = MediaPresentationMode.Composited,
                            Source = MediaSource.FromUri(new Uri("https://cdn.example.com/layer.mp4")),
                            AutoPlay = true,
                            Stretch = VideoStretch.Fill,
                            ShowControls = false,
                            Controller = controller,
                            Backend = backend,
                        },
                    },
                },
            },
        };

        var (_, window, host) = CreateSoftwareHost(root, 160, 100);
        using (host)
        using (controller)
        {
            var inst = Assert.Single(backend.CreatedInstances);
            using var blue = CreateSolidBgraBitmap(32, 32, r: 0, g: 0, b: 255);
            inst.SimulateVideoFrame(blue);
            host.RunFrame();

            var fb = window.Framebuffer;
            Assert.NotNull(fb);
            var p1 = ReadPixelRgba(fb!, 80, 50);
            Assert.InRange(p1.B, 115, 140);
            Assert.InRange(p1.G, 0, 10);

            // 新帧到来时 BitmapDependencies 必须感知 GpuSurface.FrameSerial 变化并重绘保留层
            using var green = CreateSolidBgraBitmap(32, 32, r: 0, g: 255, b: 0);
            inst.SimulateVideoFrame(green);
            host.RunFrame();

            var p2 = ReadPixelRgba(fb!, 80, 50);
            Assert.InRange(p2.G, 115, 140);
            Assert.InRange(p2.B, 0, 10);
        }
    }

    [Fact]
    public unsafe void MediaBitmapFramePool_recycles_three_slot_ring_and_forces_opaque_alpha()
    {
        using var surface = new GpuSurface();
        using var pool = new MediaBitmapFramePool(maxPooled: 3);

        var b1 = pool.Rent(16, 16, PixelFormat.Bgra8888);
        pool.Present(surface, b1);
        Assert.Same(b1, surface.AcquireLatestFrame()?.SoftwareFallback);
        Assert.False(b1.IsDisposed);

        // 模拟暂停期间多次消费：b1 仍为当前展示帧，不得被回收或释放
        surface.AcquireLatestFrame()!.NotifyConsumed();
        Assert.False(b1.IsDisposed);

        var b2 = pool.Rent(16, 16, PixelFormat.Bgra8888);
        Assert.NotSame(b1, b2);
        pool.Present(surface, b2);

        var b3 = pool.Rent(16, 16, PixelFormat.Bgra8888);
        Assert.NotSame(b1, b3);
        Assert.NotSame(b2, b3);
        pool.Present(surface, b3);

        // 第 3 帧提交后 b1 退出保留窗口回到池中，第 4 帧零分配复用 b1
        var b4 = pool.Rent(16, 16, PixelFormat.Bgra8888);
        Assert.Same(b1, b4);

        // CopyOpaque32BitRows 应强制将 Alpha=0 的 BGRX 像素转为 Alpha=0xFF 并递增 Version
        long verBefore = b4.Version;
        uint[] srcPixels = new uint[16 * 16];
        Array.Fill(srcPixels, 0x00112233u); // A=0x00, R=0x11, G=0x22, B=0x33 (little-endian BGRA)
        fixed (uint* pSrc = srcPixels)
            MediaBitmapFramePool.CopyOpaque32BitRows((IntPtr)pSrc, 16 * 4, b4);

        Assert.True(b4.Version > verBefore);
        var px = ReadPixelRgba(b4, 0, 0);
        Assert.Equal((0x11, 0x22, 0x33, 0xFF), px);
    }

    [Fact]
    public async Task Linux_gstreamer_composited_mode_uses_appsink_and_delivers_frames_without_display_server()
    {
        var fakeGst = new FakeCompositedGstApi();
        var backend = new LinuxMediaBackend(fakeGst);
        Assert.True(backend.Capabilities.HasFlag(MediaCapabilities.CompositedFrames));
        Assert.True(backend.Capabilities.HasFlag(MediaCapabilities.SnapshotCapture));

        var events = new RecordingEvents();
        using var surface = new GpuSurface();

        using var player = await backend.CreatePlayerAsync(
            MediaKind.Video,
            hostWindow: null,
            new MediaCreationOptions { PresentationMode = MediaPresentationMode.Composited },
            events,
            CancellationToken.None);

        Assert.True(player.NativeHandle.IsEmpty);
        Assert.True(fakeGst.CompositedSinkCreated);
        Assert.Equal(fakeGst.SinkBinHandle, fakeGst.ObjectProps["video-sink"]);

        player.AttachVideoSurface(surface, null);
        player.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/linux.mp4")));
        player.Play();

        // 模拟渲染帧节拍拉取 appsink BGRA 帧
        player.OnFrameTick(TimeSpan.FromMilliseconds(16));

        var frame = surface.AcquireLatestFrame();
        Assert.NotNull(frame);
        Assert.NotNull(frame!.SoftwareFallback);
        Assert.Equal(new PixelSize(32, 24), frame.SoftwareFallback!.Size);
        Assert.Equal(new MediaVideoSize(32, 24), events.LastVideoSize);
        var px = ReadPixelRgba(frame.SoftwareFallback, 4, 4);
        Assert.Equal((10, 120, 240, 255), px);
    }

    [Fact]
    public void Desktop_backends_advertise_composited_capabilities_and_valid_native_abi_constants()
    {
        var mac = new MacMediaBackend();
        Assert.True(mac.Capabilities.HasFlag(MediaCapabilities.CompositedFrames));
        Assert.True(mac.Capabilities.HasFlag(MediaCapabilities.GpuZeroCopyFrames));
        Assert.True(mac.Capabilities.HasFlag(MediaCapabilities.SnapshotCapture));
        Assert.Equal(0x42475241u, MacMediaInteropMath.CVPixelFormatType32BGRA);
        Assert.Equal(1UL, MacMediaInteropMath.CVPixelBufferLockReadOnly);

        var win = new Win32MediaBackend();
        Assert.True(win.Capabilities.HasFlag(MediaCapabilities.CompositedFrames));
        Assert.True(win.Capabilities.HasFlag(MediaCapabilities.SnapshotCapture));
        Assert.Equal(6, MediaEngineVtableSlots.Engine_SetSource);
        Assert.Equal(32, MediaEngineVtableSlots.Engine_Play);
        Assert.Equal(43, MediaEngineVtableSlots.Engine_TransferVideoFrame);
        Assert.Equal(44, MediaEngineVtableSlots.Engine_OnVideoStreamTick);
        Assert.Equal(17, MediaEngineVtableSlots.WicFactory_CreateBitmap);
        Assert.Equal(8, MediaEngineVtableSlots.WicBitmap_Lock);
        Assert.Equal(87u, Win32MediaEngineConstants.DXGI_FORMAT_B8G8R8A8_UNORM);
        Assert.Equal(1009u, Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_FIRSTFRAMEREADY);

        Assert.Contains("format=BGRA", LinuxMediaInteropMath.CompositedAppSinkPipeline, StringComparison.Ordinal);
        Assert.Contains("appsink", LinuxMediaInteropMath.CompositedAppSinkPipeline, StringComparison.Ordinal);
    }

    sealed class RecordingEvents : IMediaPlayerEvents
    {
        public MediaVideoSize LastVideoSize { get; private set; }
        public void OnStateChanged(MediaPlaybackState state) { }
        public void OnPositionChanged(TimeSpan position, TimeSpan duration) { }
        public void OnDurationChanged(TimeSpan duration) { }
        public void OnBufferingChanged(bool isBuffering, double progress) { }
        public void OnVideoSizeChanged(MediaVideoSize size) => LastVideoSize = size;
        public void OnTracksChanged(IReadOnlyList<MediaTrack> tracks) { }
        public void OnCompleted() { }
        public void OnError(MediaErrorCode code, string message, Exception? exception = null) { }
    }

    sealed class FakeCompositedGstApi : GstMediaApi
    {
        public readonly IntPtr SinkBinHandle = new(0x4001);
        public readonly IntPtr AppSinkHandle = new(0x4002);
        public readonly Dictionary<string, IntPtr> ObjectProps = new();
        public bool CompositedSinkCreated { get; private set; }

        public override bool EnsureInitialized(out string? error) { error = null; return true; }
        public override IntPtr CreateElement(string factoryName, string? instanceName) => new(0x1001);
        public override void SetObjectStringProperty(IntPtr obj, string propertyName, string value) { }
        public override void SetObjectDoubleProperty(IntPtr obj, string propertyName, double value) { }
        public override void SetObjectBooleanProperty(IntPtr obj, string propertyName, bool value) { }
        public override void SetObjectUIntProperty(IntPtr obj, string propertyName, uint value) { }
        public override void SetObjectProperty(IntPtr obj, string propertyName, IntPtr valueObj) => ObjectProps[propertyName] = valueObj;
        public override IntPtr GetObjectProperty(IntPtr obj, string propertyName) => IntPtr.Zero;
        public override int SetState(IntPtr element, int gstState) => 1;
        public override bool Seek(IntPtr element, double rate, long positionNs) => true;
        public override bool QueryPosition(IntPtr element, out long positionNs) { positionNs = 0; return true; }
        public override bool QueryDuration(IntPtr element, out long durationNs) { durationNs = 10_000_000_000L; return true; }
        public override IntPtr GetBus(IntPtr element) => new(0x2002);
        public override bool TryPopBusMessage(IntPtr bus, uint mask, out uint messageType, out int bufferingPercent) { messageType = 0; bufferingPercent = 100; return false; }
        public override void SetVideoOverlayWindowHandle(IntPtr overlay, nuint windowHandle) { }
        public override void UnrefObject(IntPtr obj) { }

        public override bool CreateCompositedVideoSink(out IntPtr sinkBin, out IntPtr appSink)
        {
            CompositedSinkCreated = true;
            sinkBin = SinkBinHandle;
            appSink = AppSinkHandle;
            return true;
        }

        public override unsafe bool TryPullVideoFrame(IntPtr appSink, bool preroll, MediaBitmapFramePool pool, out Bitmap? frame)
        {
            if (appSink != AppSinkHandle) { frame = null; return false; }
            var bmp = pool.Rent(32, 24, PixelFormat.Bgra8888);
            uint px = 0xFF0A78F0u; // A=255, R=10, G=120, B=240 (BGRA)
            byte* basePtr = (byte*)bmp.Address;
            for (int y = 0; y < 24; y++)
            {
                uint* row = (uint*)(basePtr + (long)y * bmp.RowBytes);
                for (int x = 0; x < 32; x++) row[x] = px;
            }
            bmp.Invalidate();
            GC.KeepAlive(bmp);
            frame = bmp;
            return true;
        }
    }
}
