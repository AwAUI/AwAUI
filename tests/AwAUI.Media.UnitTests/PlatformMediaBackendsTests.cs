using System;
using System.Collections.Generic;
using System.IO;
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
using AwAUI.Media.Win32;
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
    public void MediaFoundation_uses_unescaped_local_paths_but_preserves_network_escaping()
    {
        string path = Path.Combine(Path.GetTempPath(), "中文 目录", "视频#%20.mp4");
        using var file = MediaDataSourceSession.Open(MediaSource.FromFile(path));
        using var uri = MediaDataSourceSession.Open(MediaSource.FromUri(new Uri("file:///C:/" + Uri.EscapeDataString("视频#%20.mp4"))));
        Assert.Equal(path, Win32MediaBackend.GetSource(file));
        Assert.Equal(@"C:\视频#%20.mp4", Win32MediaBackend.GetSource(uri));
        const string url = "https://example.org/%E4%B8%AD%20%23.mp4?key=%25";
        using var remote = MediaDataSourceSession.Open(MediaSource.FromUriString(url));
        Assert.Equal(url, Win32MediaBackend.GetSource(remote));
    }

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

    [Fact]
    public async Task HarmonyOS_local_file_uses_SetFdSource_and_manages_fd_lifecycle_across_switch_and_dispose()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-ohos-fd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string file1 = Path.Combine(tempDir, "tone1.wav");
        string file2 = Path.Combine(tempDir, "tone2.wav");
        byte[] wav1 = CreateSilentWavBytes(16000);
        byte[] wav2 = CreateSilentWavBytes(8000);
        File.WriteAllBytes(file1, wav1);
        File.WriteAllBytes(file2, wav2);

        try
        {
            var fakeBridge = new FakeOhosMediaHostBridge();
            var fakeApi = new FakeOhosAVPlayerApi { DurationMs = 5_000 };
            var backend = new OhosMediaBackend(fakeBridge, fakeApi);
            var events = new RecordingMediaEvents();

            var player = await backend.CreatePlayerAsync(MediaKind.Audio, null, new MediaCreationOptions(), events, CancellationToken.None);

            // 1. 打开本地文件应走 SetFdSource(fd, 0, length) 而非 SetUrlSource
            player.Open(MediaSource.FromFile(file1));
            Assert.Empty(fakeApi.UrlCalls);
            Assert.Single(fakeApi.FdCalls);
            var call1 = fakeApi.FdCalls[0];
            Assert.True(call1.Fd >= 0);
            Assert.Equal(0L, call1.Offset);
            Assert.Equal(wav1.LongLength, call1.Size);
            Assert.True(fakeApi.Prepared);
            Assert.Contains(MediaPlaybackState.Ready, events.States);

            // Prepare / Play / Pause 期间文件描述符保持有效
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(Path.GetFullPath(file1), call1.ResolvedPathDuringCall);
                Assert.Equal(Path.GetFullPath(file1), fakeApi.ResolvedPathAtLastPrepare);
            }

            player.Play();
            Assert.Contains(MediaPlaybackState.Playing, events.States);
            if (OperatingSystem.IsLinux())
                Assert.Equal(Path.GetFullPath(file1), fakeApi.ResolvedPathAtLastPlay);

            player.Pause();
            Assert.Contains(MediaPlaybackState.Paused, events.States);
            if (OperatingSystem.IsLinux())
                Assert.Equal(Path.GetFullPath(file1), fakeApi.ResolvedPathAtLastPause);

            // 2. 切换文件（支持 file:// URI）：Reset 期间旧 fd 仍有效，切源完成后旧 fd 已关闭且不泄漏
            player.Open(MediaSource.FromUri(new Uri(file2)));
            Assert.Empty(fakeApi.UrlCalls);
            Assert.Equal(2, fakeApi.FdCalls.Count);
            var call2 = fakeApi.FdCalls[1];
            Assert.True(call2.Fd >= 0);
            Assert.Equal(0L, call2.Offset);
            Assert.Equal(wav2.LongLength, call2.Size);
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(Path.GetFullPath(file1), fakeApi.ResolvedPathAtLastReset);
                Assert.Equal(Path.GetFullPath(file2), call2.ResolvedPathDuringCall);
                Assert.False(HasOpenProcFdForPath(file1));
                Assert.True(HasOpenProcFdForPath(file2));
            }

            // 3. 释放播放器：Release 期间 fd 仍有效，Release 完成后关闭 fd
            player.Dispose();
            Assert.True(fakeApi.Released);
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(Path.GetFullPath(file2), fakeApi.ResolvedPathAtRelease);
                Assert.False(HasOpenProcFdForPath(file2));
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task HarmonyOS_stream_source_uses_SetFdSource_and_cleans_up_temp_file_on_dispose()
    {
        byte[] wav = CreateSilentWavBytes(4000);
        var fakeApi = new FakeOhosAVPlayerApi { DurationMs = 1_000 };
        var backend = new OhosMediaBackend(new FakeOhosMediaHostBridge(), fakeApi);
        var events = new RecordingMediaEvents();

        string? tempPathDuringSetFd = null;
        using (var player = await backend.CreatePlayerAsync(MediaKind.Audio, null, new MediaCreationOptions(), events, CancellationToken.None))
        {
            using var ms = new MemoryStream(wav);
            player.Open(MediaSource.FromStream(ms, "audio/wav", "clip.wav"));
            Assert.Empty(fakeApi.UrlCalls);
            var call = Assert.Single(fakeApi.FdCalls);
            Assert.Equal(0L, call.Offset);
            Assert.Equal(wav.LongLength, call.Size);
            tempPathDuringSetFd = call.ResolvedPathDuringCall;
            if (OperatingSystem.IsLinux())
            {
                Assert.NotNull(tempPathDuringSetFd);
                Assert.True(File.Exists(tempPathDuringSetFd));
            }
        }

        if (OperatingSystem.IsLinux() && tempPathDuringSetFd is not null)
        {
            Assert.False(HasOpenProcFdForPath(tempPathDuringSetFd));
            Assert.False(File.Exists(tempPathDuringSetFd));
        }
    }

    [Fact]
    public async Task HarmonyOS_local_file_open_errors_report_InvalidSource_and_close_fd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-ohos-fd-err-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string missingFile = Path.Combine(tempDir, "does-not-exist.wav");
        string existingFile = Path.Combine(tempDir, "existing.wav");
        File.WriteAllBytes(existingFile, CreateSilentWavBytes(1024));

        try
        {
            var fakeApi = new FakeOhosAVPlayerApi();
            var backend = new OhosMediaBackend(new FakeOhosMediaHostBridge(), fakeApi);
            var events = new RecordingMediaEvents();

            using var player = await backend.CreatePlayerAsync(MediaKind.Video, null, new MediaCreationOptions(), events, CancellationToken.None);
            string mediaTag = player.NativeHandle.Tag!;

            // 1. 不存在的本地文件：直接报 InvalidSource，不调用原生 SetFDSource / SetURLSource / Prepare
            player.Open(MediaSource.FromFile(missingFile));
            Assert.Empty(fakeApi.UrlCalls);
            Assert.Empty(fakeApi.FdCalls);
            Assert.False(fakeApi.Prepared);
            Assert.Equal(MediaErrorCode.InvalidSource, events.LastErrorCode);

            // 2. SetFDSource 返回非 0 错误码：关闭 fd、报 InvalidSource，后续表面就绪也不应误触发 Prepare
            fakeApi.SetFdSourceResult = OhosMediaInteropMath.AV_ERR_INVALID_VAL;
            player.Open(MediaSource.FromFile(existingFile));
            Assert.Single(fakeApi.FdCalls);
            Assert.False(fakeApi.Prepared);
            Assert.Equal(MediaErrorCode.InvalidSource, events.LastErrorCode);
            Assert.Contains("OH_AVPlayer_SetFDSource", events.LastErrorMessage, StringComparison.Ordinal);
            if (OperatingSystem.IsLinux())
                Assert.False(HasOpenProcFdForPath(existingFile));

            backend.NotifyVideoSurfaceReady(mediaTag, new IntPtr(0x7F005678));
            Assert.False(fakeApi.Prepared);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HarmonyOS_delayed_initialized_callback_does_not_regress_ready_or_block_play(bool delayedInitialized)
    {
        var fakeApi = new FakeOhosAVPlayerApi { EmitInitializedDuringSetSource = !delayedInitialized };
        MediaRegistry.RegisterDefault(new OhosMediaBackend(new FakeOhosMediaHostBridge(), fakeApi));

        using var controller = new MediaController(MediaKind.Audio);
        var transitions = new List<MediaPlaybackState>();
        controller.StateChanged += e => transitions.Add(e.CurrentState);

        controller.Open(MediaSource.FromUri(new Uri("test://local/silent")));
        if (delayedInitialized)
            fakeApi.SendStateChange(OhosMediaInteropMath.AV_INITIALIZED);
        fakeApi.SendStateChange(OhosMediaInteropMath.AV_PREPARED);

        Assert.Equal(MediaPlaybackState.Ready, controller.State);

        controller.Play();
        Assert.Equal(MediaPlaybackState.Playing, controller.State);
        Assert.Equal(1, fakeApi.PlayCallCount);
        Assert.Equal(
            new[] { MediaPlaybackState.Opening, MediaPlaybackState.Ready, MediaPlaybackState.Playing },
            transitions);

        controller.Pause();
        Assert.Equal(MediaPlaybackState.Paused, controller.State);
        Assert.Equal(1, fakeApi.PauseCallCount);
    }

    [Fact]
    public void HarmonyOS_source_switch_reinitializes_cleanly_despite_delayed_idle_and_initialized_callbacks()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-ohos-sm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string file1 = Path.Combine(tempDir, "first.wav");
        string file2 = Path.Combine(tempDir, "second.wav");
        File.WriteAllBytes(file1, CreateSilentWavBytes(4000));
        File.WriteAllBytes(file2, CreateSilentWavBytes(6000));

        try
        {
            var fakeApi = new FakeOhosAVPlayerApi();
            MediaRegistry.RegisterDefault(new OhosMediaBackend(new FakeOhosMediaHostBridge(), fakeApi));

            using var controller = new MediaController(MediaKind.Audio);
            var transitions = new List<MediaPlaybackState>();
            controller.StateChanged += e => transitions.Add(e.CurrentState);

            // 第一首：本地文件 + 迟到的 Reset(AV_IDLE) / SetFDSource(AV_INITIALIZED) + AV_PREPARED 后置时长更新
            controller.OpenFile(file1);
            fakeApi.SendStateChange(OhosMediaInteropMath.AV_IDLE);
            fakeApi.SendStateChange(OhosMediaInteropMath.AV_INITIALIZED);
            fakeApi.DurationMs = 5_000;
            fakeApi.SendStateChange(OhosMediaInteropMath.AV_PREPARED);

            Assert.Equal(MediaPlaybackState.Ready, controller.State);
            Assert.Equal(TimeSpan.FromSeconds(5), controller.Duration);
            controller.Play();
            Assert.Equal(MediaPlaybackState.Playing, controller.State);
            Assert.Equal(1, fakeApi.PlayCallCount);

            // 切源到第二首：允许重新进入 Opening -> Ready，同样免疫迟到的 AV_IDLE / AV_INITIALIZED
            fakeApi.DurationMs = 8_000;
            controller.OpenFile(file2);
            fakeApi.SendStateChange(OhosMediaInteropMath.AV_IDLE);
            fakeApi.SendStateChange(OhosMediaInteropMath.AV_INITIALIZED);
            fakeApi.SendStateChange(OhosMediaInteropMath.AV_PREPARED);

            Assert.Equal(MediaPlaybackState.Ready, controller.State);
            Assert.Equal(TimeSpan.FromSeconds(8), controller.Duration);
            controller.Play();
            Assert.Equal(MediaPlaybackState.Playing, controller.State);
            Assert.Equal(2, fakeApi.PlayCallCount);
            Assert.Equal(2, fakeApi.FdCalls.Count);
            Assert.Empty(fakeApi.UrlCalls);
            Assert.Equal(
                new[]
                {
                    MediaPlaybackState.Opening,
                    MediaPlaybackState.Ready,
                    MediaPlaybackState.Playing,
                    MediaPlaybackState.Opening,
                    MediaPlaybackState.Ready,
                    MediaPlaybackState.Playing,
                },
                transitions);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    static byte[] CreateSilentWavBytes(int pcmByteLength)
    {
        using var ms = new MemoryStream(44 + pcmByteLength);
        using (var writer = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + pcmByteLength);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(16000);
            writer.Write(32000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(pcmByteLength);
            writer.Write(new byte[pcmByteLength]);
        }
        return ms.ToArray();
    }

    static string? TryResolveProcFdPath(int fd)
    {
        if (!OperatingSystem.IsLinux() || fd < 0) return null;
        try
        {
            var target = File.ResolveLinkTarget($"/proc/self/fd/{fd}", returnFinalTarget: false);
            return target?.FullName;
        }
        catch
        {
            return null;
        }
    }

    static bool HasOpenProcFdForPath(string filePath)
    {
        if (!OperatingSystem.IsLinux()) return false;
        string full = Path.GetFullPath(filePath);
        foreach (string entry in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
        {
            try
            {
                var target = File.ResolveLinkTarget(entry, returnFinalTarget: false);
                if (target is not null && string.Equals(target.FullName, full, StringComparison.Ordinal))
                    return true;
            }
            catch
            {
                // 枚举过程中其它线程关闭的 fd 可忽略
            }
        }
        return false;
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
        public MediaErrorCode LastErrorCode { get; private set; }
        public string LastErrorMessage { get; private set; } = string.Empty;

        public void OnStateChanged(MediaPlaybackState state) => States.Add(state);
        public void OnPositionChanged(TimeSpan position, TimeSpan duration) { LastPosition = position; LastDuration = duration; }
        public void OnDurationChanged(TimeSpan duration) => LastDuration = duration;
        public void OnBufferingChanged(bool isBuffering, double progress) { }
        public void OnVideoSizeChanged(MediaVideoSize size) => LastVideoSize = size;
        public void OnTracksChanged(IReadOnlyList<MediaTrack> tracks) { }
        public void OnCompleted() => CompletedCalled = true;
        public void OnError(MediaErrorCode code, string message, Exception? exception = null)
        {
            LastErrorCode = code;
            LastErrorMessage = message;
        }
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

    sealed record OhosFdSourceCall(int Fd, long Offset, long Size, string? ResolvedPathDuringCall);

    sealed class FakeOhosAVPlayerApi : OhosAVPlayerApi
    {
        int _lastFd = -1;
        Action<int, int>? _onInfo;

        public int DurationMs { get; set; }
        public int VideoW { get; set; }
        public int VideoH { get; set; }
        public int SetFdSourceResult { get; set; } = OhosMediaInteropMath.AV_ERR_OK;
        public bool EmitInitializedDuringSetSource { get; set; }
        public readonly List<string> UrlCalls = new();
        public readonly List<OhosFdSourceCall> FdCalls = new();
        public int PlayCallCount { get; private set; }
        public int PauseCallCount { get; private set; }
        public string? ResolvedPathAtLastPrepare { get; private set; }
        public string? ResolvedPathAtLastPlay { get; private set; }
        public string? ResolvedPathAtLastPause { get; private set; }
        public string? ResolvedPathAtLastReset { get; private set; }
        public string? ResolvedPathAtRelease { get; private set; }
        public IntPtr VideoSurface { get; private set; }
        public bool Prepared { get; private set; }
        public bool Released { get; private set; }
        public bool CallbacksRegistered { get; private set; }
        public int LastSpeedEnum { get; private set; }

        public void SendStateChange(int ohosState) =>
            _onInfo?.Invoke(OhosMediaInteropMath.AV_INFO_TYPE_STATE_CHANGE, ohosState);

        public override IntPtr Create() => new(0x3003);
        public override void SetCallbacks(IntPtr player, Action<int, int> onInfo, Action<int, string> onError)
        {
            _onInfo = onInfo;
            CallbacksRegistered = true;
        }
        public override void ClearCallbacks(IntPtr player)
        {
            _onInfo = null;
            CallbacksRegistered = false;
        }
        public override int SetUrlSource(IntPtr player, string url)
        {
            _lastFd = -1;
            UrlCalls.Add(url);
            if (EmitInitializedDuringSetSource)
                SendStateChange(OhosMediaInteropMath.AV_INITIALIZED);
            return OhosMediaInteropMath.AV_ERR_OK;
        }
        public override int SetFdSource(IntPtr player, int fd, long offset, long size)
        {
            _lastFd = fd;
            FdCalls.Add(new OhosFdSourceCall(fd, offset, size, TryResolveProcFdPath(fd)));
            if (SetFdSourceResult == OhosMediaInteropMath.AV_ERR_OK && EmitInitializedDuringSetSource)
                SendStateChange(OhosMediaInteropMath.AV_INITIALIZED);
            return SetFdSourceResult;
        }
        public override int SetVideoSurface(IntPtr player, IntPtr nativeWindow) { VideoSurface = nativeWindow; return OhosMediaInteropMath.AV_ERR_OK; }
        public override int Prepare(IntPtr player)
        {
            ResolvedPathAtLastPrepare = TryResolveProcFdPath(_lastFd);
            Prepared = true;
            return OhosMediaInteropMath.AV_ERR_OK;
        }
        public override int Play(IntPtr player)
        {
            PlayCallCount++;
            ResolvedPathAtLastPlay = TryResolveProcFdPath(_lastFd);
            return OhosMediaInteropMath.AV_ERR_OK;
        }
        public override int Pause(IntPtr player)
        {
            PauseCallCount++;
            ResolvedPathAtLastPause = TryResolveProcFdPath(_lastFd);
            return OhosMediaInteropMath.AV_ERR_OK;
        }
        public override int Stop(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Reset(IntPtr player)
        {
            ResolvedPathAtLastReset = TryResolveProcFdPath(_lastFd);
            Prepared = false;
            return OhosMediaInteropMath.AV_ERR_OK;
        }
        public override int Seek(IntPtr player, int milliseconds, int seekMode) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SetVolume(IntPtr player, float leftVolume, float rightVolume) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SetPlaybackSpeed(IntPtr player, int speedEnum) { LastSpeedEnum = speedEnum; return OhosMediaInteropMath.AV_ERR_OK; }
        public override int SetLooping(IntPtr player, bool looping) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SelectTrack(IntPtr player, int trackIndex) => OhosMediaInteropMath.AV_ERR_OK;
        public override bool TryGetCurrentTime(IntPtr player, out int milliseconds) { milliseconds = 0; return true; }
        public override bool TryGetDuration(IntPtr player, out int milliseconds) { milliseconds = DurationMs; return DurationMs > 0; }
        public override bool TryGetVideoSize(IntPtr player, out int width, out int height) { width = VideoW; height = VideoH; return VideoW > 0 && VideoH > 0; }
        public override int Release(IntPtr player)
        {
            ResolvedPathAtRelease = TryResolveProcFdPath(_lastFd);
            Released = true;
            return OhosMediaInteropMath.AV_ERR_OK;
        }
    }
}
