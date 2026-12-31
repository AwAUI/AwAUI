using System;
using System.Collections.Generic;

namespace AwAUI.Media;

/// <summary>媒体实例类型：视频（含原生视觉画面与音频）或纯音频（无需原生视图宿主）。</summary>
public enum MediaKind
{
    Video,
    Audio,
}

/// <summary>视频画面呈现模式（design/32，D59；#339）。</summary>
public enum MediaPresentationMode
{
    /// <summary>主路径：原生视频表面经 <see cref="UI.NativeViewHost"/> 叠加在自绘表面之上（硬件零拷贝解码）。</summary>
    NativeOverlay,

    /// <summary>软件/无头路径：纯音频无画面或软件帧位图呈现。</summary>
    HeadlessOrSoftware,

    /// <summary>
    /// 自绘合成管线模式（#339）：视频帧通过 <see cref="Graphics.Interop.GpuSurface"/> 与 <see cref="UI.GpuViewport"/>
    /// 进入 AwAUI 自绘合成管线，支持视频上方叠加任意 UI 元素、CSS <c>z-index</c>、圆角裁剪、透明度与变换（同时支持软件渲染与 GPU 渲染）。
    /// </summary>
    Composited,
}

/// <summary>媒体后端能力位掩码。</summary>
[Flags]
public enum MediaCapabilities
{
    None = 0,
    Video = 1 << 0,
    Audio = 1 << 1,
    Seek = 1 << 2,
    PlaybackRate = 1 << 3,
    Loop = 1 << 4,
    NetworkStreaming = 1 << 5,
    CustomHttpHeaders = 1 << 6,
    TrackSelection = 1 << 7,
    SnapshotCapture = 1 << 8,
    HardwareAcceleration = 1 << 9,
    AudioSessionControl = 1 << 10,
    CustomDataSource = 1 << 11,
    /// <summary>支持将解码后的视频帧输出到 <see cref="Graphics.Interop.GpuSurface"/> 参与自绘合成（含软件路径，#339）。</summary>
    CompositedFrames = 1 << 12,
    /// <summary>支持将视频帧以零拷贝外部 GPU 纹理（如 IOSurface / DXGI 共享纹理 / DMA-BUF）提交到 <see cref="Graphics.Interop.GpuSurface"/>。</summary>
    GpuZeroCopyFrames = 1 << 13,
}

/// <summary>媒体播放器生命周期与播放状态机（design/32 §2.2）。</summary>
public enum MediaPlaybackState
{
    Idle,
    Opening,
    Ready,
    Playing,
    Paused,
    Buffering,
    Stopped,
    Completed,
    Error,
    Disposed,
}

/// <summary>结构化媒体错误码。</summary>
public enum MediaErrorCode
{
    None,
    BackendNotRegistered,
    NativeHostUnsupported,
    LibraryLoadFailed,
    InvalidSource,
    NetworkError,
    DecodeError,
    UnsupportedFormat,
    Cancelled,
    InternalError,
}

/// <summary>视频画面在容器内的缩放/填充模式。</summary>
public enum VideoStretch
{
    /// <summary>保持宽高比完整显示（信箱留黑，对应 CSS <c>object-fit: contain</c>）。</summary>
    Uniform,

    /// <summary>保持宽高比铺满容器并裁剪多余部分（对应 CSS <c>object-fit: cover</c>）。</summary>
    UniformToFill,

    /// <summary>拉伸铺满容器，不保持宽高比（对应 CSS <c>object-fit: fill</c>）。</summary>
    Fill,

    /// <summary>按原始像素尺寸居中显示（对应 CSS <c>object-fit: none</c>）。</summary>
    None,
}

/// <summary>元素从视觉树卸载时的处理策略。</summary>
public enum MediaDetachPolicy
{
    /// <summary>卸载时暂停并释放底层原生播放器（默认）。</summary>
    DisposeOnDetach,

    /// <summary>卸载时暂停播放但保留底层实例，重新挂载时恢复进度。</summary>
    PauseAndKeepAlive,

    /// <summary>卸载时继续播放（适合后台音频或跨页音频持久化）。</summary>
    ContinueInBackground,
}

/// <summary>移动端与系统音频会话类别（主要影响 iOS <c>AVAudioSession</c> 与 Android <c>AudioAttributes</c>）。</summary>
public enum AudioSessionCategory
{
    /// <summary>主媒体播放（默认）：遵循媒体音量、可请求音频焦点、支持静音键下播放。</summary>
    Playback,

    /// <summary>环境/提示音效：与其它应用音频混音、遵循静音开关。</summary>
    Ambient,

    /// <summary>独占环境音：遵循静音开关并暂停其它应用音频。</summary>
    SoloAmbient,
}

/// <summary>媒体轨道类型。</summary>
public enum MediaTrackKind
{
    Unknown,
    Video,
    Audio,
    Subtitle,
}

/// <summary>媒体实例创建期配置（在实例创建开始后冻结）。</summary>
public sealed class MediaCreationOptions
{
    /// <summary>元素从视觉树卸载时的生命周期策略。</summary>
    public MediaDetachPolicy DetachPolicy { get; set; } = MediaDetachPolicy.DisposeOnDetach;

    /// <summary>音频会话类别（默认 <see cref="AudioSessionCategory.Playback"/>）。</summary>
    public AudioSessionCategory AudioSessionCategory { get; set; } = AudioSessionCategory.Playback;

    /// <summary>是否允许硬件加速解码（默认 true）。</summary>
    public bool PreferHardwareDecoding { get; set; } = true;

    /// <summary>是否在系统支持时允许与其它应用混音（默认 false）。</summary>
    public bool MixWithOthers { get; set; }

    /// <summary>视频画面呈现模式（默认 <see cref="MediaPresentationMode.NativeOverlay"/>；设为 <see cref="MediaPresentationMode.Composited"/> 进入自绘合成管线）。</summary>
    public MediaPresentationMode PresentationMode { get; set; } = MediaPresentationMode.NativeOverlay;

    /// <summary>内部深拷贝快照，防止创建开始后外部继续修改导致竞态。</summary>
    internal MediaCreationOptions Clone() => new()
    {
        DetachPolicy = DetachPolicy,
        AudioSessionCategory = AudioSessionCategory,
        PreferHardwareDecoding = PreferHardwareDecoding,
        MixWithOthers = MixWithOthers,
        PresentationMode = PresentationMode,
    };
}

/// <summary>单条音轨/视频轨/字幕轨描述。</summary>
public sealed class MediaTrack : IEquatable<MediaTrack>
{
    public MediaTrack(
        string id,
        MediaTrackKind kind,
        string? label = null,
        string? language = null,
        bool isSelected = false)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Track id cannot be empty.", nameof(id));
        Id = id;
        Kind = kind;
        Label = label ?? id;
        Language = language ?? string.Empty;
        IsSelected = isSelected;
    }

    public string Id { get; }
    public MediaTrackKind Kind { get; }
    public string Label { get; }
    public string Language { get; }
    public bool IsSelected { get; }

    public MediaTrack WithSelected(bool selected) =>
        selected == IsSelected ? this : new MediaTrack(Id, Kind, Label, Language, selected);

    public bool Equals(MediaTrack? other) =>
        other is not null
        && string.Equals(Id, other.Id, StringComparison.Ordinal)
        && Kind == other.Kind;

    public override bool Equals(object? obj) => Equals(obj as MediaTrack);

    public override int GetHashCode() =>
        unchecked((StringComparer.Ordinal.GetHashCode(Id) * 397) ^ (int)Kind);
}

/// <summary>视频自然像素尺寸。</summary>
public readonly struct MediaVideoSize : IEquatable<MediaVideoSize>
{
    public MediaVideoSize(int width, int height)
    {
        Width = width > 0 ? width : 0;
        Height = height > 0 ? height : 0;
    }

    public int Width { get; }
    public int Height { get; }

    public static MediaVideoSize Empty => default;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Equals(MediaVideoSize other) => Width == other.Width && Height == other.Height;
    public override bool Equals(object? obj) => obj is MediaVideoSize other && Equals(other);
    public override int GetHashCode() => unchecked((Width * 397) ^ Height);
    public static bool operator ==(MediaVideoSize left, MediaVideoSize right) => left.Equals(right);
    public static bool operator !=(MediaVideoSize left, MediaVideoSize right) => !left.Equals(right);
    public override string ToString() => $"{Width}x{Height}";
}

public sealed class MediaStateChangedEventArgs : EventArgs
{
    public MediaStateChangedEventArgs(MediaPlaybackState previousState, MediaPlaybackState currentState)
    {
        PreviousState = previousState;
        CurrentState = currentState;
    }

    public MediaPlaybackState PreviousState { get; }
    public MediaPlaybackState CurrentState { get; }
}

public sealed class MediaPositionChangedEventArgs : EventArgs
{
    public MediaPositionChangedEventArgs(TimeSpan position, TimeSpan duration)
    {
        Position = position;
        Duration = duration;
    }

    public TimeSpan Position { get; }
    public TimeSpan Duration { get; }
}

public sealed class MediaBufferingChangedEventArgs : EventArgs
{
    public MediaBufferingChangedEventArgs(bool isBuffering, double progress)
    {
        IsBuffering = isBuffering;
        Progress = Math.Max(0.0, Math.Min(1.0, double.IsNaN(progress) ? 0.0 : progress));
    }

    public bool IsBuffering { get; }

    /// <summary>缓冲进度（0.0 ~ 1.0）。</summary>
    public double Progress { get; }
}

public sealed class MediaErrorEventArgs : EventArgs
{
    public MediaErrorEventArgs(MediaErrorCode code, string message, Exception? exception = null)
    {
        Code = code;
        Message = message ?? string.Empty;
        Exception = exception;
    }

    public MediaErrorCode Code { get; }
    public string Message { get; }
    public Exception? Exception { get; }
}

public sealed class MediaTracksChangedEventArgs : EventArgs
{
    public MediaTracksChangedEventArgs(IReadOnlyList<MediaTrack> tracks)
    {
        Tracks = tracks ?? Array.Empty<MediaTrack>();
    }

    public IReadOnlyList<MediaTrack> Tracks { get; }
}

public sealed class MediaVideoSizeChangedEventArgs : EventArgs
{
    public MediaVideoSizeChangedEventArgs(MediaVideoSize size)
    {
        Size = size;
    }

    public MediaVideoSize Size { get; }
}
