namespace AwAUI.MacOS;

/// <summary>首个 Metal 帧由 Show 同步派发。软件帧和后续动画仍由节拍源驱动。</summary>
internal struct MacFrameClockStartup
{
    bool _shown;
    public bool Initialized { get; set; }

    public void DidShow() => _shown = true;

    public readonly bool NeedsClock(bool requestedAndUnoccluded, bool metal) =>
        requestedAndUnoccluded && (!metal || _shown);
}
