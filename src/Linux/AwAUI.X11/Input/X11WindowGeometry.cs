using System;
using AwAUI.Platform;

namespace AwAUI.X11;

/// <summary>
/// 与 X 服务器无关的窗口几何计算：首次显示的位置（手动 / 居中）、逻辑像素到设备像素的换算，
/// 以及 <c>_NET_WORKAREA</c> 的解析与裁剪。纯逻辑，平台测试可直接编译并覆盖。
/// </summary>
internal static class X11WindowGeometry
{
    /// <summary>
    /// 首次显示时的位置（逻辑像素）。<see cref="WindowStartupLocation.Manual"/> 有位置时原样返回；
    /// 没有位置时返回 <see cref="Point.Zero"/>（交给窗口管理器）；<see cref="WindowStartupLocation.CenterOwner"/>
    /// 在所有者窗口上居中（没有所有者或所有者边界无效时按 CenterScreen 的规则），其余在主显示器工作区内居中。
    /// </summary>
    public static Point ResolveStartupPosition(WindowOptions options, Screen? primary) =>
        ResolveStartupPosition(options, primary, null);

    /// <summary>未受窗口管理器控制的桌面窗口，以选中的输出为锚点。</summary>
    public static Point ResolveDesktopPosition(WindowOptions options, Screens screens)
    {
        if (options.Position is { } position) return position;
        if (options.DesktopLayer is not { } layer) return default;
        Screen output = screens.Primary;
        if (layer.Output is not null)
        {
            foreach (var candidate in screens.All)
                if (candidate.Name == layer.Output) { output = candidate; break; }
        }

        var bounds = layer.ExclusiveZone == -1 ? output.Bounds : output.WorkingArea;
        var margin = layer.Margin;
        float x = (layer.Anchor & (DesktopAnchor.Left | DesktopAnchor.Right)) switch
        {
            DesktopAnchor.Left => bounds.Left + (float)margin.Left,
            DesktopAnchor.Right => bounds.Right - options.Size.Width - (float)margin.Right,
            _ => bounds.X + (bounds.Width - options.Size.Width) * 0.5f,
        };
        float y = (layer.Anchor & (DesktopAnchor.Top | DesktopAnchor.Bottom)) switch
        {
            DesktopAnchor.Top => bounds.Top + (float)margin.Top,
            DesktopAnchor.Bottom => bounds.Bottom - options.Size.Height - (float)margin.Bottom,
            _ => bounds.Y + (bounds.Height - options.Size.Height) * 0.5f,
        };
        return new Point(x, y);
    }

    /// <summary>
    /// 没有窗口管理器代为全屏时的目标矩形（设备像素）：与窗口重叠面积最大的显示器，不与任何显示器重叠时取主显示器。
    /// </summary>
    public static (int X, int Y, int Width, int Height) ResolveFullScreenBounds(Screens screens, Rect window, double scale)
    {
        Rect target = screens.Primary.Bounds;
        float best = 0;
        foreach (var screen in screens.All)
        {
            var overlap = screen.Bounds.Intersect(window);
            float area = overlap.IsEmpty ? 0 : overlap.Width * overlap.Height;
            if (area <= best) continue;
            best = area;
            target = screen.Bounds;
        }
        return (ToPixelCoordinate(target.X, scale), ToPixelCoordinate(target.Y, scale),
            ToPixelExtent(target.Width, scale), ToPixelExtent(target.Height, scale));
    }

    /// <summary>带所有者边界的重载：<see cref="WindowStartupLocation.CenterOwner"/> 以 <paramref name="ownerBounds"/> 为基准。</summary>
    public static Point ResolveStartupPosition(WindowOptions options, Screen? primary, Rect? ownerBounds)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (options.StartupLocation == WindowStartupLocation.Manual)
            return options.Position ?? Point.Zero;

        if (options.StartupLocation == WindowStartupLocation.CenterOwner
            && ownerBounds is Rect owner && !owner.IsEmpty && owner.IsFinite)
        {
            float x = owner.X + (owner.Width - options.Size.Width) * 0.5f;
            float y = owner.Y + (owner.Height - options.Size.Height) * 0.5f;
            return new Point(x, y);
        }

        var work = primary?.WorkingArea ?? Rect.Empty;
        if (work.IsEmpty || !work.IsFinite)
            return options.Position ?? Point.Zero;

        float cx = work.X + (work.Width - options.Size.Width) * 0.5f;
        float cy = work.Y + (work.Height - options.Size.Height) * 0.5f;
        // 窗口比工作区大时贴住左上角，而不是得到负坐标（部分窗口管理器会拒绝负的初始位置）
        if (cx < work.X) cx = work.X;
        if (cy < work.Y) cy = work.Y;
        return new Point(cx, cy);
    }

    /// <summary>
    /// 解析 <c>_NET_WORKAREA</c>（CARDINAL，每个桌面四项：x、y、宽、高）中指定桌面的工作区。
    /// 数据缺失、越界或不是正数时返回 <see cref="Rect.Empty"/>（调用方退回完整屏幕）。
    /// </summary>
    public static Rect ParseWorkArea(long[] values, int desktopIndex)
    {
        if (values is null || desktopIndex < 0) return Rect.Empty;
        long offset = (long)desktopIndex * 4;
        if (offset + 4 > values.Length) return Rect.Empty;
        long x = values[offset], y = values[offset + 1], w = values[offset + 2], h = values[offset + 3];
        if (w <= 0 || h <= 0) return Rect.Empty;
        if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue) return Rect.Empty;
        if (w > int.MaxValue || h > int.MaxValue) return Rect.Empty;
        return new Rect((float)x, (float)y, (float)w, (float)h);
    }

    /// <summary>把工作区裁剪到显示器边界内；工作区无效或不相交时退回显示器边界。</summary>
    public static Rect ClampWorkArea(Rect bounds, Rect workArea)
    {
        if (workArea.IsEmpty || !workArea.IsFinite) return bounds;
        var clipped = bounds.Intersect(workArea);
        return clipped.IsEmpty ? bounds : clipped;
    }

    /// <summary>逻辑像素坐标 → 设备像素坐标（四舍五入并钳制到 int 范围）。</summary>
    public static int ToPixelCoordinate(float logical, double scale)
    {
        if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1;
        double value = Math.Round(logical * scale);
        if (double.IsNaN(value)) return 0;
        if (value < int.MinValue) return int.MinValue;
        if (value > int.MaxValue) return int.MaxValue;
        return (int)value;
    }

    /// <summary>逻辑像素长度 → 设备像素长度；结果至少为 1。</summary>
    public static int ToPixelExtent(double logical, double scale)
    {
        if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1;
        double value = Math.Round(logical * scale);
        if (double.IsNaN(value) || value < 1) return 1;
        if (value > int.MaxValue) return int.MaxValue;
        return (int)value;
    }

    /// <summary>
    /// 计算 <c>WM_NORMAL_HINTS</c> 的最小 / 最大尺寸约束（像素）。
    /// 全屏状态下主动解除 <c>PMinSize</c> / <c>PMaxSize</c> 锁定（即使 <paramref name="resizable"/> 为 false），
    /// 避免 <c>ukwm</c>（Kylin UKUI）、Mutter、KWin 等严格重父化窗口管理器拒绝将固定尺寸窗口扩展为全屏。
    /// </summary>
    public static X11SizeConstraints ComputeSizeConstraints(
        bool resizable,
        WindowState state,
        PixelSize normalClientPx,
        double? minWidth,
        double? minHeight,
        double? maxWidth,
        double? maxHeight,
        double scale)
    {
        if (state == WindowState.FullScreen)
            return default;

        bool fixedSize = !resizable;
        bool hasMin = fixedSize || minWidth.HasValue || minHeight.HasValue;
        bool hasMax = fixedSize || maxWidth.HasValue || maxHeight.HasValue;
        int resolvedMinW = 1, resolvedMinH = 1;
        if (hasMin)
        {
            resolvedMinW = fixedSize ? Math.Max(1, normalClientPx.Width) : ToPixelExtent(minWidth ?? 1, scale);
            resolvedMinH = fixedSize ? Math.Max(1, normalClientPx.Height) : ToPixelExtent(minHeight ?? 1, scale);
        }

        int resolvedMaxW = 32767, resolvedMaxH = 32767;
        if (hasMax)
        {
            resolvedMaxW = fixedSize ? Math.Max(1, normalClientPx.Width) : maxWidth is double mw ? ToPixelExtent(mw, scale) : 32767;
            resolvedMaxH = fixedSize ? Math.Max(1, normalClientPx.Height) : maxHeight is double mh ? ToPixelExtent(mh, scale) : 32767;
            if (resolvedMaxW < resolvedMinW) resolvedMaxW = resolvedMinW;
            if (resolvedMaxH < resolvedMinH) resolvedMaxH = resolvedMinH;
        }

        return new X11SizeConstraints(hasMin, hasMax, resolvedMinW, resolvedMinH, resolvedMaxW, resolvedMaxH);
    }
}

/// <summary>计算出的 X11 <c>WM_NORMAL_HINTS</c> 尺寸约束。</summary>
internal readonly record struct X11SizeConstraints(
    bool HasMin,
    bool HasMax,
    int MinWidth,
    int MinHeight,
    int MaxWidth,
    int MaxHeight);
