using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Desktop;
using AwAUI.Media;
using AwAUI.Media.Desktop;
using AwAUI.Media.HarmonyOS;
using AwAUI.Media.HarmonyOS.Interop;
using AwAUI.Media.Linux;
using AwAUI.Media.Linux.Interop;
using AwAUI.Media.MacOS.Interop;
using AwAUI.Media.Win32.Interop;
using Xunit;

namespace AwAUI.Media.UnitTests;

[Collection("MediaRegistry")]
public sealed class PlatformMediaBackendsTests : IDisposable
{
    public PlatformMediaBackendsTests()
    {
        MediaRegistry.Reset();
        DesktopMedia.ResetRegistration();
    }

    public void Dispose()
    {
        MediaRegistry.Reset();
        DesktopMedia.ResetRegistration();
    }

    // ------------------------------------------------------------ Windows Media Foundation 纯逻辑与 ABI 校验

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CreateItemCallback(IntPtr player, IntPtr url, int sync, IntPtr data, IntPtr result);

    [Fact]
    public void Win32_async_open_passes_null_output_and_receives_item_in_created_event()
    {
        // mfplay.h: CreateMediaItemFromURL is slot 14. Async mode forbids a result address.
        var table = Marshal.AllocHGlobal(15 * IntPtr.Size);
        var player = Marshal.AllocHGlobal(IntPtr.Size);
        var item = new IntPtr(1234);
        CreateItemCallback create = (self, url, sync, data, result) =>
        {
            if (self != player || sync != 0 || result != IntPtr.Zero) return unchecked((int)0x80070057);
            return 0;
        };
        try
        {
            Marshal.WriteIntPtr(table, 14 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(create));
            Marshal.WriteIntPtr(player, table);
            int hr = MediaFoundationNative.CreateMediaItemFromURL(player, "file:///clip.mp4", false, IntPtr.Zero, out var immediate);
            Assert.Equal(0, hr);
            Assert.Equal(IntPtr.Zero, immediate);

            // The native payload starts after the pointer-aligned MFP_EVENT_HEADER.
            int offset = IntPtr.Size == 8 ? 32 : 20;
            var buffer = Marshal.AllocHGlobal(offset + 2 * IntPtr.Size);
            try
            {
                Marshal.Copy(new byte[offset + 2 * IntPtr.Size], 0, buffer, offset + 2 * IntPtr.Size);
                Marshal.WriteInt32(buffer, 5);
                Marshal.WriteIntPtr(buffer, offset, item);
                var created = Marshal.PtrToStructure<MfpMediaItemCreatedEvent>(buffer);
                Assert.Equal(Win32MediaInteropMath.MFP_EVENT_TYPE_MEDIAITEM_CREATED, created.Header.EventType);
                Assert.Equal(item, created.MediaItem);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally
        {
            GC.KeepAlive(create);
            Marshal.FreeHGlobal(player);
            Marshal.FreeHGlobal(table);
        }
    }

    // Windows SDK mfplay.h: use wire values, not the constants under test.
    [Fact]
    public void Win32_mfplay_event_ids_match_the_native_callback_sequence()
    {
        Assert.Equal(5, Win32MediaInteropMath.MFP_EVENT_TYPE_MEDIAITEM_CREATED);
        Assert.Equal(6, Win32MediaInteropMath.MFP_EVENT_TYPE_MEDIAITEM_SET);
        Assert.Equal(0, Win32MediaInteropMath.MFP_EVENT_TYPE_PLAY);
        Assert.Equal(1, Win32MediaInteropMath.MFP_EVENT_TYPE_PAUSE);
        Assert.Equal(2, Win32MediaInteropMath.MFP_EVENT_TYPE_STOP);
        Assert.Equal(3, Win32MediaInteropMath.MFP_EVENT_TYPE_POSITION_SET);
        Assert.Equal(4, Win32MediaInteropMath.MFP_EVENT_TYPE_RATE_SET);
        Assert.Equal(8, Win32MediaInteropMath.MFP_EVENT_TYPE_MEDIAITEM_CLEARED);
        Assert.Equal(10, Win32MediaInteropMath.MFP_EVENT_TYPE_ERROR);
        Assert.Equal(11, Win32MediaInteropMath.MFP_EVENT_TYPE_PLAYBACK_ENDED);
    }

    [Theory]
    [InlineData(0, MediaPlaybackState.Idle)]
    [InlineData(1, MediaPlaybackState.Stopped)]
    [InlineData(2, MediaPlaybackState.Playing)]
    [InlineData(3, MediaPlaybackState.Paused)]
    [InlineData(4, MediaPlaybackState.Disposed)]
    public void Win32_mfplay_state_is_decoded_from_sdk_value(int state, MediaPlaybackState expected)
        => Assert.Equal(expected, Win32MediaInteropMath.FromMfpState(state));

    [Fact]
    public void Win32_media_foundation_vtable_slots_and_math_match_abi()
    {
        Assert.Equal(3, MediaFoundationVtableSlots.Player_Play);
        Assert.Equal(4, MediaFoundationVtableSlots.Player_Pause);
        Assert.Equal(5, MediaFoundationVtableSlots.Player_Stop);
        Assert.Equal(7, MediaFoundationVtableSlots.Player_SetPosition);
        Assert.Equal(14, MediaFoundationVtableSlots.Player_CreateMediaItemFromURL);
        Assert.Equal(20, MediaFoundationVtableSlots.Player_SetVolume);
        Assert.Equal(24, MediaFoundationVtableSlots.Player_SetMute);
        Assert.Equal(32, MediaFoundationVtableSlots.Player_UpdateVideo);
        Assert.Equal(38, MediaFoundationVtableSlots.Player_Shutdown);
        Assert.Equal(3, MediaFoundationVtableSlots.Callback_OnMediaPlayerEvent);

        var t = TimeSpan.FromSeconds(42.5);
        Assert.Equal(t, Win32MediaInteropMath.FromHns(Win32MediaInteropMath.ToHns(t)));
        Assert.Equal(Win32MediaInteropMath.MFVideoARMode_None, Win32MediaInteropMath.ToAspectRatioMode(VideoStretch.Fill));
        Assert.Equal(Win32MediaInteropMath.MFVideoARMode_PreservePicture, Win32MediaInteropMath.ToAspectRatioMode(VideoStretch.Uniform));
        Assert.Equal(MediaPlaybackState.Playing, Win32MediaInteropMath.FromMfpState(Win32MediaInteropMath.MFP_STATE_PLAYING));
    }

    // ------------------------------------------------------------ macOS AVFoundation / CoreMedia 纯逻辑与结构体布局

    [Fact]
    public void MacOS_cmtime_layout_and_conversion_match_darwin_abi()
    {
        Assert.Equal(24, Marshal.SizeOf<CMTime>());

        var ts = TimeSpan.FromSeconds(12.5);
        var cm = MacMediaInteropMath.FromTimeSpan(ts);
        Assert.True(cm.IsNumeric);
        Assert.Equal(7500, cm.Value);
        Assert.Equal(600, cm.Timescale);
        Assert.Equal(ts, MacMediaInteropMath.ToTimeSpan(cm));

        Assert.Equal(MacMediaInteropMath.GravityResizeAspect, MacMediaInteropMath.ToVideoGravity(VideoStretch.Uniform));
        Assert.Equal(MacMediaInteropMath.GravityResizeAspectFill, MacMediaInteropMath.ToVideoGravity(VideoStretch.UniformToFill));
        Assert.Equal(MacMediaInteropMath.GravityResize, MacMediaInteropMath.ToVideoGravity(VideoStretch.Fill));
    }

    // ------------------------------------------------------------ Linux GStreamer 1.0 替身端到端验证

    [Fact]
    public async Task Linux_gstreamer_backend_drives_audio_pipeline_without_display_server()
    {
        var fakeGst = new FakeGstMediaApi();
        var backend = new LinuxMediaBackend(fakeGst);
        var events = new RecordingMediaEvents();

        using var player = await backend.CreatePlayerAsync(MediaKind.Audio, null, new MediaCreationOptions(), events, CancellationToken.None);
        Assert.True(player.NativeHandle.IsEmpty);
        // 纯音频标志不含 VIDEO 位
        uint flags = Assert.Contains("flags", fakeGst.UIntProps);
        Assert.Equal(0u, flags & LinuxMediaInteropMath.GstPlayFlagVideo);
        Assert.NotEqual(0u, flags & LinuxMediaInteropMath.GstPlayFlagAudio);

        player.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/audio.ogg")));
        Assert.Equal("https://cdn.example.com/audio.ogg", fakeGst.StringProps["uri"]);

        player.SetVolume(0.6);
        player.SetMuted(true);
        player.Play();
        player.Seek(TimeSpan.FromSeconds(15));

        Assert.Equal(0.6, fakeGst.DoubleProps["volume"], 2);
        Assert.True(fakeGst.BoolProps["mute"]);
        Assert.Equal(LinuxMediaInteropMath.ToNanoseconds(TimeSpan.FromSeconds(15)), fakeGst.LastSeekNs);
        Assert.Contains(MediaPlaybackState.Playing, events.States);
    }

    // ------------------------------------------------------------ HarmonyOS NDK libavplayer + XComponent 端到端验证

    [Fact]
    public async Task HarmonyOS_audio_runs_pure_ndk_without_arkts_surface_bridge()
    {
        var fakeBridge = new FakeOhosMediaHostBridge();
        var fakeApi = new FakeOhosAVPlayerApi { DurationMs = 45_000 };
        var backend = new OhosMediaBackend(fakeBridge, fakeApi);
        var events = new RecordingMediaEvents();

        using var player = await backend.CreatePlayerAsync(MediaKind.Audio, null, new MediaCreationOptions(), events, CancellationToken.None);
        Assert.True(player.NativeHandle.IsEmpty);
        Assert.Empty(fakeBridge.CreatedSlots);

        player.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/voice.m4a")));
        Assert.True(fakeApi.Prepared);
        Assert.Equal(TimeSpan.FromSeconds(45), events.LastDuration);
        Assert.Contains(MediaPlaybackState.Ready, events.States);

        player.SetPlaybackRate(1.5);
        Assert.Equal(OhosMediaInteropMath.AV_SPEED_FORWARD_1_50_X, fakeApi.LastSpeedEnum);

        player.Play();
        Assert.Contains(MediaPlaybackState.Playing, events.States);
    }

    [Fact]
    public async Task HarmonyOS_video_waits_for_xcomponent_surface_before_preparing()
    {
        var fakeBridge = new FakeOhosMediaHostBridge();
        var fakeApi = new FakeOhosAVPlayerApi { DurationMs = 90_000, VideoW = 1920, VideoH = 1080 };
        var backend = new OhosMediaBackend(fakeBridge, fakeApi);
        var events = new RecordingMediaEvents();

        var player = await backend.CreatePlayerAsync(MediaKind.Video, null, new MediaCreationOptions(), events, CancellationToken.None);
        string mediaTag = player.NativeHandle.Tag!;
        Assert.False(string.IsNullOrEmpty(mediaTag));
        Assert.Contains(mediaTag, fakeBridge.CreatedSlots);
        Assert.True(fakeApi.CallbacksRegistered);

        // 在 Prepare 前设置倍速，应在 Prepare 完成后自动补发
        player.SetPlaybackRate(1.5);
        player.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/demo.mp4")));
        // 表面尚未就绪，不应过早 Prepare
        Assert.False(fakeApi.Prepared);

        // ArkTS XComponent onLoad 回传 OHNativeWindow*
        IntPtr fakeWindow = new(0x7F001234);
        backend.NotifyVideoSurfaceReady(mediaTag, fakeWindow);
        Assert.Equal(fakeWindow, fakeApi.VideoSurface);
        Assert.True(fakeApi.Prepared);
        Assert.Equal(OhosMediaInteropMath.AV_SPEED_FORWARD_1_50_X, fakeApi.LastSpeedEnum);
        Assert.Equal(new MediaVideoSize(1920, 1080), events.LastVideoSize);
        Assert.Single(events.States, s => s == MediaPlaybackState.Ready);

        // 重复的 AV_PREPARED 状态通知应去重，不重复触发 Ready
        backend.NotifyInfo(mediaTag, OhosMediaInteropMath.AV_INFO_TYPE_STATE_CHANGE, OhosMediaInteropMath.AV_PREPARED);
        Assert.Single(events.States, s => s == MediaPlaybackState.Ready);

        // 模拟 NDK 回调推送播放进度与 EOS
        backend.NotifyInfo(mediaTag, OhosMediaInteropMath.AV_INFO_TYPE_POSITION_UPDATE, 12_340);
        Assert.Equal(TimeSpan.FromMilliseconds(12_340), events.LastPosition);

        backend.NotifyInfo(mediaTag, OhosMediaInteropMath.AV_INFO_TYPE_EOS, 0);
        Assert.True(events.CompletedCalled);

        player.Dispose();
        Assert.True(fakeApi.Released);
        Assert.False(fakeApi.CallbacksRegistered);
        Assert.Contains(mediaTag, fakeBridge.DestroyedSlots);
    }

    // ------------------------------------------------------------ Desktop 聚合根 UseMedia 验证

    [Fact]
    public void Desktop_UseMedia_registers_custom_and_factory_backends()
    {
        var headless = new HeadlessMediaBackend();
        AwAppBuilder.Create().UseMedia(opts => opts.CustomBackend = headless);
        Assert.Same(headless, MediaRegistry.DefaultBackend);

        MediaRegistry.Reset();
        DesktopMedia.Register("CustomOS", () => headless);
        Assert.Equal("CustomOS", DesktopMedia.TargetOS);
        Assert.Same(headless, DesktopMedia.CreateBackend());
    }

    // ------------------------------------------------------------ 测试替身

    sealed class RecordingMediaEvents : IMediaPlayerEvents
    {
        public readonly List<MediaPlaybackState> States = new();
        public TimeSpan LastPosition { get; private set; }
        public TimeSpan LastDuration { get; private set; }
        public MediaVideoSize LastVideoSize { get; private set; }
        public bool CompletedCalled { get; private set; }

        public void OnStateChanged(MediaPlaybackState state) => States.Add(state);
        public void OnPositionChanged(TimeSpan position, TimeSpan duration) { LastPosition = position; LastDuration = duration; }
        public void OnDurationChanged(TimeSpan duration) => LastDuration = duration;
        public void OnBufferingChanged(bool isBuffering, double progress) { }
        public void OnVideoSizeChanged(MediaVideoSize size) => LastVideoSize = size;
        public void OnTracksChanged(IReadOnlyList<MediaTrack> tracks) { }
        public void OnCompleted() => CompletedCalled = true;
        public void OnError(MediaErrorCode code, string message, Exception? exception = null) { }
    }

    sealed class FakeGstMediaApi : GstMediaApi
    {
        public readonly Dictionary<string, string> StringProps = new();
        public readonly Dictionary<string, double> DoubleProps = new();
        public readonly Dictionary<string, bool> BoolProps = new();
        public readonly Dictionary<string, uint> UIntProps = new();
        public long LastSeekNs { get; private set; }

        public override bool EnsureInitialized(out string? error) { error = null; return true; }
        public override IntPtr CreateElement(string factoryName, string? instanceName) => new(0x1001);
        public override void SetObjectStringProperty(IntPtr obj, string propertyName, string value) => StringProps[propertyName] = value;
        public override void SetObjectDoubleProperty(IntPtr obj, string propertyName, double value) => DoubleProps[propertyName] = value;
        public override void SetObjectBooleanProperty(IntPtr obj, string propertyName, bool value) => BoolProps[propertyName] = value;
        public override void SetObjectUIntProperty(IntPtr obj, string propertyName, uint value) => UIntProps[propertyName] = value;
        public override void SetObjectProperty(IntPtr obj, string propertyName, IntPtr valueObj) { }
        public override IntPtr GetObjectProperty(IntPtr obj, string propertyName) => IntPtr.Zero;
        public override int SetState(IntPtr element, int gstState) => 1;
        public override bool Seek(IntPtr element, double rate, long positionNs) { LastSeekNs = positionNs; return true; }
        public override bool QueryPosition(IntPtr element, out long positionNs) { positionNs = LastSeekNs; return true; }
        public override bool QueryDuration(IntPtr element, out long durationNs) { durationNs = 30_000_000_000L; return true; }
        public override IntPtr GetBus(IntPtr element) => new(0x2002);
        public override bool TryPopBusMessage(IntPtr bus, uint mask, out uint messageType, out int bufferingPercent) { messageType = 0; bufferingPercent = 100; return false; }
        public override void SetVideoOverlayWindowHandle(IntPtr overlay, nuint windowHandle) { }
        public override void UnrefObject(IntPtr obj) { }
    }

    sealed class FakeOhosMediaHostBridge : OhosMediaHostBridge
    {
        public readonly List<string> CreatedSlots = new();
        public readonly List<string> DestroyedSlots = new();

        public override void CreateVideoSurfaceSlot(string mediaTag, VideoStretch initialStretch) => CreatedSlots.Add(mediaTag);
        public override void DestroyVideoSurfaceSlot(string mediaTag) => DestroyedSlots.Add(mediaTag);
    }

    sealed class FakeOhosAVPlayerApi : OhosAVPlayerApi
    {
        public int DurationMs { get; set; }
        public int VideoW { get; set; }
        public int VideoH { get; set; }
        public IntPtr VideoSurface { get; private set; }
        public bool Prepared { get; private set; }
        public bool Released { get; private set; }
        public bool CallbacksRegistered { get; private set; }
        public int LastSpeedEnum { get; private set; }

        public override IntPtr Create() => new(0x3003);
        public override void SetCallbacks(IntPtr player, Action<int, int> onInfo, Action<int, string> onError) => CallbacksRegistered = true;
        public override void ClearCallbacks(IntPtr player) => CallbacksRegistered = false;
        public override int SetUrlSource(IntPtr player, string url) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SetVideoSurface(IntPtr player, IntPtr nativeWindow) { VideoSurface = nativeWindow; return OhosMediaInteropMath.AV_ERR_OK; }
        public override int Prepare(IntPtr player) { Prepared = true; return OhosMediaInteropMath.AV_ERR_OK; }
        public override int Play(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Pause(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Stop(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Reset(IntPtr player) { Prepared = false; return OhosMediaInteropMath.AV_ERR_OK; }
        public override int Seek(IntPtr player, int milliseconds, int seekMode) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SetVolume(IntPtr player, float leftVolume, float rightVolume) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SetPlaybackSpeed(IntPtr player, int speedEnum) { LastSpeedEnum = speedEnum; return OhosMediaInteropMath.AV_ERR_OK; }
        public override int SetLooping(IntPtr player, bool looping) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SelectTrack(IntPtr player, int trackIndex) => OhosMediaInteropMath.AV_ERR_OK;
        public override bool TryGetCurrentTime(IntPtr player, out int milliseconds) { milliseconds = 0; return true; }
        public override bool TryGetDuration(IntPtr player, out int milliseconds) { milliseconds = DurationMs; return DurationMs > 0; }
        public override bool TryGetVideoSize(IntPtr player, out int width, out int height) { width = VideoW; height = VideoH; return VideoW > 0 && VideoH > 0; }
        public override int Release(IntPtr player) { Released = true; return OhosMediaInteropMath.AV_ERR_OK; }
    }
}
