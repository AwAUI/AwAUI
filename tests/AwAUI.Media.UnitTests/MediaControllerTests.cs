using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Media;
using Xunit;

namespace AwAUI.Media.UnitTests;

[CollectionDefinition("MediaRegistry", DisableParallelization = true)]
public sealed class MediaRegistryCollection { }

[Collection("MediaRegistry")]
public sealed class MediaControllerTests : IDisposable
{
    public MediaControllerTests() => MediaRegistry.Reset();

    public void Dispose() => MediaRegistry.Reset();

    [Fact]
    public void MediaSource_validates_uri_length_and_guesses_mime_extensions()
    {
        string tooLong = "https://example.com/" + new string('a', MediaSource.MaxUriLength);
        Assert.Throws<ArgumentException>(() => MediaSource.FromUri(new Uri(tooLong)));
        Assert.Throws<ArgumentException>(() => MediaSource.FromUriString("   "));

        Assert.Equal(".mp4", MediaSource.GuessExtensionFromMimeType("video/mp4"));
        Assert.Equal(".mp3", MediaSource.GuessExtensionFromMimeType("audio/mpeg; charset=utf-8"));
        Assert.Equal(".m3u8", MediaSource.GuessExtensionFromMimeType("application/vnd.apple.mpegurl"));
        Assert.Equal(".ogg", MediaSource.GuessExtensionFromMimeType("audio/opus"));
    }

    [Fact]
    public void MediaSource_from_stream_materializes_to_temp_file()
    {
        byte[] data = new byte[] { 0x49, 0x44, 0x33, 0x04, 0x00 };
        using var ms = new MemoryStream(data);
        var src = MediaSource.FromStream(ms, "audio/mpeg", "sample");
        string uri = src.MaterializeToUriString(out var tempPath);
        try
        {
            Assert.NotNull(tempPath);
            Assert.EndsWith(".mp3", tempPath!, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("file://", uri, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(data, File.ReadAllBytes(tempPath!));
        }
        finally
        {
            if (tempPath is not null && File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task AudioPlayer_plays_headlessly_and_coalesces_commands_during_async_init()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new HeadlessMediaBackend
        {
            CreationGate = gate,
            DefaultDuration = TimeSpan.FromSeconds(30),
        };
        MediaRegistry.RegisterDefault(backend);

        using var audio = new AudioPlayer();
        audio.Volume = 1.8;          // clamped to 1.0
        audio.PlaybackRate = 10.0;   // clamped to 4.0
        audio.IsLooping = false;

        audio.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/song.mp3")));
        audio.Seek(TimeSpan.FromSeconds(5));
        audio.Seek(TimeSpan.FromSeconds(10)); // coalesced: only 10s should be replayed
        audio.Play();

        Assert.Equal(1.0, audio.Volume);
        Assert.Equal(4.0, audio.PlaybackRate);

        gate.SetResult(true);
        await Task.Delay(30);

        var inst = Assert.Single(backend.CreatedInstances);
        Assert.Equal(MediaKind.Audio, inst.Kind);
        Assert.True(inst.NativeHandle.IsEmpty);
        Assert.Equal(MediaPlaybackState.Playing, audio.State);
        Assert.Equal(TimeSpan.FromSeconds(10), audio.Position);
        Assert.Equal(TimeSpan.FromSeconds(30), audio.Duration);

        bool completed = false;
        audio.Completed += () => completed = true;

        // 4x rate * 5s wall time = 20s playback => reaches 30s duration
        inst.Advance(TimeSpan.FromSeconds(5));
        Assert.True(completed);
        Assert.Equal(MediaPlaybackState.Completed, audio.State);
    }

    [Fact]
    public void Looping_wraps_position_without_completing()
    {
        var backend = new HeadlessMediaBackend { DefaultDuration = TimeSpan.FromSeconds(10) };
        using var audio = new AudioPlayer(backend: backend);
        bool completed = false;
        audio.Completed += () => completed = true;
        audio.IsLooping = true;
        audio.Play(MediaSource.FromUri(new Uri("https://cdn.example.com/loop.wav")));

        var inst = Assert.Single(backend.CreatedInstances);
        inst.Advance(TimeSpan.FromSeconds(12));

        Assert.False(completed);
        Assert.Equal(MediaPlaybackState.Playing, audio.State);
        Assert.Equal(TimeSpan.FromSeconds(2), audio.Position);
    }

    [Fact]
    public void Missing_backend_transitions_controller_to_error_state()
    {
        using var audio = new AudioPlayer();
        MediaErrorEventArgs? received = null;
        audio.ErrorOccurred += e => received = e;

        audio.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/test.mp3")));

        Assert.Equal(MediaPlaybackState.Error, audio.State);
        Assert.NotNull(received);
        Assert.Equal(MediaErrorCode.BackendNotRegistered, received!.Code);
    }

    [Fact]
    public void Track_selection_and_buffering_events_propagate_cleanly()
    {
        var backend = new HeadlessMediaBackend();
        using var ctrl = new MediaController(MediaKind.Audio);
        ctrl.AttachBackend(backend);
        ctrl.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/multi.m3u8")));
        ctrl.Play();

        var inst = Assert.Single(backend.CreatedInstances);
        var tracks = new[]
        {
            new MediaTrack("a0", MediaTrackKind.Audio, "English", "en", true),
            new MediaTrack("a1", MediaTrackKind.Audio, "Chinese", "zh", false),
        };
        inst.SimulateTracks(tracks);
        Assert.Equal(2, ctrl.Tracks.Count);

        ctrl.SelectTrack(tracks[1]);
        Assert.Equal(tracks[1], inst.SelectedTrack);

        inst.SimulateBuffering(true, 0.45);
        Assert.True(ctrl.IsBuffering);
        Assert.Equal(0.45, ctrl.BufferingProgress, 2);
        Assert.Equal(MediaPlaybackState.Buffering, ctrl.State);

        inst.SimulateBuffering(false, 1.0);
        Assert.False(ctrl.IsBuffering);
        Assert.Equal(MediaPlaybackState.Playing, ctrl.State);
    }

    [Fact]
    public void MediaSource_FromUriString_distinguishes_uris_from_unix_and_windows_paths()
    {
        var web = MediaSource.FromUriString("https://cdn.example.com/clip.mp4");
        Assert.Equal(MediaSourceKind.Uri, web.Kind);

        var fileUri = MediaSource.FromUriString("file:///tmp/demo.mp3");
        Assert.Equal(MediaSourceKind.Uri, fileUri.Kind);

        var unixPath = MediaSource.FromUriString("/tmp/demo.mp3");
        Assert.Equal(MediaSourceKind.File, unixPath.Kind);

        var relPath = MediaSource.FromUriString("assets/click.wav");
        Assert.Equal(MediaSourceKind.File, relPath.Kind);
    }

    [Fact]
    public void Open_new_source_clears_stale_tracks_buffering_and_stop_seek_play_works()
    {
        var backend = new HeadlessMediaBackend { DefaultDuration = TimeSpan.FromSeconds(100) };
        using var ctrl = new MediaController(MediaKind.Audio);
        ctrl.AttachBackend(backend);
        ctrl.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/a.mp3")));
        ctrl.Play();

        var inst = Assert.Single(backend.CreatedInstances);
        inst.SimulateTracks(new[] { new MediaTrack("t0", MediaTrackKind.Audio, "Main") });
        inst.SimulateBuffering(true, 0.25);
        Assert.Single(ctrl.Tracks);
        Assert.True(ctrl.IsBuffering);

        // 切源应清空上一首的轨道与缓冲状态
        ctrl.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/b.mp3")));
        Assert.Empty(ctrl.Tracks);
        Assert.False(ctrl.IsBuffering);
        Assert.Equal(0.0, ctrl.BufferingProgress);

        // Stop -> Seek -> Play 应在 Play 前冲刷挂起的 Seek
        ctrl.Play();
        ctrl.Stop();
        ctrl.Seek(TimeSpan.FromSeconds(25));
        ctrl.Play();
        Assert.Equal(MediaPlaybackState.Playing, ctrl.State);
        Assert.Equal(TimeSpan.FromSeconds(25), ctrl.Position);
    }

    [Fact]
    public void Position_deduplication_and_controls_time_formatting_handle_edge_values()
    {
        var backend = new HeadlessMediaBackend { DefaultDuration = TimeSpan.FromSeconds(100) };
        using var ctrl = new MediaController(MediaKind.Audio);
        int posEvents = 0;
        ctrl.PositionChanged += _ => posEvents++;
        ctrl.AttachBackend(backend);
        ctrl.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/perf.mp3")));
        ctrl.Play();

        // 连续推送相同时间戳时控制器应去重，避免无效事件与 UI 重建
        var events = (IMediaPlayerEvents)ctrl;
        events.OnPositionChanged(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(100));
        events.OnPositionChanged(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(100));
        events.OnPositionChanged(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(100));
        Assert.Equal(1, posEvents);

        Assert.Equal("00:00", MediaControlsBar.FormatTime(TimeSpan.FromSeconds(-5)));
        Assert.Equal("09:05", MediaControlsBar.FormatTime(new TimeSpan(0, 9, 5)));
        Assert.Equal("12:34:56", MediaControlsBar.FormatTime(new TimeSpan(12, 34, 56)));
        Assert.Equal(250, MediaControlsBar.ComputeProgressPermille(TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(100)));
    }

    [Fact]
    public void Stale_opening_callback_after_ready_is_ignored_while_reopen_transitions_normally()
    {
        var backend = new HeadlessMediaBackend { DefaultDuration = TimeSpan.FromSeconds(10) };
        using var ctrl = new MediaController(MediaKind.Audio);
        var states = new List<MediaPlaybackState>();
        ctrl.StateChanged += e => states.Add(e.CurrentState);
        ctrl.AttachBackend(backend);

        ctrl.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/one.mp3")));
        Assert.Equal(MediaPlaybackState.Ready, ctrl.State);

        // 模拟底层在 Ready 后迟到的 Opening 状态通知：不得回退到 Opening
        ((IMediaPlayerEvents)ctrl).OnStateChanged(MediaPlaybackState.Opening);
        Assert.Equal(MediaPlaybackState.Ready, ctrl.State);

        ctrl.Play();
        Assert.Equal(MediaPlaybackState.Playing, ctrl.State);

        // Playing 期间同样忽略迟到的 Opening
        ((IMediaPlayerEvents)ctrl).OnStateChanged(MediaPlaybackState.Opening);
        Assert.Equal(MediaPlaybackState.Playing, ctrl.State);

        // 主动切换新源仍应正常走 Opening -> Ready
        ctrl.Open(MediaSource.FromUri(new Uri("https://cdn.example.com/two.mp3")));
        Assert.Equal(MediaPlaybackState.Ready, ctrl.State);
        Assert.Equal(
            new[]
            {
                MediaPlaybackState.Opening,
                MediaPlaybackState.Ready,
                MediaPlaybackState.Playing,
                MediaPlaybackState.Opening,
                MediaPlaybackState.Ready,
            },
            states);
    }
}
