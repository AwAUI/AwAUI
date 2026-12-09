using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using BenchmarkDotNet.Attributes;

namespace AwAUI.Performance;

/// <summary>
/// 真实软件渲染后端（SoftwareRenderBackend → BitmapRenderTarget → RasterContext），单线程光栅：构建一次显示列表，每次操作渲染一整帧到 1280×800 位图（复用上下文与位图，同宿主每帧）。
/// 覆盖 P1.1（描边临时列表池）、P1.2（覆盖率数组池）、P2.1（渐变 LUT）、P2.2（合成快路径）、P2.3（SIMD 核）。
/// </summary>
public class RenderBenchmarks
{
    static readonly PixelSize Size = new(1280, 800);

    BitmapRenderTarget _target = null!;
    DisplayList _solid = null!, _strokes = null!, _gradients = null!, _dashboard = null!;
    readonly RenderOptions _options = new(Color.White);

    [GlobalSetup]
    public void Setup()
    {
        var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        _target = (BitmapRenderTarget)backend.CreateOffscreenTarget(Size, 1);
        _solid = Build(SolidShapes);
        _strokes = Build(Strokes);
        _gradients = Build(Gradients);
        _dashboard = Build(dc => { SolidShapes(dc); Gradients(dc); Strokes(dc); });
    }

    [GlobalCleanup]
    public void Cleanup() => _target.Dispose();

    static DisplayList Build(Action<DrawingContext> draw)
    {
        var dc = new DrawingContext();
        draw(dc);
        return dc.Finish();
    }

    static Color Hsl(int i, float alpha) =>
        new((i * 37 % 255) / 255f, (i * 91 % 255) / 255f, (i * 53 % 255) / 255f, alpha);

    /// <summary>卡片列表：圆角矩形（不透明 + 半透明）与圆形。</summary>
    static void SolidShapes(DrawingContext dc)
    {
        for (int i = 0; i < 400; i++)
        {
            float x = i % 20 * 64, y = i / 20 * 40;
            dc.FillRoundRect(new RoundRect(new Rect(x + 2, y + 2, 60, 36), 8), Hsl(i, i % 3 == 0 ? 0.6f : 1f));
        }
        for (int i = 0; i < 200; i++)
            dc.FillCircle(new Point(i * 61 % 1280, i * 43 % 800), 6 + i % 20, Hsl(i + 7, 0.8f));
    }

    /// <summary>图表 / 图标：贝塞尔折线与圆角矩形描边。</summary>
    static void Strokes(DrawingContext dc)
    {
        var thin = new Stroke(1.5f, StrokeCap.Round, StrokeJoin.Round);
        var thick = new Stroke(3f);
        for (int s = 0; s < 30; s++)
        {
            var pb = new PathBuilder().MoveTo(0, 400 + s * 10);
            for (int x = 1; x <= 40; x++)
            {
                float y = 400 + s * 10 + MathF.Sin(x * 0.4f + s) * 60;
                pb.CubicTo(new Point(x * 32 - 20, y - 15), new Point(x * 32 - 10, y + 15), new Point(x * 32, y));
            }
            dc.StrokePath(pb.ToPath(), Hsl(s, 1f), thin);
        }
        for (int i = 0; i < 200; i++)
        {
            float x = i % 20 * 64, y = i / 20 * 80;
            dc.StrokeRoundRect(new RoundRect(new Rect(x + 4, y + 4, 56, 32), 6), Hsl(i + 3, 1f), thick);
        }
    }

    /// <summary>渐变按钮 / 背景：三色标线性渐变的圆角矩形。</summary>
    static void Gradients(DrawingContext dc)
    {
        for (int i = 0; i < 200; i++)
        {
            float x = i % 10 * 128, y = i / 10 * 40;
            var brush = new LinearGradientBrush(new Point(x, y), new Point(x + 120, y + 36), new[]
            {
                new GradientStop(0, Hsl(i, 1f)), new GradientStop(0.5f, Hsl(i + 11, 0.9f)), new GradientStop(1, Hsl(i + 23, 1f)),
            });
            dc.FillRoundRect(new RoundRect(new Rect(x + 4, y + 2, 120, 36), 10), brush);
        }
    }

    [Benchmark] public void SolidShapesFrame() => _target.Render(_solid, _options);
    [Benchmark] public void StrokesFrame() => _target.Render(_strokes, _options);
    [Benchmark] public void GradientsFrame() => _target.Render(_gradients, _options);
    [Benchmark] public void DashboardFrame() => _target.Render(_dashboard, _options);
}
