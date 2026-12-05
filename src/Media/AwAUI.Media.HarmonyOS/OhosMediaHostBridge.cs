namespace AwAUI.Media.HarmonyOS;

/// <summary>
/// HarmonyOS ArkTS 宿主层视频表面桥接抽象（design/32，D61）：
/// 仅在 <see cref="MediaKind.Video"/> 模式下使用，负责在 ArkUI <c>Stack</c> 覆盖层创建/销毁
/// 带 <c>mediaTag</c> 的 <c>XComponent</c> 槽位并在 <c>onLoad</c> 就绪后回调
/// <see cref="OhosMediaBackend.NotifyVideoSurfaceReady"/> 传入 <c>OHNativeWindow*</c>。
/// 纯音频播放完全不经过此桥，100% 走 C# NativeAOT → <c>libavplayer.so</c>。
/// </summary>
public abstract class OhosMediaHostBridge
{
    public virtual void CreateVideoSurfaceSlot(string mediaTag, VideoStretch initialStretch) { }
    public virtual void UpdateVideoStretch(string mediaTag, VideoStretch stretch) { }
    public virtual void DestroyVideoSurfaceSlot(string mediaTag) { }
}

internal sealed class DefaultOhosMediaHostBridge : OhosMediaHostBridge
{
}
