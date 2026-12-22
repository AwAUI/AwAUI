namespace AwAUI.Rhi.Gles;

/// <summary>
/// 渲染错误的容忍额度（纯逻辑，可单元测试）。上下文仍然有效时，一次 GL 错误多半只影响这一帧
/// （首次创建某个资源、驱动的偶发错误），重画即可恢复；为它永久改用软件渲染，手机上每帧会从约 1 ms 变成 15 ms 以上。
/// 短时间内反复失败才说明这台设备确实画不了，此时放弃 GPU。
/// </summary>
internal sealed class GlesFailureBudget
{
    /// <summary>没有被足够多的成功帧隔开的失败达到这个次数时放弃 GPU。</summary>
    public const int MaxFailures = 3;

    /// <summary>连续成功这么多帧之后，之前的失败不再计入。</summary>
    public const int RecoveryFrames = 120;

    int _successes;

    /// <summary>当前计入的失败次数。</summary>
    public int Failures { get; private set; }

    /// <summary>记录一次失败；返回 true 表示额度用尽，应改用软件渲染。</summary>
    public bool RecordFailure()
    {
        _successes = 0;
        return ++Failures >= MaxFailures;
    }

    /// <summary>记录一帧成功。</summary>
    public void RecordSuccess()
    {
        if (Failures == 0 || ++_successes < RecoveryFrames) return;
        Failures = 0;
        _successes = 0;
    }
}
