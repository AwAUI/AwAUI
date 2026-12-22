using System;
using System.Collections.Generic;

namespace AwAUI.MacOS;

/// <summary>
/// <c>MacDispatcher</c> 的队列部分（不依赖 AppKit，可在普通 .NET 上测试）。一次 drain 执行到队列为空，包括执行期间新投递的操作。
/// 某个操作抛出异常时，异常照常向外传播，剩余的操作安排到下一次 drain。
/// </summary>
internal sealed class MacDispatchQueue
{
    readonly Queue<Action> _queue = new();
    readonly Action _requestDrain;
    bool _scheduled;

    /// <param name="requestDrain">安排一次 <see cref="Drain"/>；在锁外调用，可能来自任意线程。</param>
    public MacDispatchQueue(Action requestDrain) => _requestDrain = requestDrain;

    public void Post(Action action)
    {
        bool schedule;
        lock (_queue)
        {
            _queue.Enqueue(action);
            schedule = !_scheduled;
            _scheduled = true;
        }
        if (schedule) _requestDrain();
    }

    public void Drain()
    {
        try
        {
            while (true)
            {
                Action a;
                lock (_queue)
                {
                    if (_queue.Count == 0) { _scheduled = false; return; }
                    a = _queue.Dequeue();
                }
                a();
            }
        }
        catch
        {
            // _scheduled 停在 true 的话，之后的 Post 都不会再安排 drain，UI 线程就再也收不到任何投递
            bool more;
            lock (_queue) _scheduled = more = _queue.Count > 0;
            if (more) _requestDrain();
            throw;
        }
    }
}
