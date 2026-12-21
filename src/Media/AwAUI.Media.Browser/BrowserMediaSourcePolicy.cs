using System;

namespace AwAUI.Media.Browser;

/// <summary>
/// 浏览器 HTML5 媒体后端纯 C# 能力定义与媒体源校验逻辑（与 JS 互操作解耦，可在普通 .NET 单元测试中直接验证）。
/// </summary>
internal static class BrowserMediaSourcePolicy
{
    internal const MediaCapabilities SupportedCapabilities =
        MediaCapabilities.Video
        | MediaCapabilities.Audio
        | MediaCapabilities.Seek
        | MediaCapabilities.PlaybackRate
        | MediaCapabilities.Loop
        | MediaCapabilities.NetworkStreaming;

    internal static bool TryValidateSource(
        MediaSource source,
        out Uri? resolvedUri,
        out MediaErrorCode errorCode,
        out string errorMessage)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));

        if (source.Kind == MediaSourceKind.DataSource)
        {
            resolvedUri = null;
            errorCode = MediaErrorCode.UnsupportedFormat;
            errorMessage = "Browser HTML5 media backend does not support custom IMediaDataSource progressive playback.";
            return false;
        }

        if (source.Uri is not { IsAbsoluteUri: true } uri
            || uri.Scheme is not ("http" or "https" or "blob" or "data")
            || source.Headers.Count != 0)
        {
            resolvedUri = null;
            errorCode = MediaErrorCode.InvalidSource;
            errorMessage = "HTML media requires an HTTP(S), blob or data URL without custom headers.";
            return false;
        }

        resolvedUri = uri;
        errorCode = MediaErrorCode.None;
        errorMessage = string.Empty;
        return true;
    }

    internal static bool DispatchOpen(
        MediaSource source,
        IMediaPlayerEvents events,
        Action<string> openUri,
        Action reset)
    {
        if (!TryValidateSource(source, out var uri, out var errorCode, out var errorMessage))
        {
            reset();
            events.OnError(errorCode, errorMessage);
            return false;
        }

        openUri(uri!.AbsoluteUri);
        return true;
    }
}
