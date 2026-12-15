# Measure Windows software rasterization and BitBlt

Use this opt-in probe to find out how much of a **partially rasterized** frame is spent copying the DIB to the window. It does not change damage handling, the framebuffer submission contract, or the D3D11 renderer.

## Capture a trace

On Windows, start the app with its software renderer enabled. The desktop templates accept `--software`; for other apps, use `.UseSoftwareRenderer()`.

```powershell
$env:AWAUI_WIN32_SOFTWARE_TIMING_CSV = Join-Path $env:TEMP ("awaui-software-{0}.csv" -f [Guid]::NewGuid())
# Optional: separately time GDI's batch completion, not just the BitBlt call.
$env:AWAUI_WIN32_SOFTWARE_TIMING_FLUSH = '1'
dotnet run -c Release --project samples/TitleBarDemo/TitleBarDemo.csproj -- --software
```

In the app, type into a text field or update a small counter to exercise local redraws. Close the app normally before reading the CSV so the buffered rows are flushed. Run with a new CSV path for each capture; an existing file is never overwritten.

| CSV column | What it measures |
|---|---|
| `raster_ms` | Wall time spent in software rasterization (or software scene compositing), including any internal scroll pixel shift, but excluding the framebuffer lock and Win32 copy. |
| `lock_ms` | Time to lock the DIB, including the normal `GdiFlush` before CPU writes. |
| `raster_pixels`, `shift_pixels` | Area actually selected for repaint after clipping and normalizing the damage rectangles, and pixels moved within the DIB for scrolling. These counts do not measure shading operations. |
| `bitblt_ms` | Time in the `BitBlt` API call. This may only measure submission of batched GDI work. |
| `gdi_preflush_ms`, `gdi_postflush_ms` | Only present in synchronized mode. The first drain clears earlier GDI work; the second waits for this thread's GDI batch after `BitBlt`. Synchronized mode changes GDI batching for measurement, and neither time measures DWM composition or display latency. |
| `window_pixels`, `copy_pixels`, `full_copy` | Window DIB area, requested `BitBlt` rectangle area, and whether the copy covers the whole DIB. These are geometric counts, not measured memory bandwidth. |
| `copy_share_pct` | `(bitblt_ms + gdi_postflush_ms) / (raster_ms + bitblt_ms + gdi_postflush_ms) × 100`, with a blank post-flush treated as zero. Blank for unpaired or failed copies. This is a share of the measured stages, not of total frame time. |

Unset `AWAUI_WIN32_SOFTWARE_TIMING_FLUSH` for a capture without extra GDI flushes. In that mode the copy share is **call time only**. Run both modes on the same workload to see how much the synchronous probe changes the result.

## Isolate partial rasterization followed by a full copy

Filter out expose-only, reentrant, failed, and multiple-render rows. Group by `hwnd` when there is more than one window, and compute the share from sums rather than averaging per-frame percentages:

```powershell
Import-Csv $env:AWAUI_WIN32_SOFTWARE_TIMING_CSV |
    Where-Object {
        $_.origin -ne 'reentrant_paint' -and $_.success -eq '1' -and
        $_.raster_count -eq '1' -and $_.full_copy -eq '1' -and
        [long]$_.raster_pixels -gt 0 -and [long]$_.raster_pixels -lt [long]$_.window_pixels
    } |
    Group-Object hwnd | ForEach-Object {
        $raster = ($_.Group | Measure-Object -Property raster_ms -Sum).Sum
        $copy = ($_.Group | Measure-Object -Property bitblt_ms -Sum).Sum
        $copy += ($_.Group | Where-Object gdi_postflush_ms | Measure-Object -Property gdi_postflush_ms -Sum).Sum
        if ($raster + $copy -gt 0) {
            [pscustomobject]@{ hwnd = $_.Name; Frames = $_.Count; RasterMs = $raster; CopyMs = $copy
                CopySharePct = [Math]::Round(100 * $copy / ($raster + $copy), 1) }
        }
    }
```
