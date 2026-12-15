namespace AwAUI.Graphics;

/// <summary>软件光栅化的诊断样本。时间单位为 <see cref="System.Diagnostics.Stopwatch"/> tick。</summary>
/// <param name="LockTicks">取得帧缓冲的时间，与光栅化分开计时。</param>
/// <param name="RasterTicks">软件光栅化或场景合成的时间，不包含锁缓冲或呈现。</param>
/// <param name="RasterAreaPixels">实际选择重放的设备像素面积，不是混合操作数。</param>
/// <param name="ShiftPixels">滚动复用时在帧缓冲内部搬移的像素数。</param>
public readonly record struct SoftwareRasterTiming(long LockTicks, long RasterTicks, long RasterAreaPixels, long ShiftPixels);

/// <summary>仅用于诊断的可选表面能力，不参与帧缓冲提交或损伤传播。</summary>
public interface ISoftwareRasterTimingSink
{
    /// <summary>在软件渲染完成后、帧缓冲释放前记录样本。实现不得改变呈现行为。</summary>
    void RecordSoftwareRasterTiming(in SoftwareRasterTiming timing);
}
