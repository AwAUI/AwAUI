using System;
using System.Threading;
using System.Threading.Tasks;
using AVFoundation;
using AwAUI.Graphics;
using AwAUI.iOS;
using AwAUI.Platform;
using CoreGraphics;
using CoreMedia;
using Foundation;
using UIKit;

namespace AwAUI.Media.iOS;

/// <summary>
/// iOS 平台音视频后端（design/32，D61）：
/// 使用系统 <see cref="AVPlayer"/> + <see cref="AVPlayerLayer"/>（托管于自定义 <see cref="UIView"/> 并经
/// <see cref="IosNativeViewRegistry"/> 挂接）与 <see cref="AVAudioSession"/>；纯音频模式零视图开销。
/// </summary>
public sealed class IosMediaBackend : MediaBackend
{
    public override string Name => "iOS AVFoundation (AVPlayer)";

    public override MediaCapabilities Capabilities =>
        MediaCapabilities.Video
        | MediaCapabilities.Audio
        | MediaCapabilities.Seek
        | MediaCapabilities.PlaybackRate
        | MediaCapabilities.Loop
        | MediaCapabilities.NetworkStreaming
        | MediaCapabilities.CustomHttpHeaders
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

        if (kind == MediaKind.Video && hostWindow is not IosWindow)
        {
            throw new MediaInitializationException(
                MediaErrorCode.NativeHostUnsupported,
                "iOS video playback requires an IosWindow host.");
        }

        ConfigureAudioSession(options);
        var instance = new IosMediaPlayerInstance(kind, events);
        return Task.FromResult<MediaPlayerInstance>(instance);
    }

    static void ConfigureAudioSession(MediaCreationOptions options)
    {
        try
        {
            var session = AVAudioSession.SharedInstance();
            var cat = options.AudioSessionCategory switch
            {
                AudioSessionCategory.Ambient => AVAudioSessionCategory.Ambient,
                AudioSessionCategory.SoloAmbient => AVAudioSessionCategory.SoloAmbient,
                _ => AVAudioSessionCategory.Playback,
            };
            var opts = options.MixWithOthers ? AVAudioSessionCategoryOptions.MixWithOthers : default;
            session.SetCategory(cat, opts);
            session.SetActive(true);
        }
        catch { /* 模拟器或后台受限时容错 */ }
    }
}

internal sealed class IosMediaPlayerInstance : MediaPlayerInstance
{
    readonly MediaKind _kind;
    readonly IMediaPlayerEvents _events;
    readonly AVPlayer _player;
    readonly PlayerContainerView? _containerView;
    readonly NSObject _timeObserver;

    AVPlayerItem? _currentItem;
    IDisposable? _statusObserver;
    NSObject? _endObserver;
    NSObject? _failObserver;
    MediaDataSourceSession? _sourceSession;
    float _rate = 1.0f;
    bool _looping;
    bool _playRequested;
    bool _readyNotified;
    bool _failedNotified;
    bool _disposed;
    TimeSpan _lastDuration;
    long _lastPositionTicks = -1;
    MediaVideoSize _lastVideoSize;
    MediaPlaybackState _lastState = MediaPlaybackState.Idle;

    internal IosMediaPlayerInstance(MediaKind kind, IMediaPlayerEvents events)
    {
        _kind = kind;
        _events = events;
        _player = new AVPlayer();

        if (kind == MediaKind.Video)
        {
            _containerView = new PlayerContainerView(_player);
            NativeHandle = IosNativeViewRegistry.Register(_containerView, "ios_video");
        }
        else
        {
            NativeHandle = NativeViewHandle.Empty;
        }

        _timeObserver = _player.AddPeriodicTimeObserver(
            CMTime.FromSeconds(0.2, 600),
            null,
            OnPeriodicTick);
    }

    public override NativeViewHandle NativeHandle { get; }

    public override void Open(MediaSource source)
    {
        if (_disposed) return;
        DetachItemObservers();
        CleanupSourceSession();
        _readyNotified = false;
        _failedNotified = false;
        _playRequested = false;
        _lastDuration = TimeSpan.Zero;
        _lastPositionTicks = -1;
        _lastVideoSize = MediaVideoSize.Empty;
        _lastState = MediaPlaybackState.Idle;

        MediaDataSourceSession session;
        try
        {
            session = MediaDataSourceSession.Open(source);
        }
        catch (Exception ex)
        {
            _events.OnError(MediaErrorCode.InvalidSource, ex.Message, ex);
            return;
        }
        _sourceSession = session;

        NSUrl? url = session.LocalFilePath is not null
            ? NSUrl.CreateFileUrl(session.LocalFilePath, null)
            : NSUrl.FromString(session.UriString);

        if (url is null)
        {
            CleanupSourceSession();
            _events.OnError(MediaErrorCode.InvalidSource, $"Invalid URL for iOS AVPlayer: {source}");
            return;
        }

        AVUrlAsset asset;
        if (source.Headers.Count > 0)
        {
            var dict = new NSMutableDictionary();
            foreach (var kv in source.Headers)
                dict[new NSString(kv.Key)] = new NSString(kv.Value);
            var opts = new NSDictionary(new NSString("AVURLAssetHTTPHeaderFieldsKey"), dict);
            asset = new AVUrlAsset(url, opts);
        }
        else
        {
            asset = new AVUrlAsset(url);
        }

        var item = new AVPlayerItem(asset);
        _currentItem = item;

        // KVO 监听 AVPlayerItem.status：即使暂停状态（AddPeriodicTimeObserver 尚未触发）也能立即收到 ReadyToPlay / Failed
        _statusObserver = item.AddObserver(
            "status",
            NSKeyValueObservingOptions.New | NSKeyValueObservingOptions.Initial,
            _ => CheckCurrentItemState());

        _endObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            AVPlayerItem.DidPlayToEndTimeNotification,
            OnDidPlayToEnd,
            item);

        _failObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            AVPlayerItem.ItemFailedToPlayToEndTimeNotification,
            _ =>
            {
                if (!_disposed) _events.OnError(MediaErrorCode.DecodeError, "iOS AVPlayerItem failed to play to end.");
            },
            item);

        _player.ReplaceCurrentItemWithPlayerItem(item);
        // 触发一次异步检查，确保 Ready 状态及时回调
        CheckCurrentItemState();
    }

    public override void Play()
    {
        if (_disposed) return;
        _playRequested = true;
        _player.Play();
        if (Math.Abs(_rate - 1.0f) > 0.001f) _player.Rate = _rate;
        ReportState(MediaPlaybackState.Playing);
    }

    public override void Pause()
    {
        if (_disposed) return;
        _playRequested = false;
        _player.Pause();
        ReportState(MediaPlaybackState.Paused);
    }

    public override void Stop()
    {
        if (_disposed) return;
        _playRequested = false;
        _player.Pause();
        _player.Seek(CMTime.Zero);
        _events.OnPositionChanged(TimeSpan.Zero, _lastDuration);
        ReportState(MediaPlaybackState.Stopped);
    }

    public override void Seek(TimeSpan position)
    {
        if (_disposed) return;
        _player.Seek(CMTime.FromSeconds(Math.Max(0.0, position.TotalSeconds), 600));
    }

    public override void SetVolume(double volume)
    {
        if (!_disposed) _player.Volume = (float)volume;
    }

    public override void SetMuted(bool muted)
    {
        if (!_disposed) _player.Muted = muted;
    }

    public override void SetPlaybackRate(double rate)
    {
        _rate = (float)rate;
        if (!_disposed && _playRequested) _player.Rate = _rate;
    }

    public override void SetLooping(bool looping) => _looping = looping;

    public override void SetVideoStretch(VideoStretch stretch)
    {
        if (_disposed || _containerView is null) return;
        _containerView.SetVideoStretch(stretch);
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        if (_disposed || _kind != MediaKind.Video || _currentItem?.Asset is null)
            return Task.FromResult<Bitmap?>(null);

        var tcs = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gen = new AVAssetImageGenerator(_currentItem.Asset)
        {
            AppliesPreferredTrackTransform = true,
        };
        var times = new[] { NSValue.FromCMTime(_player.CurrentTime) };
        var ctReg = ct.Register(() =>
        {
            try { gen.CancelAllCGImageGeneration(); } catch { }
            tcs.TrySetCanceled(ct);
        });
        gen.GenerateCGImagesAsynchronously(times, (requestedTime, cgImageRef, actualTime, result, err) =>
        {
            try
            {
                if (result != AVAssetImageGeneratorResult.Succeeded || err is not null || cgImageRef == IntPtr.Zero)
                {
                    tcs.TrySetResult(null);
                    return;
                }
                var cgImage = ObjCRuntime.Runtime.GetINativeObject<CGImage>(cgImageRef, false);
                if (cgImage is null)
                {
                    tcs.TrySetResult(null);
                    return;
                }
                int w = (int)cgImage.Width;
                int h = (int)cgImage.Height;
                if (w <= 0 || h <= 0)
                {
                    tcs.TrySetResult(null);
                    return;
                }

                var awBmp = new Bitmap(new PixelSize(w, h), PixelFormat.Rgba8888);
                using var colorSpace = CGColorSpace.CreateSrgb();
                using var ctx = new CGBitmapContext(
                    awBmp.Address,
                    w,
                    h,
                    8,
                    awBmp.RowBytes,
                    colorSpace,
                    CGImageAlphaInfo.PremultipliedLast);
                ctx.DrawImage(new CGRect(0, 0, w, h), cgImage);
                awBmp.Invalidate();
                tcs.TrySetResult(awBmp);
            }
            catch
            {
                tcs.TrySetResult(null);
            }
            finally
            {
                ctReg.Dispose();
                gen.Dispose();
            }
        });
        return tcs.Task;
    }

    void OnPeriodicTick(CMTime time)
    {
        if (_disposed) return;
        CheckCurrentItemState();
        double sec = time.Seconds;
        if (!double.IsNaN(sec) && !double.IsInfinity(sec) && sec >= 0)
        {
            var pos = TimeSpan.FromSeconds(sec);
            if (pos.Ticks != _lastPositionTicks)
            {
                _lastPositionTicks = pos.Ticks;
                _events.OnPositionChanged(pos, _lastDuration);
            }
        }
    }

    void CheckCurrentItemState()
    {
        var item = _currentItem;
        if (_disposed || item is null) return;

        if (item.Status == AVPlayerItemStatus.Failed)
        {
            if (!_failedNotified)
            {
                _failedNotified = true;
                _events.OnError(MediaErrorCode.DecodeError, item.Error?.LocalizedDescription ?? "AVPlayerItem failed.");
            }
            return;
        }
        if (item.Status != AVPlayerItemStatus.ReadyToPlay) return;

        var dur = item.Duration;
        if (!dur.IsIndefinite && !double.IsNaN(dur.Seconds) && dur.Seconds > 0)
        {
            var durSpan = TimeSpan.FromSeconds(dur.Seconds);
            if (durSpan != _lastDuration)
            {
                _lastDuration = durSpan;
                _events.OnDurationChanged(durSpan);
            }
        }

        if (_kind == MediaKind.Video)
        {
            var ps = item.PresentationSize;
            var sz = new MediaVideoSize((int)Math.Round(ps.Width), (int)Math.Round(ps.Height));
            if (!sz.IsEmpty && sz != _lastVideoSize)
            {
                _lastVideoSize = sz;
                _events.OnVideoSizeChanged(sz);
            }
        }

        if (!_readyNotified)
        {
            _readyNotified = true;
            ReportState(MediaPlaybackState.Ready);
        }

        if (_player.TimeControlStatus == AVPlayerTimeControlStatus.Playing)
            ReportState(MediaPlaybackState.Playing);
        else if (_player.TimeControlStatus == AVPlayerTimeControlStatus.WaitingToPlayAtSpecifiedRate && _playRequested)
            ReportState(MediaPlaybackState.Buffering);
    }

    void OnDidPlayToEnd(NSNotification notification)
    {
        if (_disposed) return;
        if (_looping)
        {
            _player.Seek(CMTime.Zero);
            _player.Play();
            if (Math.Abs(_rate - 1.0f) > 0.001f) _player.Rate = _rate;
        }
        else
        {
            _playRequested = false;
            _lastState = MediaPlaybackState.Completed;
            _events.OnCompleted();
        }
    }

    void ReportState(MediaPlaybackState next)
    {
        if (_lastState == next) return;
        _lastState = next;
        _events.OnStateChanged(next);
    }

    void DetachItemObservers()
    {
        _statusObserver?.Dispose();
        _statusObserver = null;
        if (_endObserver is not null)
        {
            NSNotificationCenter.DefaultCenter.RemoveObserver(_endObserver);
            _endObserver.Dispose();
            _endObserver = null;
        }
        if (_failObserver is not null)
        {
            NSNotificationCenter.DefaultCenter.RemoveObserver(_failObserver);
            _failObserver.Dispose();
            _failObserver = null;
        }
        _currentItem?.Dispose();
        _currentItem = null;
    }

    void CleanupSourceSession()
    {
        var session = _sourceSession;
        _sourceSession = null;
        session?.Dispose();
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CleanupSourceSession();
        if (!NativeHandle.IsEmpty) IosNativeViewRegistry.Unregister(NativeHandle);
        _player.Pause();
        _player.RemoveTimeObserver(_timeObserver);
        _timeObserver.Dispose();
        DetachItemObservers();
        _player.ReplaceCurrentItemWithPlayerItem(null);
        _containerView?.Dispose();
        _player.Dispose();
    }

    sealed class PlayerContainerView : UIView
    {
        readonly AVPlayerLayer _playerLayer;

        public PlayerContainerView(AVPlayer player) : base(CGRect.Empty)
        {
            BackgroundColor = UIColor.Black;
            ClipsToBounds = true;
            _playerLayer = AVPlayerLayer.FromPlayer(player);
            _playerLayer.VideoGravity = AVLayerVideoGravity.ResizeAspect;
            Layer.AddSublayer(_playerLayer);
        }

        public void SetVideoStretch(VideoStretch stretch)
        {
            _playerLayer.VideoGravity = stretch switch
            {
                VideoStretch.UniformToFill => AVLayerVideoGravity.ResizeAspectFill,
                VideoStretch.Fill => AVLayerVideoGravity.Resize,
                _ => AVLayerVideoGravity.ResizeAspect,
            };
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            _playerLayer.Frame = Bounds;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _playerLayer.RemoveFromSuperLayer();
                _playerLayer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

/// <summary><see cref="IosPlatform"/> 的音视频接入扩展方法（design/32 §4）。</summary>
public static class IosMediaExtensions
{
    public static IosMediaBackend UseMedia(this IosPlatform platform)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        var backend = new IosMediaBackend();
        MediaRegistry.RegisterDefault(backend);
        return backend;
    }
}
