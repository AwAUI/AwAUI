using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;

namespace AwAUI.Canvas2D.UnitTests;

public sealed partial class Canvas2DTests
{
    sealed partial class HostComponent : Component
    {
        public Func<Node>? Render { get; set; }
        protected override Node Build() => Render?.Invoke() ?? new Div();
    }

    sealed class DemoJsBridge : Canvas2DHostBridge
    {
        public int ResizeCount { get; private set; }
        public void PushSampleFrame(Color fillColor)
        {
            CommandBuffer.Clear();
            CommandBuffer.SetFillColor(fillColor);
            CommandBuffer.FillRect(10, 10, 80, 40);
            CommitFrame();
        }

        protected override void OnResize(Size logicalSize, float devicePixelRatio) => ResizeCount++;
    }

    // ------------------------------------------------------------ Architecture rules

    [Fact]
    public void Assembly_FollowsLayeringAndAbstractExtensionPointRules()
    {
        var asm = typeof(Canvas2DContext).Assembly;
        var allowed = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Text", "AwAUI.Css", "AwAUI.UI" };
        var refs = asm.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => n.StartsWith("AwAUI", StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(refs.Except(allowed));

        var thirdParty = asm.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => !n.StartsWith("AwAUI", StringComparison.Ordinal)
                        && !n.StartsWith("System", StringComparison.Ordinal)
                        && n != "netstandard" && n != "mscorlib")
            .ToArray();
        Assert.Empty(thirdParty);

        var publicInterfaces = asm.GetExportedTypes().Where(t => t.IsInterface).ToArray();
        Assert.Empty(publicInterfaces);
    }

    // ------------------------------------------------------------ Pixel-accurate rendering & CTM-frozen paths

    [Fact]
    public void CurrentPath_FreezesVerticesAtBuildTimeCtm_MatchesHtml5Spec()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(100, 100));

        // HTML5 spec: translate(30, 20), build rect(0, 0, 20, 20), resetTransform(), then fill()
        // Must fill at (30..50, 20..40), NOT (0..20, 0..20)!
        ctx.Translate(30, 20);
        ctx.BeginPath();
        ctx.Rect(0, 0, 20, 20);
        ctx.ResetTransform();
        ctx.FillStyle = "#ff0000";
        ctx.Fill();

        var dl = dc.Finish();
        using var bmp = RenderToBitmap(dl, 100, 100);

        Assert.Equal(Color.FromRgb(255, 0, 0), bmp.GetPixel(40, 30));
        Assert.Equal(Color.Transparent, bmp.GetPixel(10, 10));
    }

    [Fact]
    public void SaveRestore_StateStack_PreservesTransformStyleAndClip()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(100, 100));

        ctx.FillStyle = Color.FromRgb(0, 0, 255);
        ctx.LineWidth = 3f;
        ctx.Save();
        ctx.Translate(40, 40);
        ctx.FillStyle = "rgb(0, 255, 0)";
        ctx.LineWidth = 9f;
        ctx.FillRect(0, 0, 20, 20); // fills (40..60, 40..60) green
        ctx.Restore();

        Assert.Equal(Matrix3x2.Identity, ctx.GetTransform());
        Assert.Equal(3f, ctx.LineWidth);
        ctx.FillRect(5, 5, 10, 10); // fills (5..15, 5..15) blue

        using var bmp = RenderToBitmap(dc.Finish(), 100, 100);
        Assert.Equal(Color.FromRgb(0, 255, 0), bmp.GetPixel(50, 50));
        Assert.Equal(Color.FromRgb(0, 0, 255), bmp.GetPixel(10, 10));
    }

    [Fact]
    public void Gradients_Dashes_Arcs_And_Patterns_RenderCleanly()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(160, 120));

        // Linear gradient
        var lin = ctx.CreateLinearGradient(0, 0, 100, 0)
            .AddColorStop(0f, "#ff0000")
            .AddColorStop(1f, "#0000ff");
        ctx.FillStyle = lin;
        ctx.FillRect(0, 0, 100, 30);

        // Radial gradient (two-circle)
        var rad = ctx.CreateRadialGradient(40, 60, 2, 40, 60, 20)
            .AddColorStop(0f, Color.White)
            .AddColorStop(1f, Color.FromRgb(16, 185, 129));
        ctx.FillStyle = rad;
        ctx.BeginPath();
        ctx.Arc(40, 60, 20, 0, MathF.PI * 2f);
        ctx.Fill();

        // Dashed stroke + roundRect + arcTo
        ctx.StrokeStyle = "hsl(210, 90%, 50%)";
        ctx.LineWidth = 2f;
        ctx.SetLineDash([6f, 4f]);
        ctx.BeginPath();
        ctx.RoundRect(80, 40, 60, 40, 8f);
        ctx.Stroke();

        // Pattern fill
        using var tile = new Bitmap(new PixelSize(8, 8));
        tile.Clear(Color.FromRgb(245, 158, 11));
        ctx.FillStyle = ctx.CreatePattern(tile, CanvasPatternRepetition.Repeat);
        ctx.FillRect(0, 90, 64, 24);

        using var bmp = RenderToBitmap(dc.Finish(), 160, 120);
        Assert.True(bmp.GetPixel(5, 15).R > 0.8f);
        Assert.True(bmp.GetPixel(95, 15).B > 0.8f);
        Assert.Equal(Color.FromRgb(245, 158, 11), bmp.GetPixel(32, 100));
    }

    // ------------------------------------------------------------ Hit testing (ZRender picking)

    [Fact]
    public void IsPointInPath_NonZero_EvenOdd_And_IsPointInStroke_WorkAccurately()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(200, 200));

        // Concentric squares (same winding direction): inner hole is inside under NonZero, outside under EvenOdd!
        ctx.BeginPath();
        ctx.Rect(10, 10, 100, 100);
        ctx.Rect(35, 35, 50, 50);

        Assert.True(ctx.IsPointInPath(20, 20, CanvasFillRule.NonZero));
        Assert.True(ctx.IsPointInPath(60, 60, CanvasFillRule.NonZero));
        Assert.True(ctx.IsPointInPath(20, 20, CanvasFillRule.EvenOdd));
        Assert.False(ctx.IsPointInPath(60, 60, CanvasFillRule.EvenOdd));
        Assert.False(ctx.IsPointInPath(150, 150, CanvasFillRule.NonZero));

        // Stroke hit testing with CTM on reusable Path2D
        var path = new Canvas2DPath();
        path.MoveTo(0, 0);
        path.LineTo(100, 0);
        ctx.Save();
        ctx.Translate(20, 50);
        ctx.LineWidth = 10f;
        Assert.True(ctx.IsPointInStroke(path, 70, 53));
        Assert.False(ctx.IsPointInStroke(path, 70, 62));
        ctx.Restore();
    }

    // ------------------------------------------------------------ Text metrics & drawing

    [Fact]
    public void MeasureText_And_FillText_RespectFontAndAlignment()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(300, 100));

        ctx.Font = "bold 16px sans-serif";
        ctx.TextAlign = CanvasTextAlign.Center;
        ctx.TextBaseline = CanvasTextBaseline.Middle;
        var metrics = ctx.MeasureText("AwAUI Canvas2D");
        Assert.True(metrics.Width > 20f);
        Assert.True(metrics.ActualBoundingBoxAscent > 0f);
        Assert.Equal(metrics.Width * 0.5f, metrics.ActualBoundingBoxLeft, 2);

        ctx.FillStyle = Color.FromRgb(15, 23, 42);
        ctx.FillText("AwAUI Canvas2D", 150, 50, maxWidth: 100f);
        var dl = dc.Finish();
        Assert.True(HasDrawOp(dl, DrawOp.DrawGlyphRun));
    }

    // ------------------------------------------------------------ Batch command buffer & host bridge

    [Fact]
    public void CommandBuffer_Replays10kPrimitives_And_HostBridgeDrivesCanvas2DComponent()
    {
        var buffer = new Canvas2DCommandBuffer();
        buffer.SetFillColor(Color.FromRgb(59, 130, 246));
        for (int i = 0; i < 10_000; i++)
            buffer.FillRect(i % 200, (i / 200) % 100, 2, 2);

        Assert.Equal(10_001, buffer.CommandCount);
        using (var dc = new DrawingContext(65536))
        {
            var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(200, 100));
            Canvas2DCommandPlayer.Replay(buffer, ctx);
            var dl = dc.Finish();
            Assert.True(HasDrawOp(dl, DrawOp.FillRect));
        }

        // End-to-end Canvas2D UI component + Canvas2DHostBridge
        var bridge = new DemoJsBridge();
        var canvas = new Canvas2D { Width = 200, Height = 100 };
        bridge.Attach(canvas);

        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(320, 240), 1f);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new HostComponent { Render = () => canvas });
        for (int i = 0; i < 10; i++) { root.RunFrame(); if (!root.NeedsFrame) break; }

        bridge.PushSampleFrame(Color.FromRgb(220, 38, 38));
        for (int i = 0; i < 10; i++) { root.RunFrame(); if (!root.NeedsFrame) break; }

        Assert.True(bridge.ResizeCount >= 1);
        Assert.True(HasSolidFillRect(pipeline.Frame, Color.FromRgb(220, 38, 38)));
        bridge.Dispose();
    }

    [Fact]
    public void SingularTransform_RecoversCleanlyOnResetTransform_And_TruncatedCommandBufferDoesNotCrash()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(100, 100));

        // Scale(0, 0) produces a singular matrix; draws must no-op, and ResetTransform must recover cleanly!
        ctx.Scale(0f, 0f);
        ctx.FillStyle = Color.FromRgb(255, 0, 0);
        ctx.FillRect(0, 0, 100, 100); // suppressed while singular

        ctx.ResetTransform();
        ctx.FillStyle = Color.FromRgb(0, 200, 0);
        ctx.FillRect(10, 10, 20, 20); // must render after recovery

        // Truncated/malformed command stream from untrusted JS must stop safely without throwing
        var corrupt = new Canvas2DCommandBuffer();
        corrupt.LoadRaw(
            ops: [(byte)Canvas2DOp.FillRect, (byte)Canvas2DOp.SetFillCss],
            floats: [1f, 2f], // truncated (needs 4 floats)
            ints: [999]);     // out-of-range string index
        Canvas2DCommandPlayer.Replay(corrupt, ctx);

        using var bmp = RenderToBitmap(dc.Finish(), 100, 100);
        Assert.Equal(Color.FromRgb(0, 200, 0), bmp.GetPixel(20, 20));
        Assert.Equal(Color.Transparent, bmp.GetPixel(80, 80));
    }

    [Fact]
    public void InvalidCssColor_PreservesPreviousStyle_PerHtml5Spec()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(64, 64));

        ctx.FillStyle = "#00ff00";
        ctx.FillStyle = "not-a-valid-color";
        ctx.StrokeStyle = "#0000ff";
        ctx.StrokeStyle = "???";

        Assert.False(CanvasStyle.FromCss("not-a-valid-color").IsValid);
        Assert.True(ctx.FillStyle.IsValid);

        ctx.FillRect(0, 0, 32, 32);
        ctx.LineWidth = 6f;
        ctx.StrokeRect(40, 10, 16, 16);

        using var bmp = RenderToBitmap(dc.Finish(), 64, 64);
        Assert.Equal(Color.FromRgb(0, 255, 0), bmp.GetPixel(16, 16));
        Assert.Equal(Color.FromRgb(0, 0, 255), bmp.GetPixel(40, 18));
    }

    [Fact]
    public void CurrentPath_StrokeUnderScaledCtm_TransformsLineWidth()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(100, 100));

        // Build horizontal line at y = 50 in identity space, then scale(1, 5) before stroke() with lineWidth = 4.
        // Effective vertical stroke thickness must be 4 * 5 = 20px (covering y = 42..58), not 4px.
        ctx.BeginPath();
        ctx.MoveTo(10, 50);
        ctx.LineTo(90, 50);
        ctx.Scale(1f, 5f);
        ctx.LineWidth = 4f;
        ctx.StrokeStyle = "#ff0000";
        ctx.Stroke();

        using var bmp = RenderToBitmap(dc.Finish(), 100, 100);
        Assert.Equal(Color.FromRgb(255, 0, 0), bmp.GetPixel(50, 44));
        Assert.Equal(Color.FromRgb(255, 0, 0), bmp.GetPixel(50, 56));
    }

    [Fact]
    public void StrokeText_EmitsStrokedGlyphOutlinesInsteadOfFillGlyphRun()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(200, 80));

        ctx.Font = "24px sans-serif";
        ctx.StrokeStyle = "#112233";
        ctx.LineWidth = 2f;
        ctx.StrokeText("AwA", 10, 50);

        var dl = dc.Finish();
        Assert.True(HasDrawOp(dl, DrawOp.StrokePath), "StrokeText should stroke glyph outlines via StrokePath");
        Assert.False(HasDrawOp(dl, DrawOp.DrawGlyphRun), "StrokeText must not emit filled DrawGlyphRun");
    }

    [Fact]
    public void GlobalCompositeOperation_DestinationIn_DoesNotDoubleBlendInsideLayer()
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(80, 80));

        // Fill red square (10..70, 10..70)
        ctx.FillStyle = "#ff0000";
        ctx.FillRect(10, 10, 60, 60);

        // Mask with DestinationIn on (30..50, 30..50): center must remain red, outside mask must be cleared!
        ctx.GlobalCompositeOperation = CanvasCompositeOperation.DestinationIn;
        ctx.FillStyle = "#ffffff";
        ctx.FillRect(30, 30, 20, 20);

        using var bmp = RenderToBitmap(dc.Finish(), 80, 80);
        Assert.Equal(Color.FromRgb(255, 0, 0), bmp.GetPixel(40, 40));
        Assert.Equal(Color.Transparent, bmp.GetPixel(15, 15));
    }

    [Theory]
    [InlineData(CanvasCompositeOperation.SourceIn, 0, 0, 0, 0, 0, 0, 255, 255, 0, 0, 0, 0)]
    [InlineData(CanvasCompositeOperation.SourceOut, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 255)]
    [InlineData(CanvasCompositeOperation.SourceAtop, 255, 0, 0, 255, 0, 0, 255, 255, 0, 0, 0, 0)]
    [InlineData(CanvasCompositeOperation.DestinationOver, 255, 0, 0, 255, 255, 0, 0, 255, 0, 0, 255, 255)]
    [InlineData(CanvasCompositeOperation.DestinationAtop, 0, 0, 0, 0, 255, 0, 0, 255, 0, 0, 255, 255)]
    [InlineData(CanvasCompositeOperation.Xor, 255, 0, 0, 255, 0, 0, 0, 0, 0, 0, 255, 255)]
    public void PorterDuffCompositeModes_RenderAccurately(
        CanvasCompositeOperation op,
        byte dstOnlyR, byte dstOnlyG, byte dstOnlyB, byte dstOnlyA,
        byte overlapR, byte overlapG, byte overlapB, byte overlapA,
        byte srcOnlyR, byte srcOnlyG, byte srcOnlyB, byte srcOnlyA)
    {
        using var dc = new DrawingContext();
        var ctx = new Canvas2DContext(dc, new TestTextEngine(), new Size(90, 60));

        // Destination: opaque red on x=10..50, y=10..50
        ctx.FillStyle = "#ff0000";
        ctx.FillRect(10, 10, 40, 40);

        // Source: opaque blue on x=30..70, y=10..50
        ctx.GlobalCompositeOperation = op;
        ctx.FillStyle = "#0000ff";
        ctx.FillRect(30, 10, 40, 40);

        using var bmp = RenderToBitmap(dc.Finish(), 90, 60);

        // Sample destination-only (20, 30), overlap (40, 30), source-only (60, 30)
        Assert.Equal(Color.FromRgba(dstOnlyR, dstOnlyG, dstOnlyB, dstOnlyA), bmp.GetPixel(20, 30));
        Assert.Equal(Color.FromRgba(overlapR, overlapG, overlapB, overlapA), bmp.GetPixel(40, 30));
        Assert.Equal(Color.FromRgba(srcOnlyR, srcOnlyG, srcOnlyB, srcOnlyA), bmp.GetPixel(60, 30));
    }

    // ------------------------------------------------------------ Helpers

    static Bitmap RenderToBitmap(DisplayList dl, int width, int height)
    {
        using var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(width, height), 1.0);
        target.Render(dl, new RenderOptions(Color.Transparent));
        var copy = new Bitmap(target.PixelSize);
        target.Bitmap.CopyTo(copy);
        return copy;
    }

    static bool HasDrawOp(DisplayList list, DrawOp target, int depth = 0)
    {
        if (depth > 64) return false;
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == target) return true;
            if (reader.Op == DrawOp.DrawDisplayList)
            {
                var nested = reader.GetResource<DisplayList>(reader.Read<DrawDisplayListCmd>().DisplayListRef);
                if (HasDrawOp(nested, target, depth + 1)) return true;
            }
        }
        return false;
    }

    static bool HasSolidFillRect(DisplayList list, Color color, int depth = 0)
    {
        if (depth > 64) return false;
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == DrawOp.FillRect)
            {
                var cmd = reader.Read<FillRectCmd>();
                if (cmd.Paint.IsSolid && cmd.Paint.Color.Equals(color)) return true;
            }
            else if (reader.Op == DrawOp.DrawDisplayList)
            {
                var nested = reader.GetResource<DisplayList>(reader.Read<DrawDisplayListCmd>().DisplayListRef);
                if (HasSolidFillRect(nested, color, depth + 1)) return true;
            }
        }
        return false;
    }
}
