using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render.Compositing;
using AwAUI.Scene;
using BenchmarkDotNet.Attributes;

namespace AwAUI.Performance;

/// <summary>预热后的保留层软件合成。测量代码只合成已录制的帧，排除建树与录制开销。</summary>
public class RetainedCompositorBenchmarks
{
    SoftwareCompositor _compositor = null!;
    Bitmap _target = null!;
    SceneFrame _frame = null!;
    readonly RenderOptions _damage = new(Color.Transparent, damage: new PixelRect(15, 20, 8, 8));

    [Params(0, 80)] public int Children { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        static DisplayList Fill(Rect rect, Color color)
        {
            using var dc = new DrawingContext();
            dc.FillRect(rect, color);
            return dc.Finish();
        }

        var size = new PixelSize(800, 500);
        var bounds = new Rect(0, 0, 800, 500);
        var card = new Rect(0, 0, 60, 40);
        var layers = new LayerNode[Children];
        for (int i = 0; i < layers.Length; i++)
        {
            var transform = Matrix3x2.CreateTranslation(i % 10 * 80, i / 10 * 60);
            layers[i] = new ContentLayer(new LayerId(i + 2), card, Fill(card, Color.FromRgb(0, 0, 255)),
                CompositorProps.Identity.WithTransform(transform));
        }
        var root = new ContentLayer(new LayerId(1), bounds, Fill(bounds, Color.FromRgb(255, 0, 0)), children: layers);
        _frame = new SceneFrame(1, size, 1, root);
        _target = new Bitmap(size);
        _compositor = new SoftwareCompositor();
        _compositor.Composite(_frame, _target);
    }

    [Benchmark] public CompositorFrameStats Full() => _compositor.Composite(_frame, _target);
    [Benchmark] public CompositorFrameStats Damage8x8() => _compositor.Composite(_frame, _target, _damage);
    [Benchmark] public CompositorFrameStats OpaqueDamage8x8() =>
        _compositor.Composite(_frame, _target, new RenderOptions(Color.White, damage: _damage.Damage));
    [Benchmark] public CompositorFrameStats OpaqueBackground() => _compositor.Composite(_frame, _target, Color.White);

    [GlobalCleanup]
    public void Cleanup()
    {
        _compositor.Dispose();
        _target.Dispose();
    }
}
