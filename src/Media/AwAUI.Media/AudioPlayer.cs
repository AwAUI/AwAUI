using System;
using System.Collections.Generic;

namespace AwAUI.Media;

/// <summary>
/// 独立于 UI 视觉树的轻量音频播放器（design/32 §2.3）：
/// 适用于背景音乐、交互音效、语音播报、播客等无需在界面挂载可见组件的场景。
/// 底层复用 <see cref="MediaController"/>（<see cref="MediaKind.Audio"/>）与当前平台注册的 <see cref="MediaBackend"/>。
/// </summary>
public sealed class AudioPlayer : IDisposable
{
    readonly MediaController _controller;

    public AudioPlayer(MediaCreationOptions? creationOptions = null, MediaBackend? backend = null)
    {
        var opts = creationOptions ?? new MediaCreationOptions
        {
            DetachPolicy = MediaDetachPolicy.ContinueInBackground,
            AudioSessionCategory = AudioSessionCategory.Playback,
        };
        _controller = new MediaController(MediaKind.Audio, opts);
        if (backend is not null) _controller.AttachBackend(backend);
    }

    /// <summary>底层共享控制器。</summary>
    public MediaController Controller => _controller;

    public MediaPlaybackState State => _controller.State;
    public MediaSource? Source => _controller.Source;
    public TimeSpan Position => _controller.Position;
    public TimeSpan Duration => _controller.Duration;
    public bool IsPlaying => _controller.IsPlaying;
    public double Volume { get => _controller.Volume; set => _controller.Volume = value; }
    public bool IsMuted { get => _controller.IsMuted; set => _controller.IsMuted = value; }
    public double PlaybackRate { get => _controller.PlaybackRate; set => _controller.PlaybackRate = value; }
    public bool IsLooping { get => _controller.IsLooping; set => _controller.IsLooping = value; }

    public event Action<MediaStateChangedEventArgs>? StateChanged
    {
        add => _controller.StateChanged += value;
        remove => _controller.StateChanged -= value;
    }

    public event Action<MediaPositionChangedEventArgs>? PositionChanged
    {
        add => _controller.PositionChanged += value;
        remove => _controller.PositionChanged -= value;
    }

    public event Action? Completed
    {
        add => _controller.Completed += value;
        remove => _controller.Completed -= value;
    }

    public event Action<MediaErrorEventArgs>? ErrorOccurred
    {
        add => _controller.ErrorOccurred += value;
        remove => _controller.ErrorOccurred -= value;
    }

    public void Open(MediaSource source) => _controller.Open(source);
    public void Open(Uri uri, IReadOnlyDictionary<string, string>? headers = null) => _controller.Open(uri, headers);
    public void OpenFile(string filePath) => _controller.OpenFile(filePath);
    public void Play() => _controller.Play();
    public void Pause() => _controller.Pause();
    public void Stop() => _controller.Stop();
    public void TogglePlayPause() => _controller.TogglePlayPause();
    public void Seek(TimeSpan position) => _controller.Seek(position);

    /// <summary>便捷方法：打开并立即开始播放音频源。</summary>
    public void Play(MediaSource source)
    {
        _controller.Open(source);
        _controller.Play();
    }

    public void Dispose() => _controller.Dispose();
}
