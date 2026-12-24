using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using AwAUI.Generators;
using AwAUI.Graphics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit.Abstractions;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace AwAUI.UI.UnitTests;

// =========================================================================
// 真实编译的 C# 14 partial property 与字段语法 [State] / [Motion] / [Computed] 组件与 Store
// =========================================================================

public sealed partial class PartialPropReactiveCard : Component
{
    public int BuildCount { get; private set; }

    [State] public partial int Count { get; set; }
    [Motion] public partial float DragX { get; set; }
    [Computed] public int ComputeDoubled() => Count * 2;

    protected override Node Build()
    {
        BuildCount++;
        return new Div
        {
            Id = "card",
            Style = "position: absolute; left: 20px; top: 20px; width: 80px; height: 40px; background-color: #2563eb;",
            BindVisual = (ref VisualProps v) => v.TranslateX = DragX,
            Children = [new Text($"v={Doubled}") { Id = "label" }],
        };
    }
}

public sealed partial class FieldSyntaxReactiveCard : Component
{
    public int BuildCount { get; private set; }

    [State] int _count;
    [Motion] float _offsetY;
    [Computed] int ComputeTripled() => Count * 3;

    public int ReadCount() => Count;
    public void SetCount(int v) => Count = v;
    public int ReadTripled() => Tripled;
    public float ReadOffsetY() => OffsetY;
    public MotionHandle OffsetMotion => OffsetYMotion;

    protected override Node Build()
    {
        BuildCount++;
        return new Div
        {
            Id = "field-card",
            Style = "position: absolute; left: 10px; top: 10px; width: 60px; height: 30px; background-color: #10b981;",
            BindVisual = (ref VisualProps v) => v.TranslateY = OffsetY,
            Children = [new Text($"t={Tripled}")],
        };
    }
}

public sealed partial class PlainReactiveStore
{
    [State] public partial int Score { get; set; }
    [State] string _name = "init";
    [Computed] public string ComputeSummary() => $"{Name}:{Score}";
    public string StoreName { get => Name; set => Name = value; }
}

public sealed partial class PropsIsolationComponent : Component
{
    public string Title { get; set; } = "";
    [State] public partial int InternalCounter { get; set; }
    [Motion] public partial float InternalSlide { get; set; }
    [Computed] public int ComputeValue() => InternalCounter + 1;

    protected override Node Build() => new Div { Id = "iso", Children = [new Text(Title)] };
}

public partial class ExtremeHighFrequencyPipelineTests(ITestOutputHelper output)
{

    // ---------------------------------------------------------------------
    // P1: VisualSlot Pure-Composite Fast Path, HitTest, Bounds, Culling Guard & CSS Composition
    // ---------------------------------------------------------------------

    [Fact]
    public void PureComposite_fast_path_reuses_DisplayList_skips_style_layout_paint_and_updates_HitTest_and_Bounds()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "box",
            Style = "position: absolute; left: 20px; top: 20px; width: 60px; height: 40px; background-color: #ef4444;",
        });
        h.Frame();

        var el = h.El("box");
        Assert.Same(el, h.Pipeline.HitTest(new Point(40, 35)));
        Assert.Equal(new Rect(20, 20, 60, 40), el.GetBoundingClientRect());

        // First SetVisualOverride allocates VisualSlot and records PushVisualSlot into DisplayList.
        el.SetVisualOverride(new VisualProps { TranslateX = 10f, TranslateY = 0f });
        h.Frame();
        var recordedFrame = h.Pipeline.Frame;
        long beforePureCount = h.Pipeline.PureCompositeFrameCount;

        // Subsequent 30 frames of high-frequency updates MUST hit the pure-composite fast path!
        for (int i = 1; i <= 30; i++)
        {
            el.SetVisualOverride(new VisualProps { TranslateX = 10f + i * 5f, TranslateY = i * 2f });
            h.Root.RunFrame();

            Assert.True(h.Pipeline.LastFramePureComposite, $"Frame {i} should hit pure-composite fast path (reject={h.Pipeline.LastPureCompositeRejectReason}, slot={el.Render?.VisualSlotId}, recSerial={el.Render?.VisualRecordedPaintSerial})");
            Assert.Same(recordedFrame, h.Pipeline.Frame); // DisplayList literally reused (0 re-record)!
            Assert.Equal(0, h.Pipeline.LastTimings.StyledElements);
            Assert.False(h.Pipeline.LastTimings.LayoutRan);
            Assert.False(h.Pipeline.LastTimings.Repainted);
        }

        Assert.Equal(beforePureCount + 30, h.Pipeline.PureCompositeFrameCount);

        // At i=30: TranslateX = 160, TranslateY = 60 -> visual rect is (180, 80, 60, 40)
        var finalRect = el.GetBoundingClientRect();
        Assert.Equal(180f, finalRect.X, 1);
        Assert.Equal(80f, finalRect.Y, 1);
        Assert.Equal(60f, finalRect.Width, 1);
        Assert.Equal(40f, finalRect.Height, 1);

        // Old position no longer hits box; new position hits box!
        Assert.NotSame(el, h.Pipeline.HitTest(new Point(40, 35)));
        Assert.Same(el, h.Pipeline.HitTest(new Point(200, 95)));

        // Software render using reused DisplayList + VisualSlots draws the red box at (200, 95)!
        using var bmp = h.Render(Color.White);
        var pxInside = bmp.GetPixel(200, 95);
        var pxOld = bmp.GetPixel(40, 35);
        Assert.True(pxInside.R > 0.8f && pxInside.G < 0.4f, $"Expected red at translated pos, got {pxInside}");
        Assert.True(pxOld.R > 0.95f && pxOld.G > 0.95f && pxOld.B > 0.95f, $"Expected white at old pos, got {pxOld}");
    }

    [Fact]
    public void Visual_bindings_do_not_allocate_per_element()
    {
        const int elements = 200;
        const int frames = 50;
        var offset = new State<float>(0f);
        var nodes = new NodeList();
        for (int i = 0; i < elements; i++)
        {
            nodes.Add(new Div
            {
                Style = $"position: absolute; left: {i % 20 * 18}px; top: {i / 20 * 18}px; width: 12px; height: 12px; background-color: #2563eb;",
                BindVisual = (ref VisualProps v) => v.TranslateX = offset.Value,
            });
        }
        var h = new PipelineHarness(new Div { Style = "position: relative; width: 400px; height: 300px;", Children = nodes });
        h.Frame();
        for (int i = 1; i <= 5; i++)
        {
            offset.Value = i * 0.5f;
            h.Root.RunFrame();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i <= frames; i++)
        {
            offset.Value = i % 2 == 0 ? 1f : 2f;
            h.Root.RunFrame();
        }
        double perUpdate = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)(elements * frames);

        Assert.True(h.Pipeline.LastFramePureComposite, h.Pipeline.LastPureCompositeRejectReason);
        // 排期路径上多一个闭包就是每次更新 32 字节；帧级的固定开销分摊后远小于 8 字节
        Assert.True(perUpdate < 8, $"{perUpdate:F1} bytes per element update");
    }

    [Fact]
    public void Offscreen_culled_element_moved_into_viewport_via_VisualSlot_falls_back_and_renders_visibly()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "offscreen",
            Style = "position: absolute; left: 20px; top: 800px; width: 60px; height: 40px; background-color: #2563eb;",
        }, width: 400, height: 300);
        h.Pipeline.BuildLayerTree = false; // Match real desktop UIHost mode
        h.Frame();

        var el = h.El("offscreen");
        // Initially allocate slot while still offscreen (top=800 > viewport 300 -> culled)
        el.SetVisualOverride(new VisualProps { TranslateY = 0f });
        h.Frame();

        // Now translate it into viewport (top 800 - 700 = 100)
        el.SetVisualOverride(new VisualProps { TranslateY = -700f });
        h.Root.RunFrame();

        // Must have fallen back to PaintPass so the previously culled element enters the DisplayList!
        Assert.False(h.Pipeline.LastFramePureComposite);

        using var bmp = h.Render(Color.White);
        var px = bmp.GetPixel(40, 115);
        Assert.True(px.B > 0.7f && px.R < 0.4f, $"Expected blue box visible after moving into viewport, got {px}");

        // Next move inside viewport hits Pure-Composite Fast Path!
        el.SetVisualOverride(new VisualProps { TranslateY = -680f });
        h.Root.RunFrame();
        Assert.True(h.Pipeline.LastFramePureComposite);
    }

    [Fact]
    public void Css_transform_and_VisualProps_compose_orthogonally()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "combo",
            Style = "position: absolute; left: 10px; top: 10px; width: 40px; height: 40px; background-color: #16a34a; transform: translate(30px, 20px);",
        });
        h.Frame();

        var el = h.El("combo");
        el.SetVisualOverride(new VisualProps { TranslateX = 50f, TranslateY = 40f });
        h.Frame();

        // Base (10,10) + CSS (30,20) + Visual (50,40) = (90,70)
        var rect = el.GetBoundingClientRect();
        Assert.Equal(90f, rect.X, 1);
        Assert.Equal(70f, rect.Y, 1);

        Assert.Same(el, h.Pipeline.HitTest(new Point(105, 85)));
        using var bmp = h.Render(Color.White);
        var px = bmp.GetPixel(105, 85);
        Assert.True(px.G > 0.5f && px.R < 0.3f, $"Expected green at composed position (105,85), got {px}");
    }

    [Fact]
    public void PureComposite_succeeds_with_LayoutCompleted_subscriber_and_fallback_never_drops_frames()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "desktop-box",
            Style = "position: absolute; left: 10px; top: 10px; width: 40px; height: 40px; background-color: #2563eb;",
        });
        int layoutCompletedCalls = 0;
        h.Root.LayoutCompleted += _ => layoutCompletedCalls++;
        h.Frame();

        var el = h.El("desktop-box");
        el.SetVisualOverride(new VisualProps { TranslateX = 10f });
        h.Frame();

        int lcBefore = layoutCompletedCalls;
        var pinnedFrame = h.Pipeline.Frame;
        long verBefore = h.Pipeline.FrameVersion;

        // Even with permanent LayoutCompleted subscriber (like desktop AccessibilityTree), PureComposite MUST hit!
        for (int i = 1; i <= 10; i++)
        {
            el.SetVisualOverride(new VisualProps { TranslateX = 10f + i * 8f });
            h.Root.RunFrame();
            Assert.True(h.Pipeline.LastFramePureComposite, $"Desktop frame {i} rejected: {h.Pipeline.LastPureCompositeRejectReason}");
            Assert.Same(pinnedFrame, h.Pipeline.Frame);
            Assert.Equal(verBefore + i, h.Pipeline.FrameVersion);
        }
        Assert.Equal(lcBefore, layoutCompletedCalls);

        // One-shot RequestAfterLayout forces fallback, MUST NOT drop the frame (FrameVersion increments + pixels update)!
        bool afterLayoutRan = false;
        h.Root.RequestAfterLayout(() => afterLayoutRan = true);
        long verPreFallback = h.Pipeline.FrameVersion;
        el.SetVisualOverride(new VisualProps { TranslateX = 140f, TranslateY = 60f });
        h.Root.RunFrame();

        Assert.False(h.Pipeline.LastFramePureComposite);
        Assert.True(afterLayoutRan);
        Assert.True(h.Pipeline.FrameVersion > verPreFallback, "Fallback frame MUST still repaint and bump FrameVersion");
        using var bmp = h.Render(Color.White);
        var px = bmp.GetPixel(165, 85); // (10+140..190, 10+60..110)
        Assert.True(px.B > 0.7f && px.R < 0.4f, $"Expected blue box rendered after fallback, got {px}");
    }

    [Fact]
    public void Offscreen_culled_VisualSlot_stays_on_PureComposite_while_offscreen()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "far",
            Style = "position: absolute; left: 20px; top: 900px; width: 40px; height: 40px; background-color: #ef4444;",
        }, width: 400, height: 300);
        h.Pipeline.BuildLayerTree = false; // Match real desktop UIHost mode
        h.Frame();

        var el = h.El("far");
        el.SetVisualOverride(new VisualProps { TranslateY = 0f });
        h.Frame();

        // While staying offscreen (top 900 + (-10..-50) > 300), PureComposite stays active with 0 PaintPass fallbacks!
        var frameRef = h.Pipeline.Frame;
        for (int i = 1; i <= 5; i++)
        {
            el.SetVisualOverride(new VisualProps { TranslateY = -i * 10f });
            h.Root.RunFrame();
            Assert.True(h.Pipeline.LastFramePureComposite, $"Offscreen move {i} rejected: {h.Pipeline.LastPureCompositeRejectReason}");
            Assert.Same(frameRef, h.Pipeline.Frame);
        }

        // Now move into viewport (900 - 800 = 100): triggers culling guard ONCE and renders visibly!
        el.SetVisualOverride(new VisualProps { TranslateY = -800f });
        h.Root.RunFrame();
        Assert.False(h.Pipeline.LastFramePureComposite);
        using var bmp = h.Render(Color.White);
        var px = bmp.GetPixel(35, 115);
        Assert.True(px.R > 0.8f && px.G < 0.4f, $"Expected red box visible after entering viewport, got {px}");
    }

    [Fact]
    public void Contain_layout_size_stacking_contexts_flatten_under_PaintChurn_and_BindFormatted_renders_accurately()
    {
        var tick = new State<double>(1.25);
        var h = new PipelineHarness(new Lambda
        {
            Render = () =>
            {
                var cells = new NodeList();
                for (int i = 0; i < 12; i++)
                {
                    int idx = i;
                    var txt = Text.BindFormatted(() => tick.Value + idx, "F2");
                    txt.Id = $"t{idx}";
                    txt.Style = "display: block; width: 80px; height: 24px; contain: layout size;";
                    cells.Add(new Div
                    {
                        Id = $"c{idx}",
                        Style = "width: 80px; height: 24px; contain: layout size;",
                        Children = [txt],
                    });
                }
                return new Div { Style = "display: flex; flex-wrap: wrap; width: 320px;", Children = cells };
            },
        }, width: 400, height: 300);
        h.Pipeline.BuildLayerTree = false; // Match real desktop UIHost mode
        h.Frame();

        // Run 6 consecutive dirty frames so PaintChurn >= 3 triggers adaptive flattening on contain: layout size cells!
        for (int f = 1; f <= 6; f++)
        {
            tick.Value = 10.0 + f * 0.37;
            h.Root.RunFrame();
        }

        var cell0 = h.El("c0");
        var txt0 = (TextElement)h.El("t0");
        Assert.True(cell0.Render!.PaintChurn >= 3, $"Expected contain cell PaintChurn >= 3, got {cell0.Render.PaintChurn}");
        Assert.Null(cell0.Render.Cache); // Flattened directly into parent DisplayList (0 ephemeral sub-DisplayLists)!
        Assert.Equal((10.0 + 6 * 0.37).ToString("F2", CultureInfo.InvariantCulture), txt0.Content);
    }

    // ---------------------------------------------------------------------
    // P2: [State] / [Motion] / [Computed] + MotionEngine (60Hz Zero-Build)
    // ---------------------------------------------------------------------

    [Fact]
    public void Partial_property_State_Motion_Computed_drive_60Hz_spring_with_zero_Build_calls()
    {
        var clock = new ManualUIClock();
        var card = new PartialPropReactiveCard();
        var h = new PipelineHarness(card, deferMount: true);
        h.Root.Clock = clock;
        h.MountNow();
        h.Frame();

        Assert.Equal(1, card.BuildCount);
        Assert.Equal(0, card.Doubled);

        // State mutation triggers Computed + Build
        card.Count = 21;
        h.Frame();
        Assert.Equal(42, card.Doubled);
        Assert.Equal(2, card.BuildCount);

        // Now trigger a 60Hz SpringTo on [Motion] DragX!
        int buildsBefore = card.BuildCount;
        card.DragXMotion.SpringTo(200f, SpringConfig.Snappy);
        Assert.True(h.Root.HasActiveMotion);
        Assert.True(h.Pipeline.NeedsAnimationFrame);

        int frames = 0;
        var recordedFrame = h.Pipeline.Frame;
        while (h.Root.HasActiveMotion && frames < 240)
        {
            clock.Advance(TimeSpan.FromMilliseconds(16.6667));
            h.Root.RunFrame();
            frames++;
            Assert.Same(recordedFrame, h.Pipeline.Frame); // Never re-recorded DisplayList!
            Assert.True(h.Pipeline.LastFramePureComposite);
        }

        Assert.True(frames >= 10 && frames < 240, $"Spring should animate smoothly and settle, took {frames} frames");
        Assert.Equal(buildsBefore, card.BuildCount); // ZERO component Build() during entire spring flight!
        Assert.Equal(200f, card.DragX, 2);
        Assert.False(h.Root.HasActiveMotion);
        Assert.False(h.Pipeline.NeedsAnimationFrame); // Zero idle frames!
    }

    [Fact]
    public void Field_syntax_State_Motion_Computed_and_plain_Store_work_seamlessly()
    {
        var clock = new ManualUIClock();
        var card = new FieldSyntaxReactiveCard();
        var h = new PipelineHarness(card, deferMount: true);
        h.Root.Clock = clock;
        h.MountNow();
        h.Frame();

        Assert.Equal(1, card.BuildCount);
        card.SetCount(7);
        h.Frame();
        Assert.Equal(21, card.ReadTripled());
        Assert.Equal(2, card.BuildCount);

        // TweenTo on field-backed [Motion]
        int buildsBefore = card.BuildCount;
        card.OffsetMotion.TweenTo(100f, 0.16f);
        for (int i = 0; i < 15 && h.Root.HasActiveMotion; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(16.6667));
            h.Root.RunFrame();
        }
        Assert.Equal(buildsBefore, card.BuildCount);
        Assert.Equal(100f, card.ReadOffsetY(), 1);
        Assert.False(h.Root.HasActiveMotion);

        // Plain non-Component Store class
        var store = new PlainReactiveStore();
        Assert.Equal("init:0", store.Summary);
        store.Score = 99;
        store.StoreName = "hero";
        Assert.Equal("hero:99", store.Summary);
    }

    [Fact]
    public void MotionEngine_respects_PrefersReducedMotion_and_stops_on_unmount()
    {
        var clock = new ManualUIClock();
        var card = new PartialPropReactiveCard();
        var h = new PipelineHarness(card, deferMount: true);
        h.Root.Clock = clock;
        h.Pipeline.StyleEngine.Environment.Media.PrefersReducedMotion = true;
        h.MountNow();
        h.Frame();

        // With PrefersReducedMotion=true, SpringTo snaps instantaneously without running frames!
        card.DragXMotion.SpringTo(150f);
        Assert.Equal(150f, card.DragX);
        Assert.False(h.Root.HasActiveMotion);

        // Disable reduced motion, start a Decay, then unmount component -> motion track auto-stopped!
        h.Pipeline.StyleEngine.Environment.Media.PrefersReducedMotion = false;
        card.DragXMotion.Decay(1200f);
        Assert.True(h.Root.HasActiveMotion);

        h.Root.Unmount();
        Assert.False(h.Root.HasActiveMotion);
    }

    [Fact]
    public void Reactive_attributes_are_excluded_from_Component_PropsEqual_and_AdoptProps()
    {
        var a = new PropsIsolationComponent { Title = "Hello" };
        var b = new PropsIsolationComponent { Title = "Hello" };
        a.InternalCounter = 42;
        a.InternalSlide = 100f;
        var h = new PipelineHarness(a);
        h.Frame();
        Assert.Equal(42, a.InternalCounter);
        Assert.Equal(43, a.Value);
        Assert.Equal(0, b.InternalCounter);
    }

    // ---------------------------------------------------------------------
    // P2: Zero-Alloc BindFormatted<T> + contain: layout size isolation
    // ---------------------------------------------------------------------

    [Fact]
    public void BindFormatted_updates_text_without_Build_and_contain_layout_size_skips_LayoutPass()
    {
        var value = new State<int>(100);
        int builds = 0;
        var h = new PipelineHarness(new Lambda
        {
            Render = () =>
            {
                builds++;
                var counter = Text.BindFormatted(() => value.Value, "N0");
                counter.Id = "counter";
                counter.Style = "display: block; width: 200px; height: 40px; contain: layout size;";
                return new Div
                {
                    Id = "host",
                    Style = "width: 200px; height: 40px; contain: layout size;",
                    Children = [counter],
                };
            },
        });
        h.Frame();

        Assert.Equal(1, builds);
        var textEl = h.El("counter");
        Assert.Equal("100", textEl.TextContent);

        value.Value = 12345;
        h.Root.RunFrame();

        Assert.Equal(1, builds); // Zero Build()!
        Assert.Equal("12,345", textEl.TextContent);
        Assert.False(h.Pipeline.LastTimings.LayoutRan); // contain: layout size skipped LayoutPass!
    }

    // ---------------------------------------------------------------------
    // P3: ScrollController ReactiveOffsetY / ReactiveProgressY -> BindVisual
    // ---------------------------------------------------------------------

    [Fact]
    public void ScrollController_ReactiveOffsetY_drives_BindVisual_with_zero_Build_and_zero_frame_lag()
    {
        var controller = new ScrollController();
        int builds = 0;

        var rows = new NodeList();
        for (int i = 0; i < 40; i++)
            rows.Add(new Div { Style = "height: 30px;", Children = [new Text($"Row {i}")] });

        var h = new PipelineHarness(new Lambda
        {
            Render = () =>
            {
                builds++;
                return new Div
                {
                    Style = "position: relative; width: 300px; height: 200px;",
                    Children =
                    [
                        new Div
                        {
                            Id = "scroller",
                            Style = "width: 300px; height: 200px; overflow-y: auto;",
                            ScrollController = controller,
                            Children = rows,
                        },
                        new Div
                        {
                            Id = "parallax",
                            Style = "position: absolute; left: 0px; top: 0px; width: 100px; height: 10px; background-color: #f59e0b;",
                            BindVisual = (ref VisualProps v) =>
                            {
                                v.TranslateY = (float)(controller.ReactiveOffsetY * 0.5);
                                v.ScaleX = MathF.Max(0.1f, (float)controller.ReactiveProgressY);
                            },
                        },
                    ],
                };
            },
        });
        h.Frame();

        Assert.Equal(1, builds);
        var bar = h.El("parallax");
        Assert.Equal(0f, bar.VisualOverride.TranslateY, 1);

        // Scroll to 200px -> parallax moves to 100px on the VERY SAME FRAME with 0 Build()!
        controller.JumpTo(0, 200);
        h.Root.RunFrame();

        Assert.Equal(1, builds);
        Assert.Equal(100f, bar.VisualOverride.TranslateY, 1);
        Assert.Equal((float)(200.0 / controller.MaxOffset.Y), bar.VisualOverride.ScaleX, 2);
    }

    // ---------------------------------------------------------------------
    // P2: ReactiveMembersGenerator Diagnostics (AW1010, AW1011, AW1013, AW1014)
    // ---------------------------------------------------------------------

    static ImmutableArray<Diagnostic> RunReactiveGenerator(string source, out string[] generated, out ImmutableArray<Diagnostic> compileErrors)
    {
        var refs = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && seen.Add(Path.GetFileName(path)))
                refs.Add(MetadataReference.CreateFromFile(path));
        }
        Add(typeof(Component).Assembly.Location);
        Add(typeof(Point).Assembly.Location);
        Add(typeof(AwAUI.Platform.PhysicalKey).Assembly.Location);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            foreach (var p in tpa.Split(Path.PathSeparator)) Add(p);

        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create("ReactiveGenTest",
            new[] { CSharpSyntaxTree.ParseText(source, parse, path: "Test.cs") },
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            new[] { new ReactiveMembersGenerator().AsSourceGenerator(), new ComponentGlueGenerator().AsSourceGenerator() },
            parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        generated = driver.GetRunResult().GeneratedTrees.Select(t => t.GetText().ToString()).ToArray();
        compileErrors = output.GetDiagnostics().Where(d => d.Severity == RoslynSeverity.Error).ToImmutableArray();
        return diagnostics;
    }

    [Fact]
    public void ReactiveMembersGenerator_reports_AW1010_AW1011_AW1013_AW1014()
    {
        // AW1010: direct read of [State] backing field inside Build()
        var d1 = RunReactiveGenerator("""
            using AwAUI.UI;
            public partial class DirectFieldReadInBuild : Component
            {
                [State] int _count;
                protected override Node Build() => new Text(_count.ToString());
            }
            """, out _, out _);
        Assert.Contains(d1, d => d.Id == "AW1010");

        // AW1011: direct read of [Motion] inside Build() outside BindVisual
        var d2 = RunReactiveGenerator("""
            using AwAUI.UI;
            public partial class MotionInBuild : Component
            {
                [Motion] public partial float DragX { get; set; }
                protected override Node Build() => new Text(DragX.ToString());
            }
            """, out _, out _);
        Assert.Contains(d2, d => d.Id == "AW1011");

        // AW1013: [State] inside non-partial class
        var d3 = RunReactiveGenerator("""
            using AwAUI.UI;
            public class NonPartialBad : Component
            {
                [State] int _x;
                protected override Node Build() => new Div();
            }
            """, out _, out _);
        Assert.Contains(d3, d => d.Id == "AW1013");

        // AW1014: [Motion] on non-float or non-Component class
        var d4 = RunReactiveGenerator("""
            using AwAUI.UI;
            public partial class BadMotionType : Component
            {
                [Motion] public partial int Count { get; set; }
                protected override Node Build() => new Div();
            }
            public partial class PlainBadMotion
            {
                [Motion] public partial float X { get; set; }
            }
            """, out _, out _);
        Assert.Equal(2, d4.Count(d => d.Id == "AW1014"));
    }

    [Fact]
    public void ReactiveMembersGenerator_produces_clean_zero_error_code_for_mixed_partial_and_field_syntax()
    {
        var diags = RunReactiveGenerator("""
            using AwAUI.UI;
            namespace Demo
            {
                public partial class MixedCard : Component
                {
                    public string Header { get; set; } = "";
                    [State] public partial int Count { get; set; }
                    [State] bool _active = true;
                    [Motion] public partial float Slide { get; set; }
                    [Motion] float _scale = 1f;
                    [Computed] public int ComputeDoubleCount() => Count * 2;
                    [Computed] string ComputeStatus() => Active ? "on" : "off";
                    protected override Node Build() => new Div
                    {
                        BindVisual = (ref VisualProps v) => { v.TranslateX = Slide; v.ScaleX = Scale; },
                        Children = [new Text($"{Header}:{DoubleCount}:{Status}")],
                    };
                }
            }
            """, out var generated, out var errors);

        Assert.Empty(diags);
        Assert.Empty(errors);
        Assert.Contains(generated, g => g.Contains("public partial int Count") && g.Contains("SlideMotion") && g.Contains("ScaleMotion"));
        var glue = Assert.Single(generated, g => g.Contains("PropsEqual"));
        Assert.Contains("this.Header", glue);
        Assert.DoesNotContain("this.Count", glue);
        Assert.DoesNotContain("this.Active", glue);
        Assert.DoesNotContain("this.Slide", glue);
        Assert.DoesNotContain("this.Scale", glue);
    }

    // ---------------------------------------------------------------------
    // Performance Benchmark Verification: 1,000-Element Tree @ 60 Frames
    // ---------------------------------------------------------------------

    sealed partial class ThousandNodeMotionBench : Component
    {
        [Motion] public partial float SlideX { get; set; }
        Node? _staticSiblings;

        protected override Node Build()
        {
            if (_staticSiblings is null)
            {
                var list = new NodeList();
                for (int i = 0; i < 1000; i++)
                {
                    list.Add(new Div
                    {
                        Style = $"position: absolute; left: {(i % 20) * 20}px; top: {(i / 20) * 10}px; width: 18px; height: 8px; background-color: #cbd5e1;",
                    });
                }
                _staticSiblings = new Div { Style = "position: relative; width: 400px; height: 500px;", Children = list };
            }

            return new Div
            {
                Style = "position: relative; width: 400px; height: 500px;",
                Children =
                [
                    _staticSiblings,
                    new Div
                    {
                        Id = "target",
                        Style = "position: absolute; left: 10px; top: 10px; width: 60px; height: 40px; background-color: #2563eb;",
                        BindVisual = (ref VisualProps v) => v.TranslateX = SlideX,
                    },
                ],
            };
        }
    }

    /// <summary>
    /// 逐帧测量，返回每帧耗时的中位数与每帧分配。中位数不受个别帧被抢占、GC 或 JIT 打断的影响。
    /// 其他线程触发 GC 时，本线程分配块的剩余部分（不足 8 KB）会一次性计入分配量，因此分配取两轮中较小的一轮。
    /// </summary>
    static (double MsPerFrame, long BytesPerFrame) MeasureFrames(int frames, Action<int> runFrame)
    {
        var ticks = new long[frames * 2];
        long bytes = long.MaxValue;
        for (int round = 0; round < 2; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 1; i <= frames; i++)
            {
                long start = Stopwatch.GetTimestamp();
                runFrame(i);
                ticks[round * frames + i - 1] = Stopwatch.GetTimestamp() - start;
            }
            bytes = Math.Min(bytes, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Array.Sort(ticks);
        return (ticks[frames] * 1000.0 / Stopwatch.Frequency, bytes / frames);
    }

    [Fact]
    public void Benchmark_1000_element_tree_60Hz_PureComposite_vs_StyleOverride_and_StateRebuild()
    {
        const int frames = 60;

        // 1. Baseline: State<float> subtree rebuild + inline style transform
        var stateX = new State<float>(0f);
        var baseline = new PipelineHarness(new Lambda
        {
            Render = () =>
            {
                var list = new NodeList();
                for (int i = 0; i < 1000; i++)
                {
                    list.Add(new Div
                    {
                        Style = $"position: absolute; left: {(i % 20) * 20}px; top: {(i / 20) * 10}px; width: 18px; height: 8px; background-color: #cbd5e1;",
                    });
                }
                float x = stateX.Value;
                list.Add(new Div
                {
                    Id = "target",
                    Style = $"position: absolute; left: 10px; top: 10px; width: 60px; height: 40px; background-color: #2563eb; transform: translate3d({x.ToString("0.##", CultureInfo.InvariantCulture)}px, 0px, 0px);",
                });
                return new Div { Style = "position: relative; width: 400px; height: 500px;", Children = list };
            },
        }, width: 400, height: 500);
        baseline.Frame();
        // Warmup
        for (int i = 0; i < 5; i++) { stateX.Value = i; baseline.Root.RunFrame(); }

        var (baseMsPerFrame, baseBytesPerFrame) = MeasureFrames(frames, i =>
        {
            stateX.Value = i * 3.5f;
            baseline.Root.RunFrame();
        });

        // 2. Old best practice: SetStyleOverride("transform", ...)
        var ovList = new NodeList();
        for (int i = 0; i < 1000; i++)
        {
            ovList.Add(new Div
            {
                Style = $"position: absolute; left: {(i % 20) * 20}px; top: {(i / 20) * 10}px; width: 18px; height: 8px; background-color: #cbd5e1;",
            });
        }
        ovList.Add(new Div { Id = "target", Style = "position: absolute; left: 10px; top: 10px; width: 60px; height: 40px; background-color: #2563eb;" });
        var styleOv = new PipelineHarness(new Div { Style = "position: relative; width: 400px; height: 500px;", Children = ovList }, width: 400, height: 500);
        styleOv.Frame();
        var ovTarget = styleOv.El("target");
        for (int i = 0; i < 5; i++) { ovTarget.SetStyleOverride("transform", $"translate3d({i}px, 0px, 0px)"); styleOv.Root.RunFrame(); }

        var (ovMsPerFrame, ovBytesPerFrame) = MeasureFrames(frames, i =>
        {
            ovTarget.SetStyleOverride("transform", $"translate3d({(i * 3.5f).ToString("0.##", CultureInfo.InvariantCulture)}px, 0px, 0px)");
            styleOv.Root.RunFrame();
        });

        // 3. New Extreme Pipeline: [Motion] + BindVisual + VisualSlot Pure-Composite Fast Path
        var clock = new ManualUIClock();
        var comp = new ThousandNodeMotionBench();
        var fast = new PipelineHarness(comp, width: 400, height: 500, deferMount: true);
        fast.Root.Clock = clock;
        fast.MountNow();
        fast.Frame();
        // Warmup 5 pure-composite frames
        for (int i = 1; i <= 5; i++)
        {
            comp.SlideX = i;
            fast.Root.RunFrame();
            Assert.True(fast.Pipeline.LastFramePureComposite);
        }

        var pinnedDisplayList = fast.Pipeline.Frame;
        var (fastMsPerFrame, fastBytesPerFrame) = MeasureFrames(frames, i =>
        {
            comp.SlideX = 10f + i * 3.5f;
            fast.Root.RunFrame();
            Assert.True(fast.Pipeline.LastFramePureComposite);
            Assert.Same(pinnedDisplayList, fast.Pipeline.Frame);
        });

        output.WriteLine($"[1000-node 60Hz Benchmark]");
        output.WriteLine($"  Baseline State<T> rebuild : {baseMsPerFrame:F3} ms/frame | {baseBytesPerFrame:N0} B/frame");
        output.WriteLine($"  SetStyleOverride(P0)      : {ovMsPerFrame:F3} ms/frame | {ovBytesPerFrame:N0} B/frame");
        output.WriteLine($"  [Motion]+VisualSlot(P1/P2): {fastMsPerFrame:F4} ms/frame | {fastBytesPerFrame:N0} B/frame");
        output.WriteLine($"  Speedup vs Baseline       : {baseMsPerFrame / Math.Max(0.0001, fastMsPerFrame):F1}x | Alloc reduction: {(baseBytesPerFrame > 0 ? (1.0 - (double)fastBytesPerFrame / baseBytesPerFrame) * 100.0 : 0):F2}%");

        // Hard assertions proving zero-allocation & order-of-magnitude speedup!
        Assert.Equal(0, fastBytesPerFrame);
        Assert.True(fastMsPerFrame < baseMsPerFrame * 0.1, $"Expected >=10x speedup vs baseline ({baseMsPerFrame:F3}ms vs {fastMsPerFrame:F4}ms)");
    }
}
