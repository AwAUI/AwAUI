using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using StreamMark.AwAUI;
using StreamMark.AwAUI.Extensions;
using StreamMark.AwAUI.Images;
using StreamMark.AwAUI.Rendering;
using StreamMark.AwAUI.Selection;
using StreamMark.AwAUI.Transcript;
using StreamMark.Core.Model;
using StreamMark.Core.Pacing;
using StreamMark.Core.Streaming;

namespace AwAUI.Markdown.UnitTests;

public sealed class StreamMarkTests
{
    [Fact]
    public async Task StreamingDocument_IncrementalAppend_MatchesOneShotParse()
    {
        const string sample = """
            # StreamMark Title

            Hello **bold**, *italic*, `inline code`, <kbd>Ctrl+C</kbd>, and [AwAUI](https://awaui.com).

            - [ ] Task one
            - [x] Task two

            | Name | Score |
            | :--- | ---: |
            | Alice | 98 |
            | Bob | 87 |

            ```csharp
            public class Demo { public int Value => 42; }
            ```

            ```diff
            --- a/app.cs
            +++ b/app.cs
            @@ -1,2 +1,2 @@
            -var x = 1;
            +var x = 2;
             return x;
            ```

            > [!TIP]
            > Built-in GitHub alerts and `<details>` work out of the box.
            """;

        var oneShot = new StreamingDocument();
        oneShot.LoadNow(sample);
        var expected = oneShot.Latest;

        var incremental = new StreamingDocument();
        for (var i = 0; i < sample.Length; i += 7)
        {
            incremental.Append(sample.Substring(i, Math.Min(7, sample.Length - i)));
        }
        incremental.Complete();
        await incremental.WhenIdle();
        var actual = incremental.Latest;

        Assert.True(actual.IsComplete);
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].GetType(), actual[i].GetType());
        }
    }

    [Fact]
    public void MarkdownView_PressInsideTallContent_FocusesWithoutScrollingToItsStart()
    {
        MarkdownView? live = null;
        using var host = new MarkdownTestHost(width: 800f, height: 600f);
        host.Mount(new Div
        {
            Id = "scroller",
            Style = "width:760px;height:400px;overflow-y:auto;",
            Children =
            [
                new MarkdownView
                {
                    Markdown = string.Join("\n\n", Enumerable.Range(1, 80).Select(i => $"Paragraph {i} with enough words to select.")),
                    OnReady = v => live = v,
                },
            ],
        });

        var scroller = host.FindById("scroller")!;
        scroller.ScrollController.JumpTo(0, 700);
        host.Frame();
        Assert.Equal(700, scroller.ScrollController.OffsetY, 1);

        var rect = scroller.BoundingRect;
        host.PointerDown(new Point(rect.Left + 30, rect.Top + 100));
        host.Frame();
        Assert.True(live!.GetRootElements()[0].IsFocused);
        Assert.Equal(700, scroller.ScrollController.OffsetY, 1);

        host.PointerMove(new Point(rect.Left + 160, rect.Top + 180));
        host.PointerUp(new Point(rect.Left + 160, rect.Top + 180));
        host.Frame();
        Assert.False(live.Selection.IsEmpty);
        Assert.Equal(700, scroller.ScrollController.OffsetY, 1);
    }

    private static (MarkdownView View, ScrollController Scroll, Point Start, Point Edge) MountScrollableMarkdown(
        MarkdownTestHost host, int height = 280, int edgeOffset = -6)
    {
        MarkdownView? live = null;
        host.Mount(new Div
        {
            Id = "scroller",
            Style = $"width:760px;height:{height}px;overflow-y:auto;",
            Children =
            [
                new MarkdownView
                {
                    Markdown = string.Join("\n\n", Enumerable.Range(1, 60).Select(i => $"Paragraph {i} with enough words to select.")),
                    OnReady = v => live = v,
                },
            ],
        });

        var scroller = host.FindById("scroller")!;
        var rect = scroller.BoundingRect;
        return (live!, scroller.ScrollController, new Point(rect.Left + 36, rect.Top + 18),
            new Point(rect.Left + 80, rect.Bottom + edgeOffset));
    }

    private static void AdvanceFrames(MarkdownTestHost host, int count)
    {
        for (var i = 0; i < count; i++)
        {
            host.Clock.Advance(TimeSpan.FromMilliseconds(16));
            host.Frame();
        }
    }

    private static void CancelPointer(MarkdownTestHost host, Point position) =>
        host.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Cancel, PointerType.Mouse, 1,
            position, PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(64)));

    [Theory]
    [InlineData(280, -6, false)]
    [InlineData(280, -6, true)]
    [InlineData(280, 40, false)] // First move lands outside the viewport.
    [InlineData(50, -6, false)] // Shorter than two normal edge zones.
    public void MarkdownView_DragSelectionToScrollerEdge_ScrollsAndExtendsSelection(int height, int edgeOffset, bool cancel)
    {
        using var host = new MarkdownTestHost();
        var (view, scroll, start, edge) = MountScrollableMarkdown(host, height, edgeOffset);
        host.PointerDown(start);
        host.PointerMove(edge);
        var held = view.SelectionController.GetSelectedText().Length;
        var offsetBefore = scroll.OffsetY;
        AdvanceFrames(host, 12);
        Assert.True(scroll.OffsetY > offsetBefore + 8);
        Assert.True(view.SelectionController.GetSelectedText().Length > held);

        if (cancel) CancelPointer(host, edge);
        else host.PointerUp(edge);
        var stopped = scroll.OffsetY;
        var selection = view.Selection.Range;
        AdvanceFrames(host, 8);
        Assert.Equal(stopped, scroll.OffsetY, 1);
        Assert.Equal(selection, view.Selection.Range);
    }

    [Fact]
    public void MarkdownView_LostCaptureStopsAutoScrollWithoutPointerUp()
    {
        using var host = new MarkdownTestHost();
        var (view, scroll, start, edge) = MountScrollableMarkdown(host);
        host.PointerDown(start);
        host.PointerMove(edge);
        AdvanceFrames(host, 3);
        var stopped = scroll.OffsetY;
        Assert.True(stopped > 0);
        ((ISelectionHost)view).HostElement!.ReleasePointerCapture(1);
        AdvanceFrames(host, 8);
        Assert.Equal(stopped, scroll.OffsetY, 1);
    }

    [Fact]
    public void MarkdownView_SecondPointerCannotReplaceSelectionOwner()
    {
        using var host = new MarkdownTestHost();
        var (view, scroll, start, edge) = MountScrollableMarkdown(host);
        host.PointerDown(start);
        host.PointerMove(edge);
        AdvanceFrames(host, 3);
        var selection = view.Selection.Range;
        Assert.NotNull(selection);
        host.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Touch, 2,
            start, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(64)));
        Assert.Equal(selection, view.Selection.Range);
        host.PointerUp(edge);
        host.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Touch, 2,
            start, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(80)));
        var stopped = scroll.OffsetY;
        AdvanceFrames(host, 8);
        Assert.Equal(stopped, scroll.OffsetY, 1);
    }

    [Fact]
    public void MarkdownView_AutoScrollAdvancesByFrameNotPointerEventCount()
    {
        using var host = new MarkdownTestHost();
        var (_, scroll, start, edge) = MountScrollableMarkdown(host);
        host.PointerDown(start);
        host.PointerMove(edge);
        var first = scroll.OffsetY;
        for (var i = 1; i <= 15; i++)
        {
            host.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1,
                new Point(edge.X + i, edge.Y), PointerButtons.None, PointerButtons.Left, KeyModifiers.None,
                TimeSpan.FromMilliseconds(48 + i)));
        }
        Assert.Equal(first, scroll.OffsetY, 1);
        AdvanceFrames(host, 1);
        Assert.InRange(scroll.OffsetY - first, 1, 28);
        var stopped = scroll.OffsetY;
        host.PointerMove(new Point(edge.X, 120));
        AdvanceFrames(host, 3);
        Assert.Equal(stopped, scroll.OffsetY, 1);
        host.PointerUp(new Point(edge.X, 120));
    }

    [Fact]
    public void MarkdownView_PressCapturePreservesLinkClicksAndDoesNotLeavePendingDrag()
    {
        using var host = new MarkdownTestHost();
        MarkdownView? view = null;
        var clicks = 0;
        host.Mount(new MarkdownView
        {
            Markdown = "[Open link](https://example.com) followed by text",
            OnLinkClicked = _ => clicks++,
            OnReady = v => view = v,
        });
        var segment = Assert.Single(((ISelectionHost)view!).RealizedSegments());
        var rect = segment.Element!.GetBoundingClientRect();
        host.ClickAt(new Point(rect.Left + 8, rect.Top + 8));
        Assert.Equal(1, clicks);
        host.MoveTo(new Point(rect.Left + 160, rect.Top + 8));
        Assert.True(view.Selection.IsEmpty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TranscriptView_DragSelectionToScrollerEdge_ScrollsAndExtendsSelection(bool cancel)
    {
        TranscriptView? live = null;
        var entries = Enumerable.Range(1, 24)
            .Select(i => (TranscriptEntry)MarkdownEntry.FromText($"Reply {i}\n\nAssistant paragraph {i} with enough words to select across the transcript."))
            .ToList();

        using var host = new MarkdownTestHost(width: 800f, height: 600f);
        host.Mount(new Div
        {
            Style = "width:760px;height:320px;",
            Children =
            [
                new TranscriptView
                {
                    ItemsSource = entries,
                    MaxContentWidth = 720,
                    OnReady = v => live = v,
                },
            ],
        });

        Assert.NotNull(live);
        var scroller = FindScrollable(host.Root.RootElement);
        Assert.NotNull(scroller);
        Assert.True(scroller!.ScrollController.MaxOffset.Y > 0, "transcript should overflow");
        Assert.True(scroller.ScrollController.OffsetY > 8, "transcript starts pinned to the bottom");

        var rect = scroller.BoundingRect;
        var start = new Point(rect.Left + 36, rect.Bottom - 36);
        var edge = new Point(rect.Left + 80, rect.Top + 6);

        host.PointerDown(start);
        host.PointerMove(edge);
        var held = live!.SelectionController.GetSelectedText().Length;
        var offsetBefore = scroller.ScrollController.OffsetY;

        AdvanceFrames(host, 16);

        Assert.True(scroller.ScrollController.OffsetY < offsetBefore - 8,
            $"transcript offset {scroller.ScrollController.OffsetY} did not move up from {offsetBefore}");
        Assert.True(live.SelectionController.GetSelectedText().Length > held,
            $"transcript selection stayed at {held} after edge scrolling");
        if (cancel) CancelPointer(host, edge);
        else host.PointerUp(edge);
        var stopped = scroller.ScrollController.OffsetY;
        var selection = live.Selection.Range;
        AdvanceFrames(host, 8);
        Assert.Equal(stopped, scroller.ScrollController.OffsetY, 1);
        Assert.Equal(selection, live.Selection.Range);
    }

    private static Element? FindScrollable(Element root)
    {
        if (root.ScrollController.MaxOffset.Y > 0) return root;
        foreach (var child in root.Children)
        {
            if (FindScrollable(child) is { } found) return found;
        }
        return null;
    }

    [Fact]
    public void MarkdownView_RendersHeadless_SupportsSearchSelectionOutlineRefreshAndTaskToggle()
    {
        const string markdown = """
            # Intro

            Welcome to **AwAUI StreamMark** with search and selection.

            ## Tasks

            - [ ] First task
            - [x] Done task

            | Col A | Col B |
            | --- | --- |
            | one | two |

            <details>
            <summary>Expand me</summary>
            Hidden body paragraph.
            </details>
            """;

        MarkdownView? live = null;
        TaskToggleRequestedEventArgs? toggled = null;

        using var host = new MarkdownTestHost(width: 800f, height: 600f);
        host.Mount(new Div
        {
            Style = "width:760px;height:560px;overflow-y:auto;padding:16px;",
            Children =
            [
                new MarkdownView
                {
                    Markdown = markdown,
                    IsTaskInteractionEnabled = true,
                    Style = MarkdownStyle.DefaultDark,
                    OnReady = v => live = v,
                    OnTaskToggleRequested = e => toggled = e,
                },
            ],
        });

        Assert.NotNull(live);
        Assert.NotNull(live!.Snapshot);
        Assert.True(live.Snapshot!.Count >= 5);

        // Outline & Anchor navigation
        var outline = live.GetOutline();
        Assert.Equal(2, outline.Count);
        Assert.Equal("Intro", outline[0].Text);
        Assert.Equal("Tasks", outline[1].Text);
        Assert.NotNull(DocumentNavigation.ResolveAnchor(live.Snapshot, 0, "#tasks"));

        // Search
        var matches = live.Search.Find("task", matchCase: false);
        Assert.True(matches >= 3);
        live.Search.Next();
        Assert.Equal(1, live.Search.CurrentIndex);
        live.Search.Clear();
        Assert.Equal(0, live.Search.Count);

        // Selection & Copy text / markdown
        live.SelectionController.SelectAll();
        Assert.False(live.Selection.IsEmpty);
        var plain = live.SelectionController.GetSelectedText();
        var raw = live.SelectionController.GetSelectedMarkdown();
        Assert.Contains("Welcome to AwAUI StreamMark", plain);
        Assert.Contains("# Intro", raw);

        // RefreshMarkdown preserves DocumentId
        var docIdBefore = live.DocumentId;
        live.RefreshMarkdown(markdown + "\n\nAppended paragraph.");
        live.ApplyLatest();
        Assert.Equal(docIdBefore, live.DocumentId);

        // Task toggle ApplyTo verification
        var firstList = live.Snapshot.Blocks.First(b => b is ListBlock) as ListBlock;
        Assert.NotNull(firstList);
        var req = new TaskToggleRequestedEventArgs(live.DocumentId, live.Snapshot.Version, firstList!.Items[0].TaskMarker, false);
        Assert.True(live.IsCurrent(req));
        var updated = req.ApplyTo(markdown + "\n\nAppended paragraph.");
        Assert.NotNull(updated);
        Assert.Contains("- [x] First task", updated);
        Assert.Null(toggled);

        // Paint pixels cleanly without diagnostics
        using var bmp = host.RenderBitmap(Color.Black);
        Assert.True(bmp.Width > 0 && bmp.Height > 0);
        Assert.True(MarkdownTestHost.CountNonColorPixels(bmp, Color.Black) > 200);
        Assert.Empty(host.Diagnostics);
    }

    [Fact]
    public async Task ImagePipeline_DecodesDataUriSvgNatively()
    {
        const string svg = """<svg xmlns="http://www.w3.org/2000/svg" width="80" height="40"><rect width="80" height="40" fill="#2563eb"/><text x="10" y="25" fill="#ffffff" font-size="14">SVG</text></svg>""";
        var url = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
        using var pipeline = new ImagePipeline();
        using var result = await pipeline.LoadAsync(url, 160);
        Assert.Equal(ImageLoadStatus.Loaded, result.Status);
        Assert.NotNull(result.Lease);
        Assert.Equal(80, result.PixelSize.Width);
        Assert.Equal(40, result.PixelSize.Height);
        Assert.IsType<SvgMarkdownImage>(result.Lease!.Image);
    }

    [Fact]
    public void TranscriptView_VirtualizesEntriesAndSearchesAcrossDeferredMessages()
    {
        TranscriptView? live = null;
        var entries = new List<TranscriptEntry>
        {
            new ContentEntry(new Div { Style = "padding:8px;", Children = [new AwAUI.UI.Text("User prompt")] }),
            MarkdownEntry.FromText("# Reply 1\n\nFirst assistant response with keyword **alpha**."),
            MarkdownEntry.FromTextDeferred("# Reply 2\n\nDeferred history entry with keyword **beta**."),
        };

        using var host = new MarkdownTestHost(width: 800f, height: 600f);
        host.Mount(new Div
        {
            Style = "width:800px;height:600px;",
            Children =
            [
                new TranscriptView
                {
                    ItemsSource = entries,
                    MaxContentWidth = 720,
                    OnReady = v => live = v,
                },
            ],
        });

        Assert.NotNull(live);
        var count = live!.Search.Find("beta");
        Assert.Equal(1, count);
        Assert.True(((MarkdownEntry)entries[2]).IsParsed);
        Assert.Equal(2, live.GetOutline().Count);
        Assert.Empty(host.Diagnostics);
    }

    [Fact]
    public void StreamPacer_WordAndPhraseUnits_ReleaseCleanBoundariesForEnAndZh()
    {
        const string en = "The lighthouse had not been lit in forty years, yet every night at nine the keeper climbed the stairs. Tonight, far out, a light answered.";
        const string zh = "这座灯塔已经四十年没有亮过了，但每晚九点，守塔人依然会登上旋转楼梯。今晚，一束光回应了他。";

        // Phrase unit (EN): first released chunk should end cleanly at the first comma + space
        var phrasePacer = new StreamPacer(new StreamPacerOptions
        {
            Unit = StreamRevealUnit.Phrase,
            CharsPerSecond = 110,
        });
        phrasePacer.Push(en, TimeSpan.Zero);
        phrasePacer.Finish(TimeSpan.Zero);

        var phrases = new List<string>();
        var t = TimeSpan.Zero;
        for (var step = 0; step < 400 && !phrasePacer.IsDrained; step++)
        {
            t += TimeSpan.FromMilliseconds(16);
            var chunk = phrasePacer.Tick(t);
            if (chunk.Length > 0) phrases.Add(chunk);
        }

        Assert.True(phrasePacer.IsDrained);
        Assert.Equal(en, string.Concat(phrases));
        Assert.True(phrases.Count >= 4);
        Assert.Equal("The lighthouse had not been lit in forty years, ", phrases[0]);
        Assert.Equal("yet every night at nine the keeper climbed the stairs. ", phrases[1]);

        // Phrase unit (ZH)
        var zhPhrasePacer = new StreamPacer(new StreamPacerOptions
        {
            Unit = StreamRevealUnit.Phrase,
            CharsPerSecond = 110,
        });
        zhPhrasePacer.Push(zh, TimeSpan.Zero);
        zhPhrasePacer.Finish(TimeSpan.Zero);
        var zhPhrases = new List<string>();
        t = TimeSpan.Zero;
        for (var step = 0; step < 300 && !zhPhrasePacer.IsDrained; step++)
        {
            t += TimeSpan.FromMilliseconds(16);
            var chunk = zhPhrasePacer.Tick(t);
            if (chunk.Length > 0) zhPhrases.Add(chunk);
        }
        Assert.True(zhPhrasePacer.IsDrained);
        Assert.Equal(zh, string.Concat(zhPhrases));
        Assert.Equal("这座灯塔已经四十年没有亮过了，", zhPhrases[0]);
        Assert.Equal("但每晚九点，", zhPhrases[1]);

        // Word unit (EN + ZH)
        var wordPacer = new StreamPacer(new StreamPacerOptions
        {
            Unit = StreamRevealUnit.Word,
            CharsPerSecond = 110,
        });
        wordPacer.Push("Hello world, 3.14!", TimeSpan.Zero);
        wordPacer.Finish(TimeSpan.Zero);
        var words = new List<string>();
        t = TimeSpan.Zero;
        for (var step = 0; step < 200 && !wordPacer.IsDrained; step++)
        {
            t += TimeSpan.FromMilliseconds(16);
            var chunk = wordPacer.Tick(t);
            if (chunk.Length > 0) words.Add(chunk);
        }
        Assert.True(wordPacer.IsDrained);
        Assert.Equal("Hello world, 3.14!", string.Concat(words));
        Assert.Equal("Hello ", words[0]);
        Assert.Equal("world, ", words[1]);
    }

    [Theory]
    [InlineData(StreamRevealKind.Fade)]
    [InlineData(StreamRevealKind.SoftEdge)]
    [InlineData(StreamRevealKind.Decode)]
    [InlineData(StreamRevealKind.PixelTrail)]
    [InlineData(StreamRevealKind.BlurIn)]
    [InlineData(StreamRevealKind.Rise)]
    public async Task MarkdownView_AllStreamRevealEffects_RenderCleanlyMidStream(StreamRevealKind kind)
    {
        var options = kind switch
        {
            StreamRevealKind.SoftEdge => StreamRevealOptions.SoftEdge(edgeChars: 18, tint: 0.85, hueDegrees: 140, charsPerSecond: 110),
            StreamRevealKind.Decode => StreamRevealOptions.Decode(tailChars: 7, strength: 0.55, charsPerSecond: 110),
            StreamRevealKind.PixelTrail => StreamRevealOptions.PixelTrail(widthChars: 8, pixelSize: 3f, tone: 0.45, particlesPerChar: 2, charsPerSecond: 110),
            StreamRevealKind.BlurIn => StreamRevealOptions.BlurIn(duration: TimeSpan.FromMilliseconds(400), blurRadius: 1.5f, charsPerSecond: 110),
            StreamRevealKind.Rise => StreamRevealOptions.Rise(duration: TimeSpan.FromMilliseconds(500), distance: 2f, unit: StreamRevealUnit.Phrase, charsPerSecond: 110),
            _ => StreamRevealOptions.DefaultFade with { CharsPerSecond = 110 },
        };

        using var stream = new MarkdownStream(smooth: false, reveal: options) { ShowCaret = false };
        MarkdownView? live = null;

        using var host = new MarkdownTestHost(width: 640f, height: 240f);
        host.Mount(new Div
        {
            Style = "width:600px;height:200px;padding:16px;",
            Children =
            [
                new MarkdownView
                {
                    Stream = stream,
                    Style = MarkdownStyle.DefaultLight,
                    OnReady = v => live = v,
                },
            ],
        });

        Assert.NotNull(live);
        stream.Document.Append("The lighthouse had not been lit in forty years, ");
        await stream.Document.WhenIdle();
        stream.State.IsActive = true;
        stream.State.RecordReveal(48, StreamClock.Now, 110);
        live!.ApplyLatest();

        var dumpDir = Environment.GetEnvironmentVariable("AWA_DUMP_REVEAL_DIR");
        if (!string.IsNullOrEmpty(dumpDir))
        {
            // Let prefix settle so the visual capture shows settled text transitioning into the active reveal frontier
            await Task.Delay(520);
        }

        // Append second batch so local reveal batches capture an active animating delta
        stream.Document.Append("yet every night at nine the keeper climbed the stairs.");
        await stream.Document.WhenIdle();
        stream.State.RecordReveal(54, StreamClock.Now, 110);
        live.ApplyLatest();

        if (!string.IsNullOrEmpty(dumpDir))
        {
            await Task.Delay(kind is StreamRevealKind.BlurIn or StreamRevealKind.Rise ? 140 : 65);
        }

        using var bmp = host.RenderBitmap(Color.White);
        Assert.True(MarkdownTestHost.CountNonColorPixels(bmp, Color.White) > 80);
        Assert.Empty(host.Diagnostics);

        if (!string.IsNullOrEmpty(dumpDir))
        {
            Directory.CreateDirectory(dumpDir);
            File.WriteAllBytes(Path.Combine(dumpDir, $"reveal_{kind}.png"), AwAUI.Imaging.PngCodec.Encode(bmp));
        }
    }


    [Fact]
    public void StreamRevealPainter_FadeDirectColorAlpha_AvoidsPushLayerOverhead()
    {
        var engine = new AwAUI.Text.DefaultTextEngine(AwAUI.Text.SystemFonts.CreateCollection());
        const string text = "Streaming paragraph text arriving incrementally in a multi-agent workspace.";
        var pStyle = new AwAUI.Text.ParagraphStyle
        {
            TextStyle = new AwAUI.Text.TextStyle
            {
                FontFamilies = ["Inter", "sans-serif"],
                FontSize = 14f,
                Color = Color.Black,
            },
        };
        var layout = engine.CreateLayout(text, pStyle, 480f);
        var painter = new StreamRevealPainter();
        var options = StreamRevealOptions.DefaultFade with { Duration = TimeSpan.FromMilliseconds(260) };
        var batches = new[]
        {
            new LocalRevealBatch(20, 45, TimeSpan.FromMilliseconds(100)),
            new LocalRevealBatch(45, text.Length, TimeSpan.FromMilliseconds(160)),
        };
        var now = TimeSpan.FromMilliseconds(210);

        // Direct color-alpha path: zero PushLayer commands
        using var dcDirect = new AwAUI.Graphics.DrawingContext();
        var activeDirect = painter.Paint(
            dcDirect, engine, layout, Point.Zero, text, 14f, Color.Black,
            ["Inter", "sans-serif"], options, 110.0, batches, now, canUseDirectColorAlpha: true);
        Assert.True(activeDirect);
        var dlDirect = dcDirect.Finish();
        var directLayers = 0;
        var readerDirect = dlDirect.GetReader();
        while (readerDirect.MoveNext())
        {
            if (readerDirect.Op == AwAUI.Graphics.DrawOp.PushLayer) directLayers++;
        }
        Assert.Equal(0, directLayers);

        // Multi-color fallback path: uses PushLayer
        using var dcLayer = new AwAUI.Graphics.DrawingContext();
        var activeLayer = painter.Paint(
            dcLayer, engine, layout, Point.Zero, text, 14f, Color.Black,
            ["Inter", "sans-serif"], options, 110.0, batches, now, canUseDirectColorAlpha: false);
        Assert.True(activeLayer);
        var dlLayer = dcLayer.Finish();
        var fallbackLayers = 0;
        var readerLayer = dlLayer.GetReader();
        while (readerLayer.MoveNext())
        {
            if (readerLayer.Op == AwAUI.Graphics.DrawOp.PushLayer) fallbackLayers++;
        }
        Assert.True(fallbackLayers > 0);
    }

    [Fact]
    public void UICoalescedClock_CoalescesMultipleStreamsAndAdaptsCadence()
    {
        using var host = new MarkdownTestHost(width: 240f, height: 120f);
        host.Mount(new Div());

        var ticksA = 0;
        var ticksB = 0;
        using var subA = UICoalescedClock.Subscribe(host.Root, () => ticksA++, isStreamLoad: true);
        using var subB = UICoalescedClock.Subscribe(host.Root, () => ticksB++, isStreamLoad: true);

        Assert.Equal(2, UICoalescedClock.GetActiveStreamCount(host.Root));

        // Both subscribers share a single 33 ms hub timer and fire synchronously in the same tick.
        host.AdvanceClock(16);
        Assert.Equal(0, ticksA);
        Assert.Equal(0, ticksB);

        host.AdvanceClock(20);
        Assert.Equal(1, ticksA);
        Assert.Equal(1, ticksB);

        // With 6 concurrent streams, subsequent ticks adapt to 50 ms.
        using var subC = UICoalescedClock.Subscribe(host.Root, () => { }, isStreamLoad: true);
        using var subD = UICoalescedClock.Subscribe(host.Root, () => { }, isStreamLoad: true);
        using var subE = UICoalescedClock.Subscribe(host.Root, () => { }, isStreamLoad: true);
        using var subF = UICoalescedClock.Subscribe(host.Root, () => { }, isStreamLoad: true);
        Assert.Equal(6, UICoalescedClock.GetActiveStreamCount(host.Root));

        // Drain the previously-armed 33 ms tick so the new 50 ms schedule takes effect.
        host.AdvanceClock(35);
        var beforeAdaptive = ticksA;
        host.AdvanceClock(35);
        Assert.Equal(beforeAdaptive, ticksA);
        host.AdvanceClock(20);
        Assert.Equal(beforeAdaptive + 1, ticksA);
        Assert.Equal(beforeAdaptive + 1, ticksB);
    }

    private sealed class RecordingClipboard : Clipboard
    {
        public string? Text { get; set; }

        public override Task<string?> GetTextAsync() => Task.FromResult(Text);

        public override Task<bool> SetTextAsync(string text)
        {
            Text = text;
            return Task.FromResult(true);
        }
    }

    [Fact]
    public void MarkdownView_SelectionShortcuts_WorkOnNonLatinAndRemappedLayouts()
    {
        using var host = new MarkdownTestHost(width: 800f, height: 600f);
        var clipboard = new RecordingClipboard();
        host.Root.Input.Clipboard = clipboard;

        MarkdownView? view = null;
        host.Mount(new MarkdownView
        {
            Markdown = "# Heading\n\nHello **world**",
            OnReady = v => view = v,
        });

        Assert.NotNull(view);
        var hostEl = ((ISelectionHost)view!).HostElement;
        Assert.NotNull(hostEl);
        hostEl!.Focus();

        var primary = Shortcuts.PrimaryModifier;

        // Russian layout: physical KeyA reports "ф" (U+0444), physical KeyC reports "с" (U+0441).
        host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyA, primary, false, 0, TimeSpan.Zero, "ф"));
        Assert.False(view.Selection.IsEmpty);
        Assert.Contains("Hello world", view.SelectionController.GetSelectedText());

        host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyC, primary, false, 0, TimeSpan.Zero, "с"));
        Assert.NotNull(clipboard.Text);
        Assert.Contains("Hello world", clipboard.Text);
        Assert.DoesNotContain("**world**", clipboard.Text);

        host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyC, primary | KeyModifiers.Shift, false, 0, TimeSpan.Zero, "С"));
        Assert.NotNull(clipboard.Text);
        Assert.Contains("# Heading", clipboard.Text);
        Assert.Contains("**world**", clipboard.Text);

        // Alt / AltGraph combinations must not trigger copy or select-all.
        clipboard.Text = null;
        host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyC, primary | KeyModifiers.Alt, false, 0, TimeSpan.Zero, "с"));
        host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyC, primary | KeyModifiers.AltGraph, false, 0, TimeSpan.Zero, "с"));
        Assert.Null(clipboard.Text);

        view.Selection.Clear();
        host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyA, primary | KeyModifiers.Alt, false, 0, TimeSpan.Zero, "ф"));
        host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyA, primary | KeyModifiers.AltGraph, false, 0, TimeSpan.Zero, "ф"));
        Assert.True(view.Selection.IsEmpty);

        // Latin remapped layout (e.g. French AZERTY): physical KeyQ with logical "a" still selects all.
        host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyQ, primary, false, 0, TimeSpan.Zero, "a"));
        Assert.False(view.Selection.IsEmpty);

        // Mod+Shift+ArrowRight still falls through to word-wise selection extension.
        var firstBlock = view.Snapshot![0];
        var start = new TextPoint(0, firstBlock.Key, 0, 0);
        view.Selection.Set(start, start);
        host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.ArrowRight, KeyModifiers.Control | KeyModifiers.Shift, false, 0, TimeSpan.Zero, "ArrowRight"));
        Assert.Equal("Heading", view.SelectionController.GetSelectedText());
    }

    [Fact]
    public void MarkdownContextMenu_BuildOverlay_UsesInvariantCssUnderCommaDecimalCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            Assert.Equal("1,000", 1.0f.ToString("F3"));

            var style = new MarkdownStyle
            {
                CodeBackgroundColor = Color.FromRgb(25, 25, 25),
                CodeBorderColor = Color.FromRgba(240, 246, 252, 128),
                ForegroundColor = Color.FromRgb(242, 242, 242),
                SecondaryForegroundColor = Color.FromRgb(139, 148, 158),
            };
            var controller = new SelectionController(new StubSelectionHost());

            var overlay = MarkdownContextMenu.BuildOverlay(
                new Point(120.4f, 45.6f),
                new MarkdownServices(),
                style,
                controller,
                close: () => { },
                onFind: null);

            var styles = new List<string>();
            CollectStyles(overlay, styles);

            var menuStyle = Assert.Single(styles, s => s.Contains("min-width:168px;", StringComparison.Ordinal));
            Assert.Contains("left:120px;top:46px;", menuStyle, StringComparison.Ordinal);
            Assert.Contains("background:rgba(25,25,25,1.000);", menuStyle, StringComparison.Ordinal);
            Assert.Contains("border:1px solid rgba(240,246,252,0.502);", menuStyle, StringComparison.Ordinal);

            Assert.Contains(styles, s => s.Contains("color:rgba(242,242,242,1.000);", StringComparison.Ordinal));
            Assert.Contains(styles, s => s.Contains("color:rgba(139,148,158,1.000);", StringComparison.Ordinal));
            Assert.Contains(styles, s => s.Contains("background:rgba(240,246,252,0.502);", StringComparison.Ordinal));

            var rgbaCount = 0;
            foreach (var css in styles)
            {
                foreach (Match match in Regex.Matches(css, @"rgba\([^)]*\)"))
                {
                    rgbaCount++;
                    Assert.Matches(@"^rgba\(\d+,\d+,\d+,\d+\.\d+\)$", match.Value);
                }
            }
            Assert.True(rgbaCount >= 7);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    private static void CollectStyles(Node node, List<string> styles)
    {
        switch (node)
        {
            case Portal portal:
                foreach (var child in portal.Children) CollectStyles(child, styles);
                break;
            case ElementNode element:
                if (element.Style.Text is { Length: > 0 } css) styles.Add(css);
                foreach (var child in element.Children) CollectStyles(child, styles);
                break;
        }
    }

    private sealed class StubSelectionHost : ISelectionHost
    {
        public Element? HostElement => null;
        public UIRoot? Root => null;
        public SelectionModel Selection { get; } = new();
        public IEnumerable<ISelectableSegment> RealizedSegments() => [];
        public int EntryCount => 0;
        public DocumentSnapshot? GetSnapshot(int entry) => null;
        public string GetSource(int entry, int start, int length) => string.Empty;
    }
}
