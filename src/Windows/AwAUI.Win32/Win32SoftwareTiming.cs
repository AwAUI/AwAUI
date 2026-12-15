using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using AwAUI.Graphics;

namespace AwAUI.Win32;

internal enum SoftwareBlitOrigin { Paint, OutsidePaint, ReentrantPaint }

/// <summary>按窗口关联软件光栅化与 GDI 复制；诊断状态不参与选择呈现区域。</summary>
internal sealed class Win32SoftwareTiming
{
    const string CsvPathVariable = "AWAUI_WIN32_SOFTWARE_TIMING_CSV";
    const string FlushVariable = "AWAUI_WIN32_SOFTWARE_TIMING_FLUSH";
    static readonly Lazy<CsvSink?> s_csv = new(OpenCsv);
    static readonly double s_tickToMs = 1000d / Stopwatch.Frequency;

    readonly CsvSink _csv;
    SoftwareRasterTiming _raster;
    int _rasterCount;

    Win32SoftwareTiming(CsvSink csv) => _csv = csv;

    public static Win32SoftwareTiming? Create() => s_csv.Value is { } csv ? new Win32SoftwareTiming(csv) : null;

    public bool SynchronizeGdi => _csv.SynchronizeGdi;

    public void ResetRaster()
    {
        _raster = default;
        _rasterCount = 0;
    }

    public void RecordRaster(in SoftwareRasterTiming timing)
    {
        _raster = new SoftwareRasterTiming(_raster.LockTicks + timing.LockTicks, _raster.RasterTicks + timing.RasterTicks,
            _raster.RasterAreaPixels + timing.RasterAreaPixels, _raster.ShiftPixels + timing.ShiftPixels);
        _rasterCount++;
    }

    public void RecordCopy(IntPtr hwnd, SoftwareBlitOrigin origin, long windowPixels, long copyPixels, long bitBltTicks,
        long? beforeFlushTicks, long? afterFlushTicks, bool success)
    {
        // 重入 WM_PAINT 只拷贝暴露区；外层帧尚未呈现，不能取走外层光栅样本。
        bool consumeRaster = origin != SoftwareBlitOrigin.ReentrantPaint;
        int rasterCount = consumeRaster ? _rasterCount : 0;
        var raster = rasterCount > 0 ? _raster : default;
        if (consumeRaster) ResetRaster();

        var kind = origin switch
        {
            SoftwareBlitOrigin.Paint => "paint",
            SoftwareBlitOrigin.OutsidePaint => "outside_paint",
            _ => "reentrant_paint",
        };
        long copyTicks = bitBltTicks + (afterFlushTicks ?? 0);
        long measuredTicks = raster.RasterTicks + copyTicks;
        double? share = rasterCount > 0 && success && measuredTicks > 0 ? 100d * copyTicks / measuredTicks : null;
        _csv.Write(FormattableString.Invariant(
            $"0x{hwnd.ToInt64():X},{kind},{rasterCount},{windowPixels},{raster.RasterAreaPixels},{raster.ShiftPixels},{copyPixels},{(copyPixels == windowPixels ? 1 : 0)},{raster.LockTicks * s_tickToMs:F5},{raster.RasterTicks * s_tickToMs:F5},{bitBltTicks * s_tickToMs:F5},{beforeFlushTicks * s_tickToMs:F5},{afterFlushTicks * s_tickToMs:F5},{share:F3},{(success ? 1 : 0)}"));
    }

    static CsvSink? OpenCsv()
    {
        try
        {
            string? path = Environment.GetEnvironmentVariable(CsvPathVariable);
            if (string.IsNullOrWhiteSpace(path)) return null;
            bool flush = Environment.GetEnvironmentVariable(FlushVariable) == "1";
            var csv = new CsvSink(path, flush);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => csv.Close();
            return csv;
        }
        catch (Exception e) when (IsOutputFailure(e))
        {
            // 无法写日志不应影响窗口。WinExe 通常没有 stderr。
            try { Console.Error.WriteLine($"[AwAUI.Win32] Software timing disabled: {e.Message}"); } catch { }
            return null;
        }
    }

    static bool IsOutputFailure(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    sealed class CsvSink
    {
        readonly object _gate = new();
        StreamWriter? _writer;
        int _unflushed;

        public CsvSink(string path, bool synchronizeGdi)
        {
            SynchronizeGdi = synchronizeGdi;
            var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            try
            {
                writer.WriteLine("hwnd,origin,raster_count,window_pixels,raster_pixels,shift_pixels,copy_pixels,full_copy,lock_ms,raster_ms,bitblt_ms,gdi_preflush_ms,gdi_postflush_ms,copy_share_pct,success");
                writer.Flush();
                _writer = writer;
            }
            catch
            {
                writer.Dispose();
                throw;
            }
        }

        public bool SynchronizeGdi { get; }

        public void Write(string line)
        {
            lock (_gate)
            {
                if (_writer is not { } writer) return;
                try
                {
                    writer.WriteLine(line);
                    if (++_unflushed >= 64)
                    {
                        writer.Flush();
                        _unflushed = 0;
                    }
                }
                catch (Exception e) when (IsOutputFailure(e)) { Close(); }
            }
        }

        public void Close()
        {
            lock (_gate)
            {
                var writer = _writer;
                _writer = null;
                try { writer?.Dispose(); } catch (Exception e) when (IsOutputFailure(e)) { }
            }
        }
    }
}
