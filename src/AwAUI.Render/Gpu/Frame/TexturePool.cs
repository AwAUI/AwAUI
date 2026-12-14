using System;
using System.Collections.Generic;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

/// <summary>
/// 离屏纹理池（图层与目标拷贝）。按「能装下且面积不超过 4 倍」挑选空闲纹理，新建时边长向上取整到 256，
/// 让尺寸逐帧变化（动画）的图层也能复用。帧结束时全部归还：同一队列上的命令按序执行，下一帧复用是安全的。
/// 长时间未用的纹理被释放。
/// </summary>
internal sealed class TexturePool : IDisposable
{
    sealed class Entry
    {
        public GpuTexture Texture = null!;
        public long LastUsed;
        public bool InUse;
    }

    readonly GpuDevice _device;
    readonly List<Entry> _entries = new();
    long _lastFrame;

    public TexturePool(GpuDevice device) => _device = device;

    public int Count => _entries.Count;

    public GpuTexture Rent(int width, int height, GpuTextureFormat format, long frame)
    {
        if (frame > _lastFrame) _lastFrame = frame;
        Entry? best = null;
        int max = _device.Capabilities.MaxTextureSize;
        int alignedW = Math.Min(max, Math.Max(width, Align(width)));
        int alignedH = Math.Min(max, Math.Max(height, Align(height)));
        long need = (long)width * height;
        // 至少允许复用与本次新分配同规格（alignedW × alignedH）的空闲纹理，避免细长区域（如 1280×60 对齐到 1280×256）
        // 因 area > need * 4 而拒绝复用自己刚分配的纹理导致逐帧重建。
        long maxReuseArea = Math.Max(need * 4, (long)alignedW * alignedH);
        foreach (var e in _entries)
        {
            var t = e.Texture;
            if (e.InUse || t.Format != format || t.Width < width || t.Height < height) continue;
            long area = (long)t.Width * t.Height;
            if (area > maxReuseArea && area > 256 * 256) continue;
            if (best is null || area < (long)best.Texture.Width * best.Texture.Height) best = e;
        }
        if (best is null)
        {
            best = new Entry
            {
                Texture = _device.CreateTexture(new GpuTextureDesc(alignedW, alignedH, format, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "AwAUI offscreen")),
            };
            _entries.Add(best);
        }
        best.InUse = true;
        best.LastUsed = frame;
        return best.Texture;
    }

    static int Align(int v) => (v + 255) & ~255;

    /// <summary>归还一张租用的纹理（本帧之后录制的命令可以复用它）。</summary>
    public void Return(GpuTexture texture)
    {
        foreach (var e in _entries)
            if (ReferenceEquals(e.Texture, texture)) { e.InUse = false; return; }
    }

    public void ReturnAll()
    {
        foreach (var e in _entries) e.InUse = false;
    }

    /// <summary>空闲离屏纹理总显存上限（字节）；超出时按最久未用优先回收，避免关闭全屏弹窗/浮层后长期滞留数十 MB 显存。</summary>
    internal const long MaxIdleBytes = 6L << 20;

    /// <summary>释放 <paramref name="maxAge"/> 帧内没有用过的纹理，并将剩余空闲显存收敛到 <see cref="MaxIdleBytes"/> 以内。</summary>
    public void Trim(long frame, long maxAge)
    {
        if (frame > _lastFrame) _lastFrame = frame;
        long idleBytes = 0;
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            var e = _entries[i];
            if (!e.InUse && frame - e.LastUsed > maxAge)
            {
                e.Texture.Dispose();
                _entries.RemoveAt(i);
            }
            else if (!e.InUse)
            {
                idleBytes += TextureBytes(e.Texture);
            }
        }
        while (idleBytes > MaxIdleBytes)
        {
            int oldest = -1;
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                // 留出在途帧（MaxFramesInFlight = 3）余量，避免回收 GPU 仍在执行的离屏纹理
                if (e.InUse || frame - e.LastUsed < 4) continue;
                if (oldest < 0 || e.LastUsed < _entries[oldest].LastUsed) oldest = i;
            }
            if (oldest < 0) break;
            idleBytes -= TextureBytes(_entries[oldest].Texture);
            _entries[oldest].Texture.Dispose();
            _entries.RemoveAt(oldest);
        }
    }

    /// <summary>
    /// 释放池中全部未租用纹理。<paramref name="includeRecent"/> 为 <c>false</c> 时保留最近在途窗口（3 帧）内使用过的纹理；
    /// 为 <c>true</c> 时（调用方已等待 GPU 空闲）立即释放全部空闲纹理。
    /// </summary>
    public void TrimAllIdle(bool includeRecent = false)
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            var e = _entries[i];
            if (e.InUse) continue;
            if (!includeRecent && _lastFrame - e.LastUsed < 4) continue;
            e.Texture.Dispose();
            _entries.RemoveAt(i);
        }
    }

    static long TextureBytes(GpuTexture t) => (long)t.Width * t.Height * GpuTexture.BytesPerPixel(t.Format);

    public void Dispose()
    {
        foreach (var e in _entries) e.Texture.Dispose();
        _entries.Clear();
    }
}
