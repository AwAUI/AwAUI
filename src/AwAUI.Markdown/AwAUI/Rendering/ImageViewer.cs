using System.Globalization;
using System.Numerics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using StreamMark.AwAUI.Images;

namespace StreamMark.AwAUI.Rendering;

/// <summary>
/// 全屏图片 / 图表查看器：支持 Portal 覆盖层预览、滚轮缩放、工具栏放大 / 缩小 / 100% 复位、拖动平移，
/// 以及点击背景、点击关闭按钮或按 <c>Esc</c> 关闭。不依赖宿主主题模板。
/// </summary>
public sealed class ImageViewer : Component
{
    private const double DefaultZoomStep = 1.25;

    private readonly State<ImageLease?> _fullLease = new((ImageLease?)null);
    private readonly State<double> _zoom = new(1.0);
    private readonly State<int> _rotation = new(0);
    private readonly State<Point> _offset = new(default(Point));
    private readonly State<bool> _closed = new(false);

    private static readonly VectorPath s_rotateCcwIcon = BuildRotateCcwIcon();
    private static readonly VectorPath s_rotateCwIcon = BuildRotateCwIcon();

    private ImageLease? _previewLease;
    private CancellationTokenSource? _cts;
    private bool _dragging;
    private bool _moved;
    private Point _dragStart;
    private Point _dragOrigin;
    private bool _actualSize;
    private Size _lastViewport;
    private Rect _lastImageRect;

    /// <summary>直接预览的 <see cref="IMarkdownImage"/>（光栅位图或 SVG）。</summary>
    public IMarkdownImage? Image { get; set; }

    /// <summary>自定义可绘制内容的自然尺寸（用于图表等非位图预览）。</summary>
    public Size ContentSize { get; set; }

    /// <summary>自定义内容绘制委托（与 <see cref="ContentSize"/> 配合使用）。</summary>
    public Action<DrawingContext, Rect>? DrawContent { get; set; }

    /// <summary>内容卡片底色（在深色遮罩上显示主题色图表时提供对比度）。</summary>
    public Color? ContentBackground { get; set; }

    /// <summary>可选异步高清加载管线与地址。</summary>
    public ImagePipeline? Pipeline { get; set; }
    public string? Url { get; set; }
    public ImageLease? InitialLease { get; set; }

    /// <summary>底部说明文字（兼容 <see cref="Alt"/>）。</summary>
    public string? Caption { get; set; }

    /// <summary><see cref="Caption"/> 的别名，便于直接传入 Markdown 图片的 alt 文本。</summary>
    public string? Alt
    {
        get => Caption;
        set => Caption = value;
    }

    public MarkdownStyle? Style { get; set; }
    public double MinZoom { get; set; } = 0.25;
    public double MaxZoom { get; set; } = 8.0;
    public bool ShowToolbar { get; set; } = true;
    public int ZOrder { get; set; } = 900;

    public Action? OnClose { get; set; }
    public Action<ImageViewer>? OnReady { get; set; }

    /// <summary>查看器关闭时触发（只触发一次）。</summary>
    public event EventHandler? Closed;

    /// <summary>当前缩放倍率（1.0 表示按视口适配）。</summary>
    public double Zoom => _zoom.Peek();

    /// <summary>当前缩放百分比（如 100、125）。</summary>
    public int ZoomPercent => (int)Math.Round(_zoom.Peek() * 100.0);

    /// <summary>当前顺时针旋转角度（0、90、180 或 270）。</summary>
    public int RotationDegrees => _rotation.Peek();

    /// <summary>当前平移偏移（逻辑像素）。</summary>
    public Point Offset => _offset.Peek();

    /// <summary>是否已关闭。</summary>
    public bool IsClosed => _closed.Peek();

    /// <summary>放大。</summary>
    public void ZoomIn(double factor = DefaultZoomStep)
    {
        if (factor <= 0 || !double.IsFinite(factor)) return;
        SetZoom(_zoom.Peek() * factor);
    }

    /// <summary>缩小。</summary>
    public void ZoomOut(double factor = DefaultZoomStep)
    {
        if (factor <= 0 || !double.IsFinite(factor)) return;
        SetZoom(_zoom.Peek() / factor);
    }

    /// <summary>设置缩放倍率并夹紧到 [<see cref="MinZoom"/>, <see cref="MaxZoom"/>]。</summary>
    public void SetZoom(double zoom)
    {
        if (!double.IsFinite(zoom)) return;
        var min = Math.Max(0.05, MinZoom);
        var max = Math.Max(min, MaxZoom);
        var clamped = Math.Clamp(zoom, min, max);
        if (Math.Abs(clamped - _zoom.Peek()) > 1e-4)
        {
            _actualSize = false;
            _zoom.Value = clamped;
        }
    }

    /// <summary>重置缩放与平移到初始适配状态。</summary>
    public void ResetZoom()
    {
        _actualSize = false;
        _zoom.Value = 1.0;
        _offset.Value = default;
    }

    /// <summary>顺时针旋转 90°。</summary>
    public void RotateClockwise() => _rotation.Value = (_rotation.Peek() + 90) % 360;

    /// <summary>逆时针旋转 90°。</summary>
    public void RotateCounterClockwise() => _rotation.Value = (_rotation.Peek() + 270) % 360;

    /// <summary>重置旋转角度到 0°。</summary>
    public void ResetRotation() => _rotation.Value = 0;

    /// <summary>在适配视图与 100% 原始尺寸之间切换。</summary>
    public void ToggleActualSize()
    {
        var nat = ResolveNaturalSize();
        bool quarterTurn = _rotation.Peek() is 90 or 270;
        float effW = quarterTurn ? nat.Height : nat.Width;
        float effH = quarterTurn ? nat.Width : nat.Height;
        if (_actualSize || effW <= 0 || effH <= 0 || _lastViewport.Width <= 0 || _lastViewport.Height <= 0)
        {
            ResetZoom();
            return;
        }
        var fit = Math.Min(1.0, Math.Min(_lastViewport.Width / effW, _lastViewport.Height / effH));
        if (fit > 0.01 && fit < 0.999)
        {
            _actualSize = true;
            _offset.Value = default;
            _zoom.Value = Math.Clamp(1.0 / fit, Math.Max(0.05, MinZoom), Math.Max(1.0, MaxZoom));
        }
        else
        {
            ResetZoom();
        }
    }

    /// <summary>平移预览内容。</summary>
    public void Pan(float deltaX, float deltaY)
    {
        var current = _offset.Peek();
        _offset.Value = new Point(current.X + deltaX, current.Y + deltaY);
    }

    /// <summary>关闭查看器（幂等；<see cref="Closed"/> 与 <see cref="OnClose"/> 仅触发一次）。</summary>
    public void Close()
    {
        if (_closed.Peek())
        {
            return;
        }
        _closed.Value = true;
        Closed?.Invoke(this, EventArgs.Empty);
        OnClose?.Invoke();
    }

    /// <summary>创建全屏图片预览节点，便于传入 <see cref="RenderContext.SetOverlay"/>。</summary>
    public static Node Show(IMarkdownImage image, string? caption = null, MarkdownStyle? style = null, Action? onClose = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new ImageViewer
        {
            Image = image,
            Caption = caption,
            Style = style,
            OnClose = onClose,
        };
    }

    /// <summary>创建自定义可绘制内容（例如图表）的全屏预览节点。</summary>
    public static Node Show(
        Size contentSize,
        Action<DrawingContext, Rect> draw,
        Color? contentBackground = null,
        string? caption = null,
        MarkdownStyle? style = null,
        Action? onClose = null)
    {
        ArgumentNullException.ThrowIfNull(draw);
        return new ImageViewer
        {
            ContentSize = contentSize,
            DrawContent = draw,
            ContentBackground = contentBackground,
            Caption = caption,
            Style = style,
            OnClose = onClose,
        };
    }

    protected override bool PropsEqual(Component other) =>
        other is ImageViewer o
        && ReferenceEquals(Image, o.Image)
        && ContentSize == o.ContentSize
        && ReferenceEquals(DrawContent, o.DrawContent)
        && ContentBackground == o.ContentBackground
        && ReferenceEquals(Pipeline, o.Pipeline)
        && string.Equals(Url, o.Url, StringComparison.Ordinal)
        && ReferenceEquals(InitialLease, o.InitialLease)
        && string.Equals(Caption, o.Caption, StringComparison.Ordinal)
        && ReferenceEquals(Style, o.Style)
        && MinZoom.Equals(o.MinZoom)
        && MaxZoom.Equals(o.MaxZoom)
        && ShowToolbar == o.ShowToolbar
        && ZOrder == o.ZOrder;

    protected override void AdoptProps(Component other)
    {
        var o = (ImageViewer)other;
        Image = o.Image;
        ContentSize = o.ContentSize;
        DrawContent = o.DrawContent;
        ContentBackground = o.ContentBackground;
        Pipeline = o.Pipeline;
        Url = o.Url;
        InitialLease = o.InitialLease;
        Caption = o.Caption;
        Style = o.Style;
        MinZoom = o.MinZoom;
        MaxZoom = o.MaxZoom;
        ShowToolbar = o.ShowToolbar;
        ZOrder = o.ZOrder;
        OnClose = o.OnClose;
        OnReady = o.OnReady;
    }

    protected override void OnMount()
    {
        _previewLease = InitialLease;
        if (Pipeline is { } pipeline && !string.IsNullOrEmpty(Url))
        {
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var root = Root;
            var url = Url;
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await pipeline.LoadAsync(url, 0, token).ConfigureAwait(false);
                    if (result.Status == ImageLoadStatus.Loaded && result.Lease is { } lease)
                    {
                        StreamUiDispatch.Post(root, () =>
                        {
                            if (token.IsCancellationRequested)
                            {
                                lease.Dispose();
                                return;
                            }
                            _fullLease.Value?.Dispose();
                            _fullLease.Value = lease;
                        });
                    }
                    else
                    {
                        result.Dispose();
                    }
                }
                catch (OperationCanceledException) { }
            }, token);
        }
        OnReady?.Invoke(this);
    }

    protected override void OnUnmount()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        if (_fullLease.Peek() is { } full)
        {
            full.Evict();
            full.Dispose();
        }
        _previewLease?.Dispose();
        _previewLease = null;
    }

    private IMarkdownImage? ResolveActiveImage() => Image ?? _fullLease.Value?.Image ?? _previewLease?.Image;

    private Size ResolveNaturalSize()
    {
        if (ResolveActiveImage() is { } img)
        {
            return img.Size;
        }
        return ContentSize;
    }

    private void HandleWheel(WheelEvent e)
    {
        e.PreventDefault();
        e.StopPropagation();
        if (e.DeltaY < 0)
        {
            ZoomIn(1.15);
        }
        else if (e.DeltaY > 0)
        {
            ZoomOut(1.15);
        }
    }

    private void HandleKeyDown(KeyEvent e)
    {
        switch (e.Key)
        {
            case "Escape":
                e.PreventDefault();
                e.StopPropagation();
                Close();
                break;
            case "+" or "=":
                e.PreventDefault();
                ZoomIn();
                break;
            case "-" or "_":
                e.PreventDefault();
                ZoomOut();
                break;
            case "0":
                e.PreventDefault();
                ResetZoom();
                break;
            case "r" or "R" when (e.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) == 0:
                e.PreventDefault();
                if ((e.Modifiers & KeyModifiers.Shift) != 0 || string.Equals(e.Key, "R", StringComparison.Ordinal))
                {
                    RotateCounterClockwise();
                }
                else
                {
                    RotateClockwise();
                }
                break;
        }
    }

    protected override Node Build()
    {
        if (_closed.Value)
        {
            return new Fragment();
        }

        var activeImage = ResolveActiveImage();
        var zoom = _zoom.Value;
        var rotation = _rotation.Value;
        var offset = _offset.Value;
        var zoomLabel = FormattableString.Invariant($"{(int)Math.Round(zoom * 100)}%");

        var toolbarButtons = new NodeList(7);
        if (ShowToolbar)
        {
            toolbarButtons.Add(MarkdownActionButton.Build(
                s_rotateCcwIcon,
                "Rotate counter-clockwise (Shift+R)",
                Color.White,
                Color.FromRgba(255, 255, 255, 48),
                false,
                RotateCounterClockwise));
            toolbarButtons.Add(MarkdownActionButton.Build(
                s_rotateCwIcon,
                "Rotate clockwise (R)",
                Color.White,
                Color.FromRgba(255, 255, 255, 48),
                false,
                RotateClockwise));
            toolbarButtons.Add(MarkdownActionButton.Build(
                MarkdownIcons.ZoomOut,
                "Zoom out",
                Color.White,
                Color.FromRgba(255, 255, 255, 48),
                false,
                () => ZoomOut()));
            toolbarButtons.Add(MarkdownActionButton.Build(
                MarkdownIcons.Expand,
                "Reset zoom",
                Color.White,
                Color.FromRgba(255, 255, 255, 48),
                false,
                ResetZoom,
                zoomLabel));
            toolbarButtons.Add(MarkdownActionButton.Build(
                MarkdownIcons.ZoomIn,
                "Zoom in",
                Color.White,
                Color.FromRgba(255, 255, 255, 48),
                false,
                () => ZoomIn()));
        }
        toolbarButtons.Add(MarkdownActionButton.Build(
            MarkdownIcons.Close,
            "Close",
            Color.White,
            Color.FromRgba(255, 255, 255, 48),
            false,
            Close));

        var overlayChildren = new NodeList(3)
        {
            new Div
            {
                Style = "position:fixed;top:16px;right:16px;display:flex;align-items:center;gap:4px;padding:4px 6px;border-radius:8px;background:rgba(0,0,0,0.55);",
                OnClick = e => e.StopPropagation(),
                Children = toolbarButtons,
            },
            new DrawingSurface
            {
                Style = "width:100%;height:100%;max-width:90vw;max-height:85vh;cursor:grab;",
                AlwaysRepaint = true,
                OnWheel = HandleWheel,
                OnPointerDown = e =>
                {
                    if (e.Button != PointerButtons.Left) return;
                    e.StopPropagation();
                    _dragging = true;
                    _moved = false;
                    _dragStart = e.Position;
                    _dragOrigin = _offset.Peek();
                },
                OnPointerMove = e =>
                {
                    if (!_dragging) return;
                    var dx = e.Position.X - _dragStart.X;
                    var dy = e.Position.Y - _dragStart.Y;
                    if (MathF.Abs(dx) + MathF.Abs(dy) > 3f)
                    {
                        _moved = true;
                    }
                    _offset.Value = new Point(_dragOrigin.X + dx, _dragOrigin.Y + dy);
                },
                OnPointerUp = e =>
                {
                    if (!_dragging) return;
                    _dragging = false;
                    e.StopPropagation();
                },
                OnClick = e =>
                {
                    e.StopPropagation();
                    if (!_moved && !_lastImageRect.IsEmpty && !_lastImageRect.Contains(e.Position))
                    {
                        Close();
                    }
                },
                Draw = ctx =>
                {
                    var box = ctx.ContentBox;
                    _lastViewport = box.Size;
                    var nat = activeImage?.Size ?? ContentSize;
                    if (nat.Width <= 0 || nat.Height <= 0)
                    {
                        _lastImageRect = default;
                        return;
                    }
                    bool quarterTurn = rotation is 90 or 270;
                    float effNatW = quarterTurn ? nat.Height : nat.Width;
                    float effNatH = quarterTurn ? nat.Width : nat.Height;
                    var fitScale = MathF.Min(1f, MathF.Min(box.Width / effNatW, box.Height / effNatH));
                    var effectiveScale = fitScale * (float)zoom;
                    var w = nat.Width * effectiveScale;
                    var h = nat.Height * effectiveScale;
                    float cx = box.X + box.Width * 0.5f + offset.X;
                    float cy = box.Y + box.Height * 0.5f + offset.Y;
                    var dst = new Rect(cx - w * 0.5f, cy - h * 0.5f, w, h);
                    float visualW = quarterTurn ? h : w;
                    float visualH = quarterTurn ? w : h;
                    _lastImageRect = new Rect(cx - visualW * 0.5f, cy - visualH * 0.5f, visualW, visualH);
                    if (rotation != 0)
                    {
                        ctx.DrawingContext.Save();
                        ctx.DrawingContext.Transform(Matrix3x2.CreateRotation(rotation * (MathF.PI / 180f), new Vector2(cx, cy)));
                    }
                    if (ContentBackground is { } contentBg)
                    {
                        ctx.DrawingContext.FillRoundRect(new RoundRect(dst.Inflate(16f), 8f), contentBg);
                    }
                    if (activeImage is not null)
                    {
                        activeImage.Draw(ctx.DrawingContext, dst);
                    }
                    else
                    {
                        DrawContent?.Invoke(ctx.DrawingContext, dst);
                    }
                    if (rotation != 0)
                    {
                        ctx.DrawingContext.Restore();
                    }
                },
            },
        };

        if (!string.IsNullOrWhiteSpace(Caption))
        {
            overlayChildren.Add(new Text(Caption)
            {
                Style = "margin-top:12px;font-size:13px;color:rgba(255,255,255,0.88);text-align:center;",
            });
        }

        var backdrop = new Div
        {
            TabIndex = 0,
            Style = "position:fixed;inset:0;background:rgba(0,0,0,0.85);display:flex;flex-direction:column;align-items:center;justify-content:center;padding:32px;outline:none;",
            OnClick = _ => Close(),
            OnKeyDown = HandleKeyDown,
            OnWheel = HandleWheel,
            Children = overlayChildren,
        };
        backdrop.Attributes["data-slot"] = "streammark-image-viewer";
        backdrop.Attributes["data-zoom"] = zoomLabel;
        backdrop.Attributes["data-rotation"] = rotation.ToString(CultureInfo.InvariantCulture);

        return new Portal
        {
            ZOrder = ZOrder,
            Children = [backdrop],
        };
    }

    private static VectorPath BuildRotateCcwIcon()
    {
        var pb = new PathBuilder();
        pb.MoveTo(3f, 3.5f); pb.LineTo(3f, 7f); pb.LineTo(6.5f, 7f);
        pb.MoveTo(3.5f, 6.5f);
        pb.CubicTo(new Point(4.7f, 3.7f), new Point(7.8f, 2.2f), new Point(10.6f, 3.2f));
        pb.CubicTo(new Point(13.2f, 4.1f), new Point(14.3f, 7.2f), new Point(13.1f, 10f));
        pb.CubicTo(new Point(12f, 12.6f), new Point(9f, 13.8f), new Point(6.3f, 12.7f));
        return pb.ToPath();
    }

    private static VectorPath BuildRotateCwIcon()
    {
        var pb = new PathBuilder();
        pb.MoveTo(13f, 3.5f); pb.LineTo(13f, 7f); pb.LineTo(9.5f, 7f);
        pb.MoveTo(12.5f, 6.5f);
        pb.CubicTo(new Point(11.3f, 3.7f), new Point(8.2f, 2.2f), new Point(5.4f, 3.2f));
        pb.CubicTo(new Point(2.8f, 4.1f), new Point(1.7f, 7.2f), new Point(2.9f, 10f));
        pb.CubicTo(new Point(4f, 12.6f), new Point(7f, 13.8f), new Point(9.7f, 12.7f));
        return pb.ToPath();
    }
}
