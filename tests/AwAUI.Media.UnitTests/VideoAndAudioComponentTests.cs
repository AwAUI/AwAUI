using System;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Media;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using Xunit;

namespace AwAUI.Media.UnitTests;

[Collection("MediaRegistry")]
public sealed class VideoAndAudioComponentTests : IDisposable
{
    public VideoAndAudioComponentTests() => MediaRegistry.Reset();
    public void Dispose() => MediaRegistry.Reset();

    static (HeadlessPlatform Platform, HeadlessWindow Window, UIHost Host) CreateHeadlessHost(Node rootNode, int width = 800, int height = 600)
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

    [Fact]
    public void Video_state_callback_reports_previous_and_current_state()
    {
        using var controller = new MediaController(MediaKind.Video);
        MediaStateChangedEventArgs? transition = null;
        var video = new Video
        {
            Backend = new HeadlessMediaBackend(),
            Controller = controller,
            Source = MediaSource.FromUri(new Uri("https://example.com/launch.mp4")),
            AutoPlay = false,
            OnStateChanged = e => transition = e,
        };
        var (_, _, host) = CreateHeadlessHost(video);
        using (host)
        {
            Assert.Equal(MediaPlaybackState.Ready, controller.State);
            controller.Play();
            Assert.NotNull(transition);
            Assert.Equal(MediaPlaybackState.Ready, transition.PreviousState);
            Assert.Equal(MediaPlaybackState.Playing, transition.CurrentState);
            Assert.Equal(controller.State, transition.CurrentState);
        }
    }

    [Fact]
    public async Task Video_component_mounts_native_slot_syncs_layout_and_supports_airspace_snapshot()
    {
        var backend = new HeadlessMediaBackend { DefaultDuration = TimeSpan.FromSeconds(120) };
        var controller = new MediaController(MediaKind.Video);
        var videoNode = new Video
        {
            Width = 640,
            Height = 360,
            Source = MediaSource.FromUri(new Uri("https://cdn.example.com/movie.mp4")),
            AutoPlay = true,
            Stretch = VideoStretch.UniformToFill,
            ShowControls = true,
            Controller = controller,
            Backend = backend,
        };

        var (platform, window, host) = CreateHeadlessHost(videoNode);
        using (host)
        using (controller)
        {
            host.RunFrame();

            var inst = Assert.Single(backend.CreatedInstances);
            Assert.Equal(MediaKind.Video, inst.Kind);
            Assert.Equal(MediaPlaybackState.Playing, controller.State);
            Assert.Equal(VideoStretch.UniformToFill, inst.Stretch);

            var slot = Assert.Single(window.NativeViewHostManager.Slots);
            Assert.Equal(inst.NativeHandle, slot.Handle);
            Assert.True(slot.LastLayout.HasValue);
            Assert.True(slot.LastLayout!.Value.IsVisible);
            // 非重叠底部控制条：视频槽位高度应小于总容器高度 360，避免 Airspace 遮挡
            Assert.True(slot.LastLayout.Value.Bounds.Height > 0 && slot.LastLayout.Value.Bounds.Height < 360);

            // Airspace 弹窗冻结快照：隐藏原生视频槽位
            inst.SimulatedSnapshot = new Bitmap(new PixelSize(4, 4), PixelFormat.Rgba8888);
            bool suspended = await controller.SuspendToSnapshotAsync();
            Assert.True(suspended);
            Assert.True(controller.IsFrozenToSnapshot);
            host.RunFrame();
            Assert.False(slot.LastLayout!.Value.IsVisible);

            // 恢复原生视频覆盖层
            controller.ResumeFromSnapshot();
            Assert.False(controller.IsFrozenToSnapshot);
            host.RunFrame();
            Assert.True(slot.LastLayout!.Value.IsVisible);
        }
    }

    [Fact]
    public void Audio_component_renders_controls_without_creating_native_view_slot()
    {
        var backend = new HeadlessMediaBackend { DefaultDuration = TimeSpan.FromSeconds(180) };
        var controller = new MediaController(MediaKind.Audio);
        var audioNode = new Audio
        {
            Source = MediaSource.FromUri(new Uri("https://cdn.example.com/podcast.mp3")),
            AutoPlay = true,
            Volume = 0.75,
            ShowControls = true,
            Title = "AwAUI Media Episode 1",
            Artist = "AwAUI Team",
            Controller = controller,
            Backend = backend,
        };

        var (platform, window, host) = CreateHeadlessHost(audioNode);
        using (host)
        using (controller)
        {
            host.RunFrame();

            var inst = Assert.Single(backend.CreatedInstances);
            Assert.Equal(MediaKind.Audio, inst.Kind);
            Assert.Equal(MediaPlaybackState.Playing, controller.State);
            Assert.Equal(0.75, inst.Volume, 2);
            // 纯音频不占用任何原生视图槽位
            Assert.Empty(window.NativeViewHostManager.Slots);
        }
    }

    [Fact]
    public void MediaControlsBar_formats_time_and_progress_accurately()
    {
        Assert.Equal("00:00", MediaControlsBar.FormatTime(TimeSpan.Zero));
        Assert.Equal("01:05", MediaControlsBar.FormatTime(TimeSpan.FromSeconds(65)));
        Assert.Equal("1:02:03", MediaControlsBar.FormatTime(new TimeSpan(1, 2, 3)));
        Assert.Equal(0.5, MediaControlsBar.ComputeProgress(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)), 3);
        Assert.Equal(0.0, MediaControlsBar.ComputeProgress(TimeSpan.FromSeconds(10), TimeSpan.Zero));
    }
}
