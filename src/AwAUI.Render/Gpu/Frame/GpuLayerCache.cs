using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Render.Compositing;
using AwAUI.Render.Rhi;
using AwAUI.Scene;

namespace AwAUI.Render.Gpu.Frame;

/// <summary>
/// GPU 保留层离屏纹理缓存（design/18「保留层」）：按 <see cref="LayerId"/> 缓存每层的离屏纹理，
/// 校验 <see cref="DisplayList"/> 引用、位图的当前版本、内容边界与设备缩放；
/// 超出显存预算或长时间未使用的层按 LRU 淘汰，并在安全帧间隔（<see cref="RetiredDelayFrames"/>）后释放纹理。
/// </summary>
internal sealed class GpuLayerCache : IDisposable
{
    /// <summary>保留层缓存的默认显存预算（32 MB）。</summary>
    public const long DefaultBudgetBytes = 32L << 20;

    /// <summary>未访问帧数超过此值时自动淘汰。</summary>
    public const long MaxAgeFrames = 30;

    /// <summary>纹理替换/淘汰后延迟释放的帧数（覆盖 MaxFramesInFlight）。</summary>
    const long RetiredDelayFrames = 4;

    public sealed class Entry
    {
        public GpuTexture Texture = null!;
        public DisplayList Content = DisplayList.Empty;
        public BitmapDependencies? Images;
        public Rect ContentRect;
        public double Scale;
        public long LastUsedFrame;
        public long ByteSize;
    }

    readonly Dictionary<LayerId, Entry> _entries = new();
    readonly List<(GpuTexture Texture, long RetiredFrame)> _retired = new();
    readonly List<LayerId> _expired = new();
    long _totalBytes;

    public GpuLayerCache(long budgetBytes = DefaultBudgetBytes)
    {
        BudgetBytes = budgetBytes > 0 ? budgetBytes : DefaultBudgetBytes;
    }

    public long BudgetBytes { get; private set; }
    public int Count => _entries.Count;
    public long Bytes => _totalBytes;
    internal int RetiredCount => _retired.Count;

    /// <summary>动态调整保留层缓存的显存预算，并立即淘汰超预算的旧条目。</summary>
    public void SetBudgetBytes(long budgetBytes, long currentFrame)
    {
        BudgetBytes = budgetBytes > 0 ? budgetBytes : DefaultBudgetBytes;
        while (_totalBytes > BudgetBytes && _entries.Count > 0)
        {
            LayerId oldestId = default;
            long oldestFrame = long.MaxValue;
            bool found = false;
            foreach (var pair in _entries)
            {
                if (!found || pair.Value.LastUsedFrame < oldestFrame)
                {
                    oldestId = pair.Key;
                    oldestFrame = pair.Value.LastUsedFrame;
                    found = true;
                }
            }
            if (!found) break;
            Evict(oldestId, currentFrame);
        }
    }

    public bool TryGet(LayerId id, DisplayList content, Rect contentRect, double scale, long frame, out Entry entry)
    {
        if (_entries.TryGetValue(id, out var cached)
            && ReferenceEquals(cached.Content, content)
            && cached.ContentRect == contentRect
            && cached.Scale == scale
            && (cached.Images is null || cached.Images.IsCurrent()))
        {
            cached.LastUsedFrame = frame;
            entry = cached;
            return true;
        }
        entry = null!;
        return false;
    }

    public Entry Store(LayerId id, GpuTexture texture, DisplayList content, Rect contentRect, double scale, long frame)
    {
        if (_entries.TryGetValue(id, out var existing))
        {
            _totalBytes -= existing.ByteSize;
            _retired.Add((existing.Texture, frame));
            _entries.Remove(id);
        }

        long bytes = (long)texture.Width * texture.Height * GpuTexture.BytesPerPixel(texture.Format);
        var entry = new Entry
        {
            Texture = texture,
            Content = content,
            Images = BitmapDependencies.Capture(content),
            ContentRect = contentRect,
            Scale = scale,
            LastUsedFrame = frame,
            ByteSize = bytes,
        };
        _entries[id] = entry;
        _totalBytes += bytes;
        return entry;
    }

    public void EndFrame(long frame)
    {
        if (_retired.Count == 0 && _entries.Count == 0) return;

        for (int i = _retired.Count - 1; i >= 0; i--)
        {
            if (frame - _retired[i].RetiredFrame >= RetiredDelayFrames)
            {
                _retired[i].Texture.Dispose();
                _retired.RemoveAt(i);
            }
        }

        _expired.Clear();
        foreach (var pair in _entries)
        {
            if (frame - pair.Value.LastUsedFrame > MaxAgeFrames)
                _expired.Add(pair.Key);
        }
        for (int i = 0; i < _expired.Count; i++)
            Evict(_expired[i], frame);
        _expired.Clear();

        while (_totalBytes > BudgetBytes && _entries.Count > 0)
        {
            LayerId oldestId = default;
            long oldestFrame = long.MaxValue;
            bool found = false;
            foreach (var pair in _entries)
            {
                if (pair.Value.LastUsedFrame >= frame) continue;
                if (!found || pair.Value.LastUsedFrame < oldestFrame)
                {
                    oldestId = pair.Key;
                    oldestFrame = pair.Value.LastUsedFrame;
                    found = true;
                }
            }
            if (!found) break;
            Evict(oldestId, frame);
        }
    }

    void Evict(LayerId id, long frame)
    {
        if (!_entries.TryGetValue(id, out var entry)) return;
        _totalBytes -= entry.ByteSize;
        _entries.Remove(id);
        if (frame - entry.LastUsedFrame >= RetiredDelayFrames)
            entry.Texture.Dispose();
        else
            _retired.Add((entry.Texture, frame));
    }

    /// <summary>
    /// 回收保留层显存。<paramref name="aggressive"/> 为 <c>false</c> 时释放已过安全延迟的淘汰纹理并驱逐未在 <paramref name="currentFrame"/> 使用的层；
    /// 为 <c>true</c> 时（调用方已等待 GPU 空闲）立即释放全部活跃与待回收纹理，下一帧按需重建可见层。
    /// </summary>
    public void Trim(long currentFrame, bool aggressive)
    {
        if (aggressive)
        {
            Clear();
            return;
        }

        for (int i = _retired.Count - 1; i >= 0; i--)
        {
            if (currentFrame - _retired[i].RetiredFrame >= RetiredDelayFrames)
            {
                _retired[i].Texture.Dispose();
                _retired.RemoveAt(i);
            }
        }

        _expired.Clear();
        foreach (var pair in _entries)
        {
            if (pair.Value.LastUsedFrame < currentFrame)
                _expired.Add(pair.Key);
        }
        for (int i = 0; i < _expired.Count; i++)
            Evict(_expired[i], currentFrame);
        _expired.Clear();
    }

    public void Clear()
    {
        foreach (var entry in _entries.Values)
            entry.Texture.Dispose();
        _entries.Clear();
        for (int i = 0; i < _retired.Count; i++)
            _retired[i].Texture.Dispose();
        _retired.Clear();
        _totalBytes = 0;
    }

    public void Dispose() => Clear();
}
