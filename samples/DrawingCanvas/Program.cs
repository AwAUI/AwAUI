using System;
using System.Diagnostics;
using System.Numerics;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace DrawingCanvas;

/// <summary>
/// 极简底层绘制示例：直接使用 <see cref="DrawingContext"/> 录制 <see cref="DisplayList"/>，
/// 交由软件或 GPU 后端（Metal / D3D11 / GLES）渲染到原生窗口。按 Space 暂停/恢复动画，按 Esc 退出。
/// </summary>
internal static class Program
{
    public static int Main(string[] args)
    {
        var platform = DesktopPlatform.Create();
        try
        {
            // 优先 GPU；--software 或 AWAUI_RENDERER=software 时由 CreateRenderer 自己选择软件后端
            using var backend = DesktopPlatform.CreateRenderer(preferGpu: true);
            backend.Degraded += message => Console.Error.WriteLine("[renderer] " + message);

            var window = platform.CreateWindow(new WindowOptions
            {
                Title = $"AwAUI · DrawingCanvas ({backend.Name})",
                Size = new Size(720, 480),
            });
            using var target = backend.CreateRenderTarget(window.Surface);
            using var controller = new CanvasController(window, target, backend.Name);
            window.Events = controller;
            window.Show();
            window.RequestFrame();
            platform.Run();
            return 0;
        }
        finally
        {
            (platform as IDisposable)?.Dispose();
        }
    }
}

sealed class CanvasController : IWindowEvents, IDisposable
{
    static readonly Color ColorWhite = Color.Parse("#ffffff");
    static readonly Color ColorHeaderGlow1 = Color.Parse("#ffffff20");
    static readonly Color ColorHeaderGlow2 = Color.Parse("#ffffff14");
    static readonly Color ColorSpinnerTrack = Color.Parse("#ffffff44");
    static readonly Color ColorPrimary = Color.Parse("#4f46e5");
    static readonly Color ColorPrimaryHover = Color.Parse("#4338ca");
    static readonly Color ColorPrimaryPressed = Color.Parse("#3730a3");
    static readonly Color ColorDot = Color.Parse("#10b981");

    static readonly BoxShadow CardShadowDeep = new(0, 16, 36, -6, Color.Parse("#1e293b33"));
    static readonly BoxShadow CardShadowSoft = new(0, 2, 8, 0, Color.Parse("#1e293b18"));
    static readonly BoxShadow ButtonShadowRest = new(0, 3, 8, -2, Color.Parse("#4f46e555"));
    static readonly BoxShadow ButtonShadowHover = new(0, 6, 14, -2, Color.Parse("#4f46e555"));

    static readonly GradientStop[] BgStops =
    [
        new GradientStop(0, Color.Parse("#eef2ff")),
        new GradientStop(1, Color.Parse("#e0f2fe")),
    ];
    static readonly GradientStop[] HeaderStops =
    [
        new GradientStop(0, Color.Parse("#4f46e5")),
        new GradientStop(1, Color.Parse("#06b6d4")),
    ];
    static readonly GradientStop[] AreaStops =
    [
        new GradientStop(0, Color.Parse("#4f46e544")),
        new GradientStop(1, Color.Parse("#4f46e500")),
    ];
    static readonly GradientStop[] GlowStops =
    [
        new GradientStop(0, Color.Parse("#06b6d455")),
        new GradientStop(1, Color.Parse("#06b6d400")),
    ];

    static readonly Stroke WaveStroke = new(2.5f, StrokeCap.Round, StrokeJoin.Round);
    static readonly Stroke ArrowStroke = new(2.4f, StrokeCap.Round, StrokeJoin.Round);
    static readonly Stroke SpinnerTrackStroke = new(3);
    static readonly Stroke SpinnerArcStroke = new(3, StrokeCap.Round);

    static readonly VectorPath SpinnerTrackPath = new PathBuilder().AddArc(Point.Zero, 12, 12, 0, 2 * MathF.PI).ToPath();
    static readonly VectorPath SpinnerArcPath = new PathBuilder().AddArc(Point.Zero, 12, 12, 0, MathF.PI * 0.65f).ToPath();

    readonly WindowImpl _window;
    readonly RenderTarget _target;
    readonly string _backendName;
    readonly Bitmap _orb = new(new PixelSize(24, 24));
    readonly Stopwatch _fpsClock = Stopwatch.StartNew();
    readonly PathBuilder _lineBuilder = new();
    readonly PathBuilder _areaBuilder = new();
    readonly PathBuilder _arrowBuilder = new();

    Point? _pointer;
    bool _pressed;
    bool _hovered;
    bool _paused;
    bool _disposed;
    int _clicks;
    int _orbFrame = -1;
    int _fpsFrames;
    double _time;
    Rect _buttonBounds;

    public CanvasController(WindowImpl window, RenderTarget target, string backendName)
    {
        _window = window;
        _target = target;
        _backendName = backendName;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _orb.Dispose();
    }

    public void OnFrame(TimeSpan timestamp)
    {
        if (_disposed) return;
        if (!_paused) _time = timestamp.TotalSeconds;
        var list = BuildScene(_window.ClientSize);
        _target.Render(list, new RenderOptions(Color.Transparent));

        _fpsFrames++;
        if (_fpsClock.Elapsed.TotalSeconds >= 1.0)
        {
            double fps = _fpsFrames / _fpsClock.Elapsed.TotalSeconds;
            _window.SetTitle($"AwAUI · DrawingCanvas ({_backendName}) — {fps:F0} fps · {list.CommandCount} cmds");
            _fpsClock.Restart();
            _fpsFrames = 0;
        }

        if (!_paused) _window.RequestFrame();
    }

    DisplayList BuildScene(Size size)
    {
        var dc = new DrawingContext();

        // 1. 背景线性渐变
        dc.FillRect(new Rect(0, 0, size.Width, size.Height),
            new LinearGradientBrush(new Point(0, 0), new Point(size.Width, size.Height), BgStops));

        // 2. 居中圆角卡片 + 双层柔和盒阴影
        float cw = MathF.Min(460, size.Width - 48);
        float ch = 310;
        float cx = (size.Width - cw) / 2;
        float cy = MathF.Max(24, (size.Height - ch) / 2);
        var card = new RoundRect(new Rect(cx, cy, cw, ch), 18);
        dc.DrawBoxShadow(card, CardShadowDeep);
        dc.DrawBoxShadow(card, CardShadowSoft);
        dc.FillRoundRect(card, ColorWhite);

        // 3. 头部圆角裁剪 + 装饰圆 + 旋转圆环
        dc.Save();
        dc.ClipRoundRect(card);
        dc.FillRect(new Rect(cx, cy, cw, 100),
            new LinearGradientBrush(new Point(cx, cy), new Point(cx + cw, cy + 100), HeaderStops));
        dc.FillCircle(new Point(cx + cw - 42, cy + 14), 66, ColorHeaderGlow1);
        dc.FillCircle(new Point(cx + cw - 120, cy + 92), 36, ColorHeaderGlow2);
        dc.Restore();

        // 4. 动态位图头像（DrawImage + 圆形裁剪 + Bitmap.Invalidate）
        UpdateOrbBitmap();
        var orbCenter = new Point(cx + 58, cy + 100);
        dc.FillCircle(orbCenter, 34, ColorWhite);
        dc.Save();
        dc.ClipRoundRect(new RoundRect(new Rect(orbCenter.X - 28, orbCenter.Y - 28, 56, 56), 28));
        dc.DrawImage(_orb, new Rect(orbCenter.X - 28, orbCenter.Y - 28, 56, 56), ImageSampling.Linear, 1f);
        dc.Restore();

        // 5. 矢量波形折线 + 面积填充
        var plot = new Rect(cx + 24, cy + 152, cw - 48, 86);
        var line = _lineBuilder.Clear();
        var area = _areaBuilder.Clear().MoveTo(plot.Left, plot.Bottom);
        for (int i = 0; i <= 24; i++)
        {
            float t = i / 24f;
            float x = plot.Left + plot.Width * t;
            float y = plot.Bottom - 10 - (float)(0.5 + 0.42 * Math.Sin(i * 0.55 + _time * 2.2)) * (plot.Height - 20);
            if (i == 0) line.MoveTo(x, y); else line.LineTo(x, y);
            area.LineTo(x, y);
        }
        area.LineTo(plot.Right, plot.Bottom).Close();
        dc.FillPath(area.ToPath(), new LinearGradientBrush(new Point(0, plot.Top), new Point(0, plot.Bottom), AreaStops));
        dc.StrokePath(line.ToPath(), ColorPrimary, WaveStroke);

        // 6. 交互按钮 + 点击计数圆点
        _buttonBounds = new Rect(cx + cw - 24 - 116, cy + ch - 56, 116, 36);
        var btnColor = _hovered ? (_pressed ? ColorPrimaryPressed : ColorPrimaryHover) : ColorPrimary;
        var btnRect = new RoundRect(_buttonBounds, 10);
        if (!_pressed || !_hovered)
            dc.DrawBoxShadow(btnRect, _hovered ? ButtonShadowHover : ButtonShadowRest);
        dc.FillRoundRect(btnRect, btnColor);
        var bc = _buttonBounds.Center;
        var arrow = _arrowBuilder.Clear()
            .MoveTo(bc.X - 10, bc.Y).LineTo(bc.X + 8, bc.Y)
            .MoveTo(bc.X + 2, bc.Y - 6).LineTo(bc.X + 8, bc.Y).LineTo(bc.X + 2, bc.Y + 6).ToPath();
        dc.StrokePath(arrow, ColorWhite, ArrowStroke);

        for (int i = 0; i < Math.Min(_clicks, 14); i++)
            dc.FillCircle(new Point(cx + 28 + i * 16, cy + ch - 38), 4.5f, ColorDot);

        // 7. 旋转加载弧
        dc.Save();
        dc.Translate(cx + cw - 34, cy + 34);
        dc.Transform(Matrix3x2.CreateRotation((float)(_time * 2 * Math.PI)));
        dc.StrokePath(SpinnerTrackPath, ColorSpinnerTrack, SpinnerTrackStroke);
        dc.StrokePath(SpinnerArcPath, ColorWhite, SpinnerArcStroke);
        dc.Restore();

        // 8. 跟随指针的径向光晕
        if (_pointer is { } p)
            dc.FillCircle(p, 22, new RadialGradientBrush(p, 22, GlowStops));

        return dc.Finish();
    }

    void UpdateOrbBitmap()
    {
        int frame = (int)Math.Floor(_time * 15);
        if (frame == _orbFrame) return;
        _orbFrame = frame;
        for (int y = 0; y < 24; y++)
        {
            var row = _orb.GetRow(y);
            for (int x = 0; x < 24; x++)
            {
                float d = MathF.Sqrt((x - 11.5f) * (x - 11.5f) + (y - 11.5f) * (y - 11.5f));
                float t = (d - frame * 0.45f) * 0.5f;
                row[x * 4] = (byte)(255 * (0.5f + 0.5f * MathF.Sin(t)));
                row[x * 4 + 1] = (byte)(255 * (0.5f + 0.5f * MathF.Sin(t + 2.1f)));
                row[x * 4 + 2] = (byte)(255 * (0.5f + 0.5f * MathF.Sin(t + 4.2f)));
                row[x * 4 + 3] = 255;
            }
        }
        _orb.Invalidate();
    }

    public void OnResized(Size clientSize, double scale)
    {
        _target.Resize(PixelSize.FromSize(clientSize, scale), scale);
        _window.RequestFrame();
    }

    public void OnPointer(in RawPointerEvent e)
    {
        _pointer = e.Type == RawPointerEventType.Leave ? null : e.Position;
        _hovered = _pointer is { } p && _buttonBounds.Contains(p);
        if (e.Type == RawPointerEventType.Down && _hovered) _pressed = true;
        else if (e.Type == RawPointerEventType.Up)
        {
            if (_pressed && _hovered) _clicks++;
            _pressed = false;
        }
        _window.SetCursor(_hovered ? CursorShape.Hand : CursorShape.Arrow);
        _window.RequestFrame();
    }

    public void OnKey(in RawKeyEvent e)
    {
        if (e.Type != RawKeyEventType.Down) return;
        if (e.Key == PhysicalKey.Escape) _window.Close();
        else if (e.Key == PhysicalKey.Space)
        {
            _paused = !_paused;
            if (!_paused) _window.RequestFrame();
        }
    }

    public void OnTextInput(string text) { }
    public void OnFocusChanged(bool focused) { }
    public bool OnCloseRequested() => true;
    public void OnClosed() => Dispose();
}
