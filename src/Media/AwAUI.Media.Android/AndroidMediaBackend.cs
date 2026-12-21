using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Graphics;
using Android.Media;
using Android.OS;
using Android.Views;
using AwAUI.Android;
using AwAUI.Graphics;
using AwAUI.Platform;
using AndroidBitmap = Android.Graphics.Bitmap;
using AndroidMatrix = Android.Graphics.Matrix;
using AndroidMediaPlayer = Android.Media.MediaPlayer;
using AndroidNetUri = Android.Net.Uri;

namespace AwAUI.Media.Android;

/// <summary>
/// Android 平台音视频后端（design/32，D61）：
/// 使用系统 <see cref="AndroidMediaPlayer"/> + <see cref="TextureView"/>（经 <see cref="AndroidNativeViewRegistry"/> 挂接，
/// 完美兼容圆角裁剪与滚动，无 <c>SurfaceView</c> Z 轴打洞问题）；纯音频模式零视图开销。
/// </summary>
public sealed class AndroidMediaBackend : MediaBackend
{
    readonly Context? _appContext;

    public AndroidMediaBackend(Context? appContext = null)
    {
        _appContext = appContext;
    }

    public override string Name => "Android MediaPlayer + TextureView";

    public override MediaCapabilities Capabilities =>
        MediaCapabilities.Video
        | MediaCapabilities.Audio
        | MediaCapabilities.Seek
        | MediaCapabilities.PlaybackRate
        | MediaCapabilities.Loop
        | MediaCapabilities.NetworkStreaming
        | MediaCapabilities.CustomHttpHeaders
        | MediaCapabilities.TrackSelection
        | MediaCapabilities.SnapshotCapture
        | MediaCapabilities.HardwareAcceleration
        | MediaCapabilities.AudioSessionControl
        | MediaCapabilities.CustomDataSource;

    public override Task<MediaPlayerInstance> CreatePlayerAsync(
        MediaKind kind,
        WindowImpl? hostWindow,
        MediaCreationOptions options,
        IMediaPlayerEvents events,
        CancellationToken ct)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (events is null) throw new ArgumentNullException(nameof(events));
        ct.ThrowIfCancellationRequested();

        Context? ctx = hostWindow is AndroidWindow aw ? aw.Activity : _appContext;
        if (kind == MediaKind.Video && ctx is null)
        {
            throw new MediaInitializationException(
                MediaErrorCode.NativeHostUnsupported,
                "Android video playback requires an AndroidWindow host or Activity Context.");
        }

        var instance = new AndroidMediaPlayerInstance(kind, ctx, options, events);
        return Task.FromResult<MediaPlayerInstance>(instance);
    }
}

internal sealed class AndroidMediaPlayerInstance : MediaPlayerInstance
{
    readonly object _sync = new();
    readonly MediaKind _kind;
    readonly Context? _context;
    readonly IMediaPlayerEvents _events;
    readonly AndroidMediaPlayer _player;
    readonly AudioAttributes? _audioAttributes;
    readonly TextureView? _textureView;
    readonly SurfaceListener? _surfaceListener;
    readonly PlayerListeners _listeners;
    readonly Timer _pollTimer;
    readonly AndroidMatrix _transformMatrix = new();

    Surface? _surface;
    MediaDataSourceSession? _sourceSession;
    float _volume = 1.0f;
    bool _muted;
    float _rate = 1.0f;
    bool _looping;
    VideoStretch _stretch = VideoStretch.Uniform;
    int _videoWidth;
    int _videoHeight;
    bool _prepared;
    bool _disposed;
    TimeSpan _lastDuration;
    int _lastPositionMs = -1;

    internal AndroidMediaPlayerInstance(
        MediaKind kind,
        Context? context,
        MediaCreationOptions options,
        IMediaPlayerEvents events)
    {
        _kind = kind;
        _context = context;
        _events = events;
        _player = new AndroidMediaPlayer();

        var usage = options.AudioSessionCategory switch
        {
            AudioSessionCategory.Ambient => AudioUsageKind.AssistanceSonification,
            AudioSessionCategory.SoloAmbient => AudioUsageKind.Game,
            _ => AudioUsageKind.Media,
        };
        _audioAttributes = new AudioAttributes.Builder()
            .SetUsage(usage)!
            .SetContentType(kind == MediaKind.Video ? AudioContentType.Movie : AudioContentType.Music)!
            .Build();
        if (_audioAttributes is not null) _player.SetAudioAttributes(_audioAttributes);

        _listeners = new PlayerListeners(this);
        _player.SetOnPreparedListener(_listeners);
        _player.SetOnCompletionListener(_listeners);
        _player.SetOnErrorListener(_listeners);
        _player.SetOnInfoListener(_listeners);
        _player.SetOnBufferingUpdateListener(_listeners);
        _player.SetOnVideoSizeChangedListener(_listeners);

        if (kind == MediaKind.Video && context is not null)
        {
            _textureView = new TextureView(context);
            _surfaceListener = new SurfaceListener(this);
            _textureView.SurfaceTextureListener = _surfaceListener;
            NativeHandle = AndroidNativeViewRegistry.Register(_textureView, "android_video");
        }
        else
        {
            NativeHandle = NativeViewHandle.Empty;
        }

        // 按需轮询：初始挂起，仅在 Playing 时激活，减少移动端后台唤醒与耗电
        _pollTimer = new Timer(PollPosition, null, Timeout.Infinite, Timeout.Infinite);
    }

    void SetPolling(bool active)
    {
        try
        {
            _pollTimer.Change(active ? 200 : Timeout.Infinite, active ? 200 : Timeout.Infinite);
        }
        catch (ObjectDisposedException) { }
    }

    public override NativeViewHandle NativeHandle { get; }

    public override void Open(MediaSource source)
    {
        MediaDataSourceSession? previousSession;
        lock (_sync)
        {
            if (_disposed) return;
            SetPolling(false);
            previousSession = _sourceSession;
            _sourceSession = null;
            _prepared = false;
            _lastDuration = TimeSpan.Zero;
            _lastPositionMs = -1;
        }

        previousSession?.Dispose();

        MediaDataSourceSession? newSession = null;
        try
        {
            newSession = MediaDataSourceSession.Open(source);
            lock (_sync)
            {
                if (_disposed)
                {
                    newSession.Dispose();
                    return;
                }
                _sourceSession = newSession;
                _player.Reset();
                if (_audioAttributes is not null) _player.SetAudioAttributes(_audioAttributes);
                if (_surface is not null) _player.SetSurface(_surface);

                if (newSession.LocalFilePath is not null)
                {
                    _player.SetDataSource(newSession.LocalFilePath);
                }
                else if (_context is not null && source.Headers.Count > 0)
                {
                    var headers = new Dictionary<string, string>(source.Headers.Count);
                    foreach (var kv in source.Headers) headers[kv.Key] = kv.Value;
                    var androidUri = AndroidNetUri.Parse(newSession.UriString)!;
                    _player.SetDataSource(_context, androidUri, headers);
                }
                else
                {
                    _player.SetDataSource(newSession.UriString);
                }

                _player.Looping = _looping;
                ApplyVolume();
                _player.PrepareAsync();
            }
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_sourceSession, newSession))
                    _sourceSession = null;
            }
            newSession?.Dispose();
            _events.OnError(MediaErrorCode.InvalidSource, ex.Message, ex);
        }
    }

    public override void Play()
    {
        if (_disposed || !_prepared) return;
        try
        {
            ApplyPlaybackRate();
            _player.Start();
            SetPolling(true);
            _events.OnStateChanged(MediaPlaybackState.Playing);
        }
        catch (Exception ex)
        {
            _events.OnError(MediaErrorCode.InternalError, ex.Message, ex);
        }
    }

    public override void Pause()
    {
        if (_disposed || !_prepared) return;
        try
        {
            SetPolling(false);
            if (_player.IsPlaying) _player.Pause();
            _events.OnStateChanged(MediaPlaybackState.Paused);
        }
        catch { }
    }

    public override void Stop()
    {
        if (_disposed || !_prepared) return;
        try
        {
            SetPolling(false);
            if (_player.IsPlaying) _player.Pause();
            _player.SeekTo(0);
            _lastPositionMs = 0;
            _events.OnPositionChanged(TimeSpan.Zero, _lastDuration);
            _events.OnStateChanged(MediaPlaybackState.Stopped);
        }
        catch { }
    }

    public override void Seek(TimeSpan position)
    {
        if (_disposed || !_prepared) return;
        int ms = (int)Math.Max(0, Math.Min(int.MaxValue, position.TotalMilliseconds));
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                _player.SeekTo(ms, MediaPlayerSeekMode.Closest);
            else
                _player.SeekTo(ms);
        }
        catch { }
    }

    public override void SetVolume(double volume)
    {
        _volume = (float)volume;
        ApplyVolume();
    }

    public override void SetMuted(bool muted)
    {
        _muted = muted;
        ApplyVolume();
    }

    public override void SetPlaybackRate(double rate)
    {
        _rate = (float)rate;
        if (_prepared && _player.IsPlaying) ApplyPlaybackRate();
    }

    public override void SetLooping(bool looping)
    {
        _looping = looping;
        if (!_disposed)
        {
            try { _player.Looping = looping; } catch { }
        }
    }

    public override void SetVideoStretch(VideoStretch stretch)
    {
        _stretch = stretch;
        UpdateVideoTransform();
    }

    public override void SelectTrack(MediaTrack track)
    {
        if (_disposed || !_prepared) return;
        if (int.TryParse(track.Id, out int idx) && idx >= 0)
        {
            try { _player.SelectTrack(idx); } catch { }
        }
    }

    public override Task<AwAUI.Graphics.Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        if (_disposed || _textureView is null || !_textureView.IsAvailable)
            return Task.FromResult<AwAUI.Graphics.Bitmap?>(null);

        try
        {
            using var androidBmp = _textureView.Bitmap;
            if (androidBmp is null || androidBmp.Width <= 0 || androidBmp.Height <= 0)
                return Task.FromResult<AwAUI.Graphics.Bitmap?>(null);

            int w = androidBmp.Width;
            int h = androidBmp.Height;
            int total = w * h;
            int[] pixels = ArrayPool<int>.Shared.Rent(total);
            try
            {
                androidBmp.GetPixels(pixels, 0, w, 0, 0, w, h);
                var awBmp = new AwAUI.Graphics.Bitmap(new PixelSize(w, h), AwAUI.Graphics.PixelFormat.Rgba8888);
                for (int y = 0; y < h; y++)
                {
                    var row = awBmp.GetRow(y);
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int argb = pixels[rowOff + x];
                        int dst = x * 4;
                        row[dst + 0] = (byte)((argb >> 16) & 0xFF);
                        row[dst + 1] = (byte)((argb >> 8) & 0xFF);
                        row[dst + 2] = (byte)(argb & 0xFF);
                        row[dst + 3] = (byte)((argb >> 24) & 0xFF);
                    }
                }
                awBmp.Invalidate();
                return Task.FromResult<AwAUI.Graphics.Bitmap?>(awBmp);
            }
            finally
            {
                ArrayPool<int>.Shared.Return(pixels);
            }
        }
        catch
        {
            return Task.FromResult<AwAUI.Graphics.Bitmap?>(null);
        }
    }

    void ApplyVolume()
    {
        if (_disposed) return;
        float v = _muted ? 0f : _volume;
        try { _player.SetVolume(v, v); } catch { }
    }

    void ApplyPlaybackRate()
    {
        if (_disposed) return;
        try
        {
            var p = _player.PlaybackParams ?? new PlaybackParams();
            p.SetSpeed(_rate);
            _player.PlaybackParams = p;
        }
        catch { /* 部分设备对极端倍速受限 */ }
    }

    void AttachSurfaceTexture(SurfaceTexture texture)
    {
        if (_disposed) return;
        _surface?.Release();
        _surface?.Dispose();
        _surface = new Surface(texture);
        try { _player.SetSurface(_surface); } catch { }
        UpdateVideoTransform();
    }

    void DetachSurfaceTexture()
    {
        if (_surface is null) return;
        try { if (!_disposed) _player.SetSurface(null); } catch { }
        _surface.Release();
        _surface.Dispose();
        _surface = null;
    }

    void UpdateVideoTransform()
    {
        if (_disposed || _textureView is null || _videoWidth <= 0 || _videoHeight <= 0) return;
        int viewW = _textureView.Width;
        int viewH = _textureView.Height;
        if (viewW <= 0 || viewH <= 0) return;

        float scaleX = 1f;
        float scaleY = 1f;
        float videoAspect = (float)_videoWidth / _videoHeight;
        float viewAspect = (float)viewW / viewH;

        switch (_stretch)
        {
            case VideoStretch.Uniform:
                if (videoAspect > viewAspect) scaleY = viewAspect / videoAspect;
                else scaleX = videoAspect / viewAspect;
                break;
            case VideoStretch.UniformToFill:
                if (videoAspect > viewAspect) scaleX = videoAspect / viewAspect;
                else scaleY = viewAspect / videoAspect;
                break;
            case VideoStretch.None:
                scaleX = (float)_videoWidth / viewW;
                scaleY = (float)_videoHeight / viewH;
                break;
            case VideoStretch.Fill:
            default:
                break;
        }

        _transformMatrix.Reset();
        _transformMatrix.SetScale(scaleX, scaleY, viewW * 0.5f, viewH * 0.5f);
        _textureView.SetTransform(_transformMatrix);
    }

    void OnPrepared()
    {
        if (_disposed) return;
        _prepared = true;
        int durMs = _player.Duration;
        if (durMs > 0)
        {
            _lastDuration = TimeSpan.FromMilliseconds(durMs);
            _events.OnDurationChanged(_lastDuration);
        }
        PublishTracks();
        _events.OnStateChanged(MediaPlaybackState.Ready);
    }

    void PublishTracks()
    {
        try
        {
            var infos = _player.GetTrackInfo();
            if (infos is null || infos.Length == 0) return;
            var list = new List<MediaTrack>(infos.Length);
            for (int i = 0; i < infos.Length; i++)
            {
                var info = infos[i];
                var kind = info.TrackType switch
                {
                    MediaTrackType.Video => MediaTrackKind.Video,
                    MediaTrackType.Audio => MediaTrackKind.Audio,
                    MediaTrackType.Timedtext or MediaTrackType.Subtitle => MediaTrackKind.Subtitle,
                    _ => MediaTrackKind.Unknown,
                };
                list.Add(new MediaTrack(i.ToString(), kind, $"{kind} #{i}", info.Language));
            }
            _events.OnTracksChanged(list);
        }
        catch { }
    }

    void OnVideoSizeChanged(int width, int height)
    {
        if (_disposed) return;
        _videoWidth = width;
        _videoHeight = height;
        UpdateVideoTransform();
        _events.OnVideoSizeChanged(new MediaVideoSize(width, height));
    }

    void PollPosition(object? state)
    {
        if (!Monitor.TryEnter(_sync)) return;
        try
        {
            if (_disposed || !_prepared) return;
            if (_player.IsPlaying)
            {
                int posMs = Math.Max(0, _player.CurrentPosition);
                if (posMs != _lastPositionMs)
                {
                    _lastPositionMs = posMs;
                    _events.OnPositionChanged(TimeSpan.FromMilliseconds(posMs), _lastDuration);
                }
            }
        }
        catch { }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    public override void Dispose()
    {
        _pollTimer.Dispose();
        MediaDataSourceSession? session;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            session = _sourceSession;
            _sourceSession = null;
        }

        session?.Dispose();

        lock (_sync)
        {
            if (!NativeHandle.IsEmpty) AndroidNativeViewRegistry.Unregister(NativeHandle);
            if (_textureView is not null) _textureView.SurfaceTextureListener = null;
            DetachSurfaceTexture();
            try { _player.Release(); } catch { }
            _player.Dispose();
            _listeners.Dispose();
            _surfaceListener?.Dispose();
            _textureView?.Dispose();
            _transformMatrix.Dispose();
        }
    }

    sealed class SurfaceListener : Java.Lang.Object, TextureView.ISurfaceTextureListener
    {
        readonly AndroidMediaPlayerInstance _owner;
        public SurfaceListener(AndroidMediaPlayerInstance owner) => _owner = owner;

        public void OnSurfaceTextureAvailable(SurfaceTexture surface, int width, int height) =>
            _owner.AttachSurfaceTexture(surface);

        public bool OnSurfaceTextureDestroyed(SurfaceTexture surface)
        {
            _owner.DetachSurfaceTexture();
            return true;
        }

        public void OnSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height) =>
            _owner.UpdateVideoTransform();

        public void OnSurfaceTextureUpdated(SurfaceTexture surface) { }
    }

    sealed class PlayerListeners : Java.Lang.Object,
        AndroidMediaPlayer.IOnPreparedListener,
        AndroidMediaPlayer.IOnCompletionListener,
        AndroidMediaPlayer.IOnErrorListener,
        AndroidMediaPlayer.IOnInfoListener,
        AndroidMediaPlayer.IOnBufferingUpdateListener,
        AndroidMediaPlayer.IOnVideoSizeChangedListener
    {
        readonly AndroidMediaPlayerInstance _owner;
        public PlayerListeners(AndroidMediaPlayerInstance owner) => _owner = owner;

        public void OnPrepared(AndroidMediaPlayer? mp) => _owner.OnPrepared();

        public void OnCompletion(AndroidMediaPlayer? mp)
        {
            if (!_owner._disposed && !_owner._looping)
            {
                _owner.SetPolling(false);
                _owner._events.OnCompleted();
            }
        }

        public bool OnError(AndroidMediaPlayer? mp, MediaError what, int extra)
        {
            if (!_owner._disposed)
            {
                _owner.SetPolling(false);
                var code = what == MediaError.ServerDied ? MediaErrorCode.InternalError : MediaErrorCode.DecodeError;
                _owner._events.OnError(code, $"Android MediaPlayer error: {what} (extra={extra}).");
            }
            return true;
        }

        public bool OnInfo(AndroidMediaPlayer? mp, MediaInfo what, int extra)
        {
            if (_owner._disposed) return false;
            if (what == MediaInfo.BufferingStart)
            {
                _owner._events.OnBufferingChanged(true, 0.0);
                _owner._events.OnStateChanged(MediaPlaybackState.Buffering);
            }
            else if (what == MediaInfo.BufferingEnd)
            {
                _owner._events.OnBufferingChanged(false, 1.0);
                if (mp is not null && mp.IsPlaying) _owner._events.OnStateChanged(MediaPlaybackState.Playing);
            }
            return false;
        }

        public void OnBufferingUpdate(AndroidMediaPlayer? mp, int percent)
        {
            if (!_owner._disposed)
                _owner._events.OnBufferingChanged(percent < 100, percent / 100.0);
        }

        public void OnVideoSizeChanged(AndroidMediaPlayer? mp, int width, int height) =>
            _owner.OnVideoSizeChanged(width, height);
    }
}

/// <summary><see cref="AndroidPlatform"/> 的音视频接入扩展方法（design/32 §4）。</summary>
public static class AndroidMediaExtensions
{
    public static AndroidMediaBackend UseMedia(this AndroidPlatform platform, Context? appContext = null)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        var backend = new AndroidMediaBackend(appContext);
        MediaRegistry.RegisterDefault(backend);
        return backend;
    }
}
