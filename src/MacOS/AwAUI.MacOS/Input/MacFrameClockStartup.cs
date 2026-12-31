namespace AwAUI.MacOS;

/// <summary>首个 Metal 帧由 Show 同步派发。软件帧和后续动画仍由节拍源驱动。</summary>
internal struct MacFrameClockStartup
{
    bool _shown;
    public bool Initialized { get; set; }

    public void DidShow() => _shown = true;

    // 首次 Show 前 AppKit 尚未报告遮挡状态。Show 内部已置 visible，可以同步出帧；
    // 此后的隐藏和重新激活仍由原有的遮挡通知控制。
    public readonly bool DeferFrameUntilShow(bool metal, bool visible) => metal && !_shown && !visible;

    public readonly bool NeedsClock(bool requestedAndUnoccluded, bool metal) =>
        requestedAndUnoccluded && (!metal || _shown);
}
