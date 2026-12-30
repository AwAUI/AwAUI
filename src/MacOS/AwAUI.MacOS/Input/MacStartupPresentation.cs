namespace AwAUI.MacOS;

/// <summary>启动窗口同步提交的临时状态。仅收到宿主的成功通知才允许提交可见窗口。</summary>
internal struct MacStartupPresentation(nint layer)
{
    enum Phase : byte { Idle, Pending, Prepared, Presented }

    Phase _phase = Phase.Pending;
    bool _restore;

    public readonly bool Pending => _phase is Phase.Pending or Phase.Prepared;

    public readonly bool CanPrepare(nint currentLayer) => _phase == Phase.Pending && currentLayer == layer;

    public void Prepare(bool alreadyTransactional)
    {
        _restore = !alreadyTransactional;
        _phase = Phase.Prepared;
    }

    public void OnPresented()
    {
        if (_phase == Phase.Prepared) _phase = Phase.Presented;
    }

    public readonly bool CanFlush(nint currentLayer, bool visible, bool liveResize) =>
        _phase == Phase.Presented && currentLayer == layer && visible && !liveResize;

    // 拖动缩放已接管这个属性，或者回调关闭窗口 / 切换到其他层时，不再访问旧层。
    public bool End(nint currentLayer, bool liveResize)
    {
        bool restore = _restore && currentLayer == layer && !liveResize;
        this = default;
        return restore;
    }
}
