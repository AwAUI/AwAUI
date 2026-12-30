using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.Media.HarmonyOS.Interop;

/// <summary>HarmonyOS NDK <c>avplayer_base.h</c> 公开状态与速度枚举及纯逻辑映射（跨平台可单元测试）。</summary>
public static class OhosMediaInteropMath
{
    // AVPlayerState (avplayer_base.h)
    public const int AV_IDLE = 0;
    public const int AV_INITIALIZED = 1;
    public const int AV_PREPARED = 2;
    public const int AV_PLAYING = 3;
    public const int AV_PAUSED = 4;
    public const int AV_STOPPED = 5;
    public const int AV_COMPLETED = 6;
    public const int AV_RELEASED = 7;
    public const int AV_ERROR = 8;

    // AVPlayerSeekMode (avplayer_base.h)
    public const int AV_SEEK_NEXT_SYNC = 0;
    public const int AV_SEEK_PREVIOUS_SYNC = 1;
    public const int AV_SEEK_CLOSEST = 2;

    // AVPlaybackSpeed (avplayer_base.h)
    public const int AV_SPEED_FORWARD_0_75_X = 0;
    public const int AV_SPEED_FORWARD_1_00_X = 1;
    public const int AV_SPEED_FORWARD_1_25_X = 2;
    public const int AV_SPEED_FORWARD_1_75_X = 3;
    public const int AV_SPEED_FORWARD_2_00_X = 4;
    public const int AV_SPEED_FORWARD_0_50_X = 5;
    public const int AV_SPEED_FORWARD_1_50_X = 6;
    public const int AV_SPEED_FORWARD_3_00_X = 7;
    public const int AV_SPEED_FORWARD_0_25_X = 8;
    public const int AV_SPEED_FORWARD_0_125_X = 9;

    // AVPlayerOnInfoType (avplayer_base.h)
    public const int AV_INFO_TYPE_SEEKDONE = 0;
    public const int AV_INFO_TYPE_SPEEDDONE = 1;
    public const int AV_INFO_TYPE_BITRATEDONE = 2;
    public const int AV_INFO_TYPE_EOS = 3;
    public const int AV_INFO_TYPE_STATE_CHANGE = 4;
    public const int AV_INFO_TYPE_POSITION_UPDATE = 5;
    public const int AV_INFO_TYPE_MESSAGE = 6;
    public const int AV_INFO_TYPE_VOLUME_CHANGE = 7;
    public const int AV_INFO_TYPE_RESOLUTION_CHANGE = 8;
    public const int AV_INFO_TYPE_BUFFERING_UPDATE = 9;
    public const int AV_INFO_TYPE_DURATION_UPDATE = 14;

    // OH_AVErrCode
    public const int AV_ERR_OK = 0;
    public const int AV_ERR_INVALID_VAL = 3;
    public const int AV_ERR_UNSUPPORT = 9;

    public static MediaPlaybackState FromOhosState(int state) => state switch
    {
        AV_INITIALIZED => MediaPlaybackState.Opening,
        AV_PREPARED => MediaPlaybackState.Ready,
        AV_PLAYING => MediaPlaybackState.Playing,
        AV_PAUSED => MediaPlaybackState.Paused,
        AV_STOPPED => MediaPlaybackState.Stopped,
        AV_COMPLETED => MediaPlaybackState.Completed,
        AV_RELEASED => MediaPlaybackState.Disposed,
        AV_ERROR => MediaPlaybackState.Error,
        _ => MediaPlaybackState.Idle,
    };

    /// <summary>将连续倍速值量化为 HarmonyOS NDK 最接近的 <c>AVPlaybackSpeed</c> 档位。</summary>
    public static int ToOhosPlaybackSpeed(double rate)
    {
        if (rate <= 0.375) return AV_SPEED_FORWARD_0_25_X;
        if (rate <= 0.625) return AV_SPEED_FORWARD_0_50_X;
        if (rate <= 0.875) return AV_SPEED_FORWARD_0_75_X;
        if (rate <= 1.125) return AV_SPEED_FORWARD_1_00_X;
        if (rate <= 1.375) return AV_SPEED_FORWARD_1_25_X;
        if (rate <= 1.625) return AV_SPEED_FORWARD_1_50_X;
        if (rate <= 1.875) return AV_SPEED_FORWARD_1_75_X;
        if (rate <= 2.5) return AV_SPEED_FORWARD_2_00_X;
        return AV_SPEED_FORWARD_3_00_X;
    }

    public static int ToMilliseconds(TimeSpan position) =>
        position <= TimeSpan.Zero ? 0 : (int)Math.Min(int.MaxValue, Math.Round(position.TotalMilliseconds));
}

/// <summary>
/// HarmonyOS NDK <c>libavplayer.so</c>（API 11+）调用抽象层（design/32，D61）：
/// 默认由 <see cref="NativeOhosAVPlayerApi"/> 直接 P/Invoke 系统共享库，单元测试可注入纯托管替身。
/// </summary>
public abstract class OhosAVPlayerApi
{
    public abstract IntPtr Create();
    public virtual void SetCallbacks(IntPtr player, Action<int, int> onInfo, Action<int, string> onError) { }
    public virtual void ClearCallbacks(IntPtr player) { }
    public abstract int SetUrlSource(IntPtr player, string url);
    public virtual int SetFdSource(IntPtr player, int fd, long offset, long size) =>
        OhosMediaInteropMath.AV_ERR_UNSUPPORT;
    public abstract int SetVideoSurface(IntPtr player, IntPtr nativeWindow);
    public abstract int Prepare(IntPtr player);
    public abstract int Play(IntPtr player);
    public abstract int Pause(IntPtr player);
    public abstract int Stop(IntPtr player);
    public abstract int Reset(IntPtr player);
    public abstract int Seek(IntPtr player, int milliseconds, int seekMode);
    public abstract int SetVolume(IntPtr player, float leftVolume, float rightVolume);
    public abstract int SetPlaybackSpeed(IntPtr player, int speedEnum);
    public abstract int SetLooping(IntPtr player, bool looping);
    public abstract int SelectTrack(IntPtr player, int trackIndex);
    public abstract bool TryGetCurrentTime(IntPtr player, out int milliseconds);
    public abstract bool TryGetDuration(IntPtr player, out int milliseconds);
    public abstract bool TryGetVideoSize(IntPtr player, out int width, out int height);
    public abstract int Release(IntPtr player);
}

/// <summary>直接 P/Invoke HarmonyOS NDK <c>libavplayer.so</c> 的 AOT 安全实现。</summary>
internal sealed unsafe class NativeOhosAVPlayerApi : OhosAVPlayerApi
{
    const string LibAvPlayer = "libavplayer.so";

    [StructLayout(LayoutKind.Sequential)]
    struct NativeAVPlayerCallback
    {
        public IntPtr OnInfo;
        public IntPtr OnError;
    }

    static readonly ConcurrentDictionary<IntPtr, (Action<int, int> OnInfo, Action<int, string> OnError)> s_callbacks = new();

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_Create")]
    static extern IntPtr OH_AVPlayer_Create();

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_SetPlayerCallback")]
    static extern int OH_AVPlayer_SetPlayerCallback(IntPtr player, NativeAVPlayerCallback callback);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void NativeOnInfo(IntPtr player, int type, int extra)
    {
        if (s_callbacks.TryGetValue(player, out var entry))
        {
            try { entry.OnInfo(type, extra); } catch { }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void NativeOnError(IntPtr player, int errorCode, byte* errorMsg)
    {
        if (s_callbacks.TryGetValue(player, out var entry))
        {
            string msg = errorMsg != null ? (Marshal.PtrToStringUTF8((IntPtr)errorMsg) ?? string.Empty) : string.Empty;
            try { entry.OnError(errorCode, msg); } catch { }
        }
    }

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_SetURLSource")]
    static extern int OH_AVPlayer_SetURLSource(IntPtr player, byte* url);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_SetFDSource")]
    static extern int OH_AVPlayer_SetFDSource(IntPtr player, int fd, long offset, long size);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_SetVideoSurface")]
    static extern int OH_AVPlayer_SetVideoSurface(IntPtr player, IntPtr window);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_Prepare")]
    static extern int OH_AVPlayer_Prepare(IntPtr player);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_Play")]
    static extern int OH_AVPlayer_Play(IntPtr player);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_Pause")]
    static extern int OH_AVPlayer_Pause(IntPtr player);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_Stop")]
    static extern int OH_AVPlayer_Stop(IntPtr player);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_Reset")]
    static extern int OH_AVPlayer_Reset(IntPtr player);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_Seek")]
    static extern int OH_AVPlayer_Seek(IntPtr player, int mSeconds, int mode);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_SetVolume")]
    static extern int OH_AVPlayer_SetVolume(IntPtr player, float leftVolume, float rightVolume);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_SetPlaybackSpeed")]
    static extern int OH_AVPlayer_SetPlaybackSpeed(IntPtr player, int speed);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_SetLooping")]
    static extern int OH_AVPlayer_SetLooping(IntPtr player, byte loop);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_SelectTrack")]
    static extern int OH_AVPlayer_SelectTrack(IntPtr player, int index);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_GetCurrentTime")]
    static extern int OH_AVPlayer_GetCurrentTime(IntPtr player, int* currentTime);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_GetDuration")]
    static extern int OH_AVPlayer_GetDuration(IntPtr player, int* duration);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_GetVideoWidth")]
    static extern int OH_AVPlayer_GetVideoWidth(IntPtr player, int* videoWidth);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_GetVideoHeight")]
    static extern int OH_AVPlayer_GetVideoHeight(IntPtr player, int* videoHeight);

    [DllImport(LibAvPlayer, EntryPoint = "OH_AVPlayer_Release")]
    static extern int OH_AVPlayer_Release(IntPtr player);

    public override IntPtr Create()
    {
        try { return OH_AVPlayer_Create(); }
        catch { return IntPtr.Zero; }
    }

    public override void SetCallbacks(IntPtr player, Action<int, int> onInfo, Action<int, string> onError)
    {
        if (player == IntPtr.Zero) return;
        s_callbacks[player] = (onInfo, onError);
        var cb = new NativeAVPlayerCallback
        {
            OnInfo = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)&NativeOnInfo,
            OnError = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, byte*, void>)&NativeOnError,
        };
        try { OH_AVPlayer_SetPlayerCallback(player, cb); } catch { }
    }

    public override void ClearCallbacks(IntPtr player)
    {
        if (player != IntPtr.Zero) s_callbacks.TryRemove(player, out _);
    }

    public override int SetUrlSource(IntPtr player, string url)
    {
        int maxBytes = System.Text.Encoding.UTF8.GetMaxByteCount(url.Length) + 1;
        if (maxBytes <= 512)
        {
            Span<byte> buf = stackalloc byte[maxBytes];
            int n = System.Text.Encoding.UTF8.GetBytes(url.AsSpan(), buf);
            buf[n] = 0;
            fixed (byte* p = buf) return OH_AVPlayer_SetURLSource(player, p);
        }
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            int n = System.Text.Encoding.UTF8.GetBytes(url.AsSpan(), rented);
            rented[n] = 0;
            fixed (byte* p = rented) return OH_AVPlayer_SetURLSource(player, p);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public override int SetFdSource(IntPtr player, int fd, long offset, long size) =>
        OH_AVPlayer_SetFDSource(player, fd, offset, size);

    public override int SetVideoSurface(IntPtr player, IntPtr nativeWindow) =>
        OH_AVPlayer_SetVideoSurface(player, nativeWindow);

    public override int Prepare(IntPtr player) => OH_AVPlayer_Prepare(player);
    public override int Play(IntPtr player) => OH_AVPlayer_Play(player);
    public override int Pause(IntPtr player) => OH_AVPlayer_Pause(player);
    public override int Stop(IntPtr player) => OH_AVPlayer_Stop(player);
    public override int Reset(IntPtr player) => OH_AVPlayer_Reset(player);
    public override int Seek(IntPtr player, int milliseconds, int seekMode) => OH_AVPlayer_Seek(player, milliseconds, seekMode);
    public override int SetVolume(IntPtr player, float leftVolume, float rightVolume) => OH_AVPlayer_SetVolume(player, leftVolume, rightVolume);
    public override int SetPlaybackSpeed(IntPtr player, int speedEnum) => OH_AVPlayer_SetPlaybackSpeed(player, speedEnum);
    public override int SetLooping(IntPtr player, bool looping) => OH_AVPlayer_SetLooping(player, looping ? (byte)1 : (byte)0);
    public override int SelectTrack(IntPtr player, int trackIndex) => OH_AVPlayer_SelectTrack(player, trackIndex);

    public override bool TryGetCurrentTime(IntPtr player, out int milliseconds)
    {
        int ms = 0;
        if (OH_AVPlayer_GetCurrentTime(player, &ms) == OhosMediaInteropMath.AV_ERR_OK)
        {
            milliseconds = ms;
            return true;
        }
        milliseconds = 0;
        return false;
    }

    public override bool TryGetDuration(IntPtr player, out int milliseconds)
    {
        int ms = 0;
        if (OH_AVPlayer_GetDuration(player, &ms) == OhosMediaInteropMath.AV_ERR_OK)
        {
            milliseconds = ms;
            return true;
        }
        milliseconds = 0;
        return false;
    }

    public override bool TryGetVideoSize(IntPtr player, out int width, out int height)
    {
        int w = 0, h = 0;
        if (OH_AVPlayer_GetVideoWidth(player, &w) == OhosMediaInteropMath.AV_ERR_OK
            && OH_AVPlayer_GetVideoHeight(player, &h) == OhosMediaInteropMath.AV_ERR_OK
            && w > 0 && h > 0)
        {
            width = w;
            height = h;
            return true;
        }
        width = 0;
        height = 0;
        return false;
    }

    public override int Release(IntPtr player) => OH_AVPlayer_Release(player);
}
