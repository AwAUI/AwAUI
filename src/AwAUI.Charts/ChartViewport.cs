using System;
using AwAUI.UI;

namespace AwAUI.Charts;

/// <summary>
/// Reactive zoom &amp; pan viewport controller shared by native charts and third-party chart adapters.
/// </summary>
public sealed class ChartViewportController
{
    public State<ChartRange?> XRange { get; } = new((ChartRange?)null);
    public State<ChartRange?> YRange { get; } = new((ChartRange?)null);

    /// <summary>Optional full-data X domain used for clamping pan/zoom and resetting.</summary>
    public ChartRange? FullXBounds { get; set; }

    /// <summary>Optional full-data Y domain used for clamping pan/zoom and resetting.</summary>
    public ChartRange? FullYBounds { get; set; }

    public bool EnableXZoom { get; set; } = true;
    public bool EnableYZoom { get; set; }
    public bool EnablePan { get; set; } = true;

    /// <summary>Minimum allowed zoom span relative to full domain (default 1/10000).</summary>
    public double MinZoomRatio { get; set; } = 1e-4;

    /// <summary>
    /// Zooms the viewport around a normalized anchor in [0, 1] (0 = min, 1 = max).
    /// <paramref name="factorX"/> &lt; 1 zooms in, &gt; 1 zooms out.
    /// </summary>
    public void ZoomAt(double normalizedX, double normalizedY, double factorX, double factorY = 1.0)
    {
        Reactive.Batch(() =>
        {
            if (EnableXZoom && factorX > 0 && Math.Abs(factorX - 1.0) > 1e-6)
                XRange.Value = ZoomAxis(XRange.Peek(), FullXBounds, normalizedX, factorX);
            if (EnableYZoom && factorY > 0 && Math.Abs(factorY - 1.0) > 1e-6)
                YRange.Value = ZoomAxis(YRange.Peek(), FullYBounds, normalizedY, factorY);
        });
    }

    /// <summary>Pans the viewport by normalized fractions of the currently visible span.</summary>
    public void PanByNormalized(double deltaNormalizedX, double deltaNormalizedY = 0.0)
    {
        if (!EnablePan) return;
        Reactive.Batch(() =>
        {
            if (Math.Abs(deltaNormalizedX) > 1e-9 && (XRange.Peek() ?? FullXBounds) is { IsDegenerate: false } xr)
            {
                double shift = deltaNormalizedX * xr.Span;
                var next = new ChartRange(xr.Min + shift, xr.Max + shift);
                XRange.Value = FullXBounds is { IsDegenerate: false } bounds ? next.ClampTo(bounds) : next;
            }
            if (Math.Abs(deltaNormalizedY) > 1e-9 && (YRange.Peek() ?? FullYBounds) is { IsDegenerate: false } yr)
            {
                double shift = deltaNormalizedY * yr.Span;
                var next = new ChartRange(yr.Min + shift, yr.Max + shift);
                YRange.Value = FullYBounds is { IsDegenerate: false } bounds ? next.ClampTo(bounds) : next;
            }
        });
    }

    /// <summary>Resets visible zoom/pan back to the full data domain.</summary>
    public void Reset()
    {
        Reactive.Batch(() =>
        {
            XRange.Value = null;
            YRange.Value = null;
        });
    }

    ChartRange? ZoomAxis(ChartRange? current, ChartRange? full, double normalizedAnchor, double factor)
    {
        var active = current ?? full;
        if (active is null || active.Value.IsDegenerate) return current;

        var range = active.Value;
        double anchor = range.Min + Math.Clamp(normalizedAnchor, 0.0, 1.0) * range.Span;
        double newSpan = range.Span * factor;

        if (full is { IsDegenerate: false } bounds)
        {
            double minSpan = bounds.Span * Math.Clamp(MinZoomRatio, 1e-9, 1.0);
            newSpan = Math.Clamp(newSpan, minSpan, bounds.Span);
            if (newSpan >= bounds.Span * 0.999999)
                return null;
        }

        double t = Math.Clamp(normalizedAnchor, 0.0, 1.0);
        var next = new ChartRange(anchor - t * newSpan, anchor + (1.0 - t) * newSpan);
        return full is { IsDegenerate: false } clampBounds ? next.ClampTo(clampBounds) : next;
    }
}

/// <summary>
/// Synchronizes crosshair X coordinates and/or X-axis zoom ranges across multiple charts (e.g., candlestick + volume).
/// </summary>
public sealed class ChartSyncGroup
{
    public State<double?> SharedCrosshairX { get; } = new((double?)null);
    public State<ChartRange?> SharedXRange { get; } = new((ChartRange?)null);

    public void SetCrosshair(double? xValue) => SharedCrosshairX.Value = xValue;
    public void SetXRange(ChartRange? range) => SharedXRange.Value = range;
    public void Clear()
    {
        Reactive.Batch(() =>
        {
            SharedCrosshairX.Value = null;
            SharedXRange.Value = null;
        });
    }
}
