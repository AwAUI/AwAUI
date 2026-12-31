using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Platform;

namespace AwAUI.Media;

/// <summary>
/// 平台媒体实例 → <see cref="MediaController"/> 的回调契约（design/32 §1）。
/// 仅由框架实现、平台后端在主线程上调用（若底层引擎在后台线程触发，由后端负责经 Dispatcher 封送或由控制器安全接管）。
/// </summary>
public interface IMediaPlayerEvents
{
    void OnStateChanged(MediaPlaybackState state);
    void OnPositionChanged(TimeSpan position, TimeSpan duration);
    void OnDurationChanged(TimeSpan duration);
    void OnBufferingChanged(bool isBuffering, double progress);
    void OnVideoSizeChanged(MediaVideoSize size);
    void OnTracksChanged(IReadOnlyList<MediaTrack> tracks);
    void OnCompleted();
    void OnError(MediaErrorCode code, string message, Exception? exception = null);
}

/// <summary>
/// 单个平台音视频播放实例的抽象控制面（design/32 §1）。
/// <see cref="MediaKind.Audio"/> 模式下 <see cref="NativeHandle"/> 可为 <see cref="NativeViewHandle.Empty"/>。
/// </summary>
public abstract class MediaPlayerInstance : IDisposable
{
    /// <summary>原生视频画面句柄；纯音频实例可返回 <see cref="NativeViewHandle.Empty"/>。</summary>
    public virtual NativeViewHandle NativeHandle => NativeViewHandle.Empty;

    public abstract void Open(MediaSource source);
    public abstract void Play();
    public abstract void Pause();
    public abstract void Stop();
    public abstract void Seek(TimeSpan position);
    public abstract void SetVolume(double volume);
    public abstract void SetMuted(bool muted);
    public abstract void SetPlaybackRate(double rate);
    public abstract void SetLooping(bool looping);
    public virtual void SetVideoStretch(VideoStretch stretch) { }
    public virtual void SelectTrack(MediaTrack track) { }
    public virtual Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct) => Task.FromResult<Bitmap?>(null);

    /// <summary>
    /// 在 <see cref="MediaPresentationMode.Composited"/> / <see cref="MediaPresentationMode.HeadlessOrSoftware"/> 模式下
    /// 绑定或解除自绘合成表面（<paramref name="surface"/> 为 null 表示解除绑定；软件渲染后端下 <paramref name="interop"/> 为 null）。
    /// </summary>
    public virtual void AttachVideoSurface(GpuSurface? surface, GpuInteropFeature? interop) { }

    /// <summary>
    /// 宿主帧节拍回调（由 <see cref="UI.GpuViewport.OnRenderTick"/> 驱动）：供拉模式媒体后端（如 macOS <c>AVPlayerItemVideoOutput</c>、
    /// Windows <c>IMFMediaEngine</c>、Linux GStreamer <c>appsink</c>）按 VSync 节拍提取最新视频帧并提交至已绑定的 <see cref="GpuSurface"/>。
    /// </summary>
    public virtual void OnFrameTick(TimeSpan timestamp) { }

    /// <summary>底层 GPU 互操作纹理失效通知（设备重置/上下文恢复时，零拷贝后端应重新导入纹理或降级到软件帧）。</summary>
    public virtual void OnGpuResourcesInvalidated() { }

    public abstract void Dispose();
}

/// <summary>媒体后端创建失败时的结构化异常。</summary>
public sealed class MediaInitializationException : Exception
{
    public MediaInitializationException(MediaErrorCode code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public MediaErrorCode Code { get; }
}

/// <summary>平台音视频后端抽象（按需注册到 <see cref="MediaRegistry"/> 或窗口特性）。</summary>
public abstract class MediaBackend
{
    public abstract string Name { get; }
    public abstract MediaCapabilities Capabilities { get; }
    public virtual MediaPresentationMode PresentationMode => MediaPresentationMode.NativeOverlay;

    /// <summary>
    /// 异步创建一个视频或音频播放实例。
    /// 纯音频（<see cref="MediaKind.Audio"/>）允许 <paramref name="hostWindow"/> 为 null（无界面播放）。
    /// </summary>
    public abstract Task<MediaPlayerInstance> CreatePlayerAsync(
        MediaKind kind,
        WindowImpl? hostWindow,
        MediaCreationOptions options,
        IMediaPlayerEvents events,
        CancellationToken ct);
}

/// <summary>
/// 进程级媒体后端注册表：组合根在启动时注册，组件库与 <see cref="AudioPlayer"/> 按需解析。
/// 解析顺序：显式传入后端 → <c>window?.GetFeature&lt;MediaBackend&gt;()</c> → <see cref="DefaultBackend"/>。
/// </summary>
public static class MediaRegistry
{
    static readonly object s_gate = new();
    static MediaBackend? s_defaultBackend;

    public static MediaBackend? DefaultBackend
    {
        get { lock (s_gate) return s_defaultBackend; }
    }

    public static void RegisterDefault(MediaBackend backend)
    {
        if (backend is null) throw new ArgumentNullException(nameof(backend));
        lock (s_gate) s_defaultBackend = backend;
    }

    /// <summary>清除全局注册（仅供测试隔离使用）。</summary>
    public static void Reset()
    {
        lock (s_gate) s_defaultBackend = null;
    }

    internal static MediaBackend? Resolve(WindowImpl? window, MediaBackend? explicitBackend)
    {
        if (explicitBackend is not null) return explicitBackend;
        if (window?.GetFeature<MediaBackend>() is { } windowBackend) return windowBackend;
        return DefaultBackend;
    }
}
