using AwAUI.Graphics;
using AwAUI.Scene;
using BenchmarkDotNet.Attributes;

namespace AwAUI.Performance;

public class SceneBenchmarks
{
    readonly LayerTreeBuilder _builder = new();
    LayerDescription _root = null!, _changed = null!;
    SceneFrame _first = null!, _same = null!, _next = null!, _all = null!, _resized = null!;
    bool _flip;

    [GlobalSetup]
    public void Setup()
    {
        var children = new LayerDescription[100];
        for (int i = 0; i < children.Length; i++)
            children[i] = LayerDescription.CreateContent(new LayerId(i + 2), new Rect(i, i, 5, 5), DisplayList.Empty);
        _root = LayerDescription.CreateContent(new LayerId(1), new Rect(0, 0, 800, 600), children: children);
        children[50] = LayerDescription.CreateContent(new LayerId(52), new Rect(5, 5, 10, 10), DisplayList.Empty);
        _changed = LayerDescription.CreateContent(new LayerId(1), new Rect(0, 0, 800, 600), children: children);
        var size = new PixelSize(800, 600);
        _first = new SceneFrame(1, size, 1, _builder.Build(_root).Root);
        _same = new SceneFrame(2, size, 1, _builder.Build(_root).Root);
        _next = new SceneFrame(3, size, 1, _builder.Build(_changed).Root);
        for (int i = 0; i < children.Length; i++)
            children[i] = LayerDescription.CreateContent(new LayerId(i + 2), new Rect(i + 2, i + 2, 8, 9));
        var all = LayerDescription.CreateContent(new LayerId(1), new Rect(0, 0, 800, 600), children: children);
        _all = new SceneFrame(4, size, 1, _builder.Build(all).Root);
        _resized = new SceneFrame(5, new PixelSize(1024, 768), 1, _first.Root);
        _builder.Build(_root);
    }

    [Benchmark] public LayerTreeResult BuildStable() => _builder.Build(_root);
    [Benchmark] public LayerTreeResult BuildOneChange() => _builder.Build((_flip = !_flip) ? _changed : _root);
    [Benchmark] public SceneDiffResult DiffStable() => SceneDiff.Compare(_first, _same);
    [Benchmark] public SceneDiffResult DiffAllChanged() => SceneDiff.Compare(_first, _all);
    [Benchmark] public SceneDiffResult DiffResize() => SceneDiff.Compare(_first, _resized);
    [Benchmark] public SceneDiffResult DiffOneChange() => SceneDiff.Compare(_same, _next);
}
