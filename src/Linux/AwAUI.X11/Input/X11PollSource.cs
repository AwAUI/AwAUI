using System;
using System.Runtime.InteropServices;

namespace AwAUI.X11;

/// <summary>
/// 与 Linux <c>struct pollfd</c> 及 GLib <c>GPollFD</c> 布局完全一致的文件描述符轮询项（8 字节）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct X11PollDescriptor
{
    public int Fd;
    public short Events;
    public short Revents;
}

/// <summary>
/// 可并入 <see cref="X11Platform"/> 主循环单次 <c>poll</c> 阻塞等待的外部事件源（例如 GLib 默认上下文）。
/// 相比定时轮询（<see cref="X11Platform.RegisterLoopPump"/>），事件到达时立即唤醒且空闲时无需定时空转。
/// </summary>
public abstract class X11PollSource
{
    /// <summary>
    /// 准备本轮等待：获取外部上下文所有权并返回本轮关注的描述符与超时时间（毫秒；负值表示无期限）。
    /// 返回 <c>true</c> 时，无论后续是否阻塞，主循环都保证在同线程调用一次 <see cref="Complete"/>；
    /// 返回 <c>false</c> 表示暂未能获取上下文所有权，主循环将以短暂超时重试而不调用 <see cref="Complete"/>。
    /// </summary>
    public abstract bool Prepare(out X11PollDescriptor[] fds, out int count, out int timeoutMs);

    /// <summary>
    /// 完成本轮等待：接收与 <see cref="Prepare"/> 相同顺序和数量、已由 <c>poll</c> 回填 <see cref="X11PollDescriptor.Revents"/>
    /// 的描述符切片，按需派发就绪事件并释放上下文所有权。<paramref name="polled"/> 为 <c>false</c> 时表示本轮未成功完成
    /// <c>poll</c>（例如 <c>EINTR</c> 或前置异常），只释放所有权、不派发。
    /// </summary>
    public abstract void Complete(ReadOnlySpan<X11PollDescriptor> polledFds, bool polled);
}

/// <summary>
/// 将 X11 连接 fd、dispatcher 唤醒管道 fd 与任意数量的 <see cref="X11PollSource"/> 合并为单次 <c>poll</c> 的纯逻辑协调器。
/// 无原生依赖，便于在所有平台上进行边界回归测试。
/// </summary>
internal sealed class X11PollCoordinator
{
    internal const int ReservedFds = 2;
    internal const int AcquireRetryTimeoutMs = 10;

    internal delegate int PollFunction(X11PollDescriptor[] fds, int count, int timeoutMs);

    struct PreparedSlice
    {
        public X11PollSource Source;
        public int Offset;
        public int Count;
    }

    X11PollDescriptor[] _fds = new X11PollDescriptor[16];
    PreparedSlice[] _prepared = new PreparedSlice[4];

    public int RunWait(
        int xFd,
        int wakeFd,
        short pollInFlag,
        int hostTimeoutMs,
        bool hasImmediateHostWork,
        ReadOnlySpan<X11PollSource> sources,
        PollFunction pollFunc,
        out short xRevents,
        out short wakeRevents)
    {
        xRevents = 0;
        wakeRevents = 0;

        if (_prepared.Length < sources.Length)
            _prepared = new PreparedSlice[Math.Max(_prepared.Length * 2, sources.Length)];

        int preparedCount = 0;
        int totalFds = ReservedFds;
        int effectiveTimeout = hasImmediateHostWork ? 0 : hostTimeoutMs;
        bool anyAcquireFailed = false;
        bool polled = false;

        try
        {
            for (int i = 0; i < sources.Length; i++)
            {
                var source = sources[i];
                if (!source.Prepare(out var srcFds, out int srcCount, out int srcTimeout))
                {
                    anyAcquireFailed = true;
                    continue;
                }

                // Prepare 返回 true 说明已取得外部上下文所有权：第一时间登记，确保即使后续校验或扩容抛异常也能在 finally 释放。
                int slot = preparedCount++;
                _prepared[slot] = new PreparedSlice
                {
                    Source = source,
                    Offset = 0,
                    Count = 0,
                };

                if (srcCount < 0) srcCount = 0;
                if (srcCount > 0 && (srcFds is null || srcCount > srcFds.Length))
                    throw new ArgumentOutOfRangeException(nameof(sources), "X11PollSource.Prepare returned a descriptor count exceeding its buffer length.");

                int offset = totalFds;
                EnsureFdCapacity(offset + srcCount);
                for (int j = 0; j < srcCount; j++)
                {
                    var d = srcFds![j];
                    d.Revents = 0;
                    _fds[offset + j] = d;
                }
                totalFds = offset + srcCount;

                _prepared[slot].Offset = offset;
                _prepared[slot].Count = srcCount;

                if (srcTimeout >= 0 && (effectiveTimeout < 0 || srcTimeout < effectiveTimeout))
                    effectiveTimeout = srcTimeout;
            }

            if (anyAcquireFailed && (effectiveTimeout < 0 || effectiveTimeout > AcquireRetryTimeoutMs))
                effectiveTimeout = AcquireRetryTimeoutMs;

            // 若没有任何外部源准备好且宿主已有立即可做的工作，则跳过无意义的 0ms poll
            if (preparedCount == 0 && (hasImmediateHostWork || effectiveTimeout == 0))
                return 0;

            _fds[0] = new X11PollDescriptor { Fd = xFd, Events = pollInFlag, Revents = 0 };
            _fds[1] = new X11PollDescriptor { Fd = wakeFd, Events = pollInFlag, Revents = 0 };

            int result = pollFunc(_fds, totalFds, effectiveTimeout);
            if (result >= 0)
            {
                xRevents = _fds[0].Revents;
                wakeRevents = _fds[1].Revents;
                polled = true;
            }
            return result;
        }
        finally
        {
            Exception? firstError = null;
            for (int i = 0; i < preparedCount; i++)
            {
                var slice = _prepared[i];
                _prepared[i] = default;
                try
                {
                    slice.Source.Complete(_fds.AsSpan(slice.Offset, slice.Count), polled);
                }
                catch (Exception ex)
                {
                    firstError ??= ex;
                }
            }
            if (firstError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstError).Throw();
        }
    }

    void EnsureFdCapacity(int required)
    {
        if (required <= _fds.Length) return;
        Array.Resize(ref _fds, Math.Max(_fds.Length * 2, required));
    }
}
