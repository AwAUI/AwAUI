using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.JavaScript;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Platform;

namespace AwAUI.Media.Browser;

public static class BrowserMediaExtensions
{
    public static BrowserMediaBackend UseMedia(this BrowserPlatform platform, string? moduleUrl = null)
    {
        ArgumentNullException.ThrowIfNull(platform);
        var backend = new BrowserMediaBackend(moduleUrl);
        MediaRegistry.RegisterDefault(backend);
        return backend;
    }
}

public sealed class BrowserMediaBackend(string? moduleUrl = null) : MediaBackend
{
    public override string Name => "HTML5 Media";
    public override MediaCapabilities Capabilities => MediaCapabilities.Video | MediaCapabilities.Audio |
        MediaCapabilities.Seek | MediaCapabilities.PlaybackRate | MediaCapabilities.Loop | MediaCapabilities.NetworkStreaming;

    public override async Task<MediaPlayerInstance> CreatePlayerAsync(MediaKind kind, WindowImpl? hostWindow,
        MediaCreationOptions options, IMediaPlayerEvents events, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(events);
        try
        {
#if !AWAUI_NETWASM
            await JSHost.ImportAsync(BrowserPlayer.Module, moduleUrl ?? "../_content/AwAUI.Media.Browser/awaui-media-browser.js", ct);
#endif
            await BrowserPlayer.Init();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new MediaInitializationException(MediaErrorCode.LibraryLoadFailed, ex.Message, ex);
        }
        ct.ThrowIfCancellationRequested();
        return new BrowserPlayer(kind, events);
    }
}

internal sealed partial class BrowserPlayer : MediaPlayerInstance
{
    internal const string Module = "AwAUI.Media.Browser";
    static readonly Dictionary<int, IMediaPlayerEvents> Players = new();
    readonly int _id;
    readonly IMediaPlayerEvents _events;
    bool _disposed;

    [JSImport("init", Module)] internal static partial Task Init();
    [JSImport("create", Module)] private static partial int Create(bool video);
    [JSImport("command", Module)] private static partial void Command(int id, string action, double value, string text);

    public BrowserPlayer(MediaKind kind, IMediaPlayerEvents events)
    {
        _events = events;
        _id = Create(kind == MediaKind.Video);
        Players.Add(_id, events);
        NativeHandle = kind == MediaKind.Video ? new NativeViewHandle(new IntPtr(_id), "awaui-browser-video") : NativeViewHandle.Empty;
    }

    public override NativeViewHandle NativeHandle { get; }
    void Send(string action, double value = 0, string text = "")
    {
        if (!_disposed) Command(_id, action, value, text);
    }

    public override void Open(MediaSource source)
    {
        if (_disposed) return;
        if (source.Uri is not { IsAbsoluteUri: true } uri || uri.Scheme is not ("http" or "https" or "blob" or "data") || source.Headers.Count != 0)
        {
            Send("reset");
            _events.OnError(MediaErrorCode.InvalidSource, "HTML media requires an HTTP(S), blob or data URL without custom headers.");
            return;
        }
        Send("open", text: uri.AbsoluteUri);
    }

    public override void Play() => Send("play");
    public override void Pause() => Send("pause");
    public override void Stop() => Send("stop");
    public override void Seek(TimeSpan position) => Send("seek", Math.Max(0, position.TotalSeconds));
    public override void SetVolume(double volume) => Send("volume", Math.Clamp(volume, 0, 1));
    public override void SetMuted(bool muted) => Send("muted", muted ? 1 : 0);
    public override void SetPlaybackRate(double rate) => Send("rate", rate);
    public override void SetLooping(bool looping) => Send("loop", looping ? 1 : 0);
    public override void SetVideoStretch(VideoStretch stretch) => Send("fit", text: stretch switch
    {
        VideoStretch.UniformToFill => "cover", VideoStretch.Fill => "fill", VideoStretch.None => "none", _ => "contain"
    });
    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Players.Remove(_id);
        Command(_id, "dispose", 0, "");
    }

    [JSExport]
    internal static void Notify(int id, string name, double a, double b, string message)
    {
        if (!Players.TryGetValue(id, out var events)) return;
        switch (name)
        {
            case "ready": events.OnStateChanged(MediaPlaybackState.Ready); break;
            case "playing": events.OnStateChanged(MediaPlaybackState.Playing); break;
            case "paused": events.OnStateChanged(MediaPlaybackState.Paused); break;
            case "stopped": events.OnStateChanged(MediaPlaybackState.Stopped); break;
            case "ended": events.OnCompleted(); break;
            case "buffer": events.OnBufferingChanged(a != 0, b); break;
            case "duration": events.OnDurationChanged(TimeSpan.FromSeconds(a)); break;
            case "time": events.OnPositionChanged(TimeSpan.FromSeconds(a), TimeSpan.FromSeconds(b)); break;
            case "size": events.OnVideoSizeChanged(new MediaVideoSize((int)a, (int)b)); break;
            case "error": events.OnError(a switch
            {
                1 => MediaErrorCode.Cancelled, 2 => MediaErrorCode.NetworkError, 3 => MediaErrorCode.DecodeError,
                4 => MediaErrorCode.UnsupportedFormat, _ => MediaErrorCode.InternalError
            }, message); break;
        }
    }
}
