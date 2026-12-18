using System;
using System.Runtime.CompilerServices;

namespace AwAUI.Wayland;

/// <summary>
/// 合成器可同时持有两个已提交的缓冲区。第三个按需分配，用来合并等待 release 期间产生的帧。
/// 所有状态均由 Wayland 事件线程更新；尺寸切换不会提前释放合成器持有的槽位。
/// </summary>
internal sealed class WaylandShmQueue
{
    public const int Capacity = 3;
    readonly DamageHistory[] _stale = new DamageHistory[Capacity];
    PixelRect _damage;
    int _busy;
    int _pending = -1;
    public int LastDrawn { get; private set; } = -1;
    public bool HasPending => _pending >= 0;

    public int WritableSlot()
    {
        if (LastDrawn >= 0 && (_busy & (1 << LastDrawn)) == 0)
            return LastDrawn;
        if ((_busy & 1) == 0) return 0;
        if ((_busy & 2) == 0) return 1;
        return 2;
    }

    // 相隔很远的两处小改动不应触发整屏复制。历史只供本地追帧使用，向合成器仍一次报告外接矩形。
    const int MaxRegions = 8;
    [InlineArray(MaxRegions)]
    struct Regions { PixelRect _first; }

    struct DamageHistory
    {
        public Regions Rects;
        public int Count;

        public void Add(PixelRect damage)
        {
            if (damage.IsEmpty) return;
            for (int i = 0; i < Count;)
            {
                var region = Rects[i];
                var bounds = region.Union(damage);
                if (bounds == region) return;
                if (Area(bounds) > Area(region) + Area(damage))
                {
                    i++;
                    continue;
                }
                damage = bounds;
                Rects[i] = Rects[--Count];
            }
            // 合成器长时间持有旧帧时限制空间和每次锁定的复制次数。
            if (Count == MaxRegions)
            {
                foreach (var region in Rects) damage = damage.Union(region);
                Count = 0;
            }
            Rects[Count++] = damage;
        }

        static long Area(PixelRect rect) => (long)rect.Width * rect.Height;
    }

    public ReadOnlySpan<PixelRect> Stale(int slot)
    {
        ref var history = ref _stale[slot];
        return history.Rects[..history.Count];
    }

    public PixelRect TakeDamage()
    {
        var damage = _damage;
        _damage = default;
        return damage;
    }

    public bool Submit(int slot, PixelRect damage)
    {
        for (int i = 0; i < Capacity; i++)
        {
            if (i == slot) _stale[i].Count = 0;
            else _stale[i].Add(damage);
        }
        _damage = _damage.Union(damage);
        LastDrawn = slot;
        if ((_busy & (_busy - 1)) != 0)
        {
            _pending = slot;
            return false;
        }
        _busy |= 1 << slot;
        return true;
    }

    public int Release(int slot)
    {
        _busy &= ~(1 << slot);
        int ready = _pending;
        if (ready >= 0)
        {
            _pending = -1;
            _busy |= 1 << ready;
        }
        return ready;
    }

    public void Reset()
    {
        _busy = 0;
        DiscardContent();
    }

    public void DiscardContent()
    {
        LastDrawn = _pending = -1;
        _damage = default;
        Array.Clear(_stale);
    }
}
