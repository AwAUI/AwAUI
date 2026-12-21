using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

[Collection(nameof(ShortcutConventionsCollection))]
public sealed class TextEditingEventsAndHighlightsTests
{
    [Fact]
    public void SelectionChange_fires_and_ReplaceRange_preserves_caret_position()
    {
        var events = new List<(int Start, int End, string Text)>();
        var f = new TextInputFixture(_ => new TextArea
        {
            Id = "in",
            Value = "hello @pro world",
            OnSelectionChange = e => events.Add((e.SelectionStart, e.SelectionEnd, e.SelectedText)),
        }, "textarea { width: 320px; height: 60px; }");

        f.Focus();
        var input = f.Input();
        input.SetSelectionRange(6, 10);
        Assert.Contains(events, e => e.Start == 6 && e.End == 10 && e.Text == "@pro");

        var replaced = input.ReplaceRange(6, 10, "@Program.cs");
        Assert.True(replaced);
        Assert.Equal("hello @Program.cs world", input.Value);
        Assert.Equal(17, input.SelectionStart);
        Assert.Equal(17, input.SelectionEnd);
    }

    [Fact]
    public void HighlightSpans_paint_background_under_text()
    {
        var bg = new Color(0.95f, 0.2f, 0.2f, 1f);
        var f = new TextInputFixture(_ => new TextArea
        {
            Id = "in",
            Value = "abcd",
            CaretBlinkInterval = TimeSpan.Zero,
            Style = "width: 200px; height: 40px; background-color: #ffffff; border: 0; padding: 4px; color: rgba(0,0,0,0);",
            HighlightSpans = [new InputHighlightSpan(0, 2, Background: bg)],
        }, "");

        var input = f.Input();
        var rect = input.BoundingRect;
        var pixels = f.Pixels();
        var x = (int)MathF.Round(rect.X + 8);
        var y = (int)MathF.Round(rect.Y + 8);
        var idx = (y * 400 + x) * 4;
        var r = pixels[idx];
        var g = pixels[idx + 1];
        Assert.True(r > 200 && g < 100, $"expected highlight background red pixel, got ({pixels[idx]},{pixels[idx + 1]},{pixels[idx + 2]},{pixels[idx + 3]})");
    }

    [Fact]
    public void Copy_cut_paste_events_fire_and_can_prevent_default()
    {
        var log = new List<string>();
        var mod = Shortcuts.UseMacConventions ? KeyModifiers.Meta : KeyModifiers.Control;
        var f = new TextInputFixture(_ => new TextArea
        {
            Id = "in",
            Value = "hello",
            OnCopy = e =>
            {
                log.Add("copy:" + e.Text);
                e.PreventDefault();
            },
            OnCut = e =>
            {
                log.Add("cut:" + e.Text);
                e.PreventDefault();
            },
            OnPaste = e =>
            {
                log.Add("paste");
                e.PreventDefault();
            },
        }, "textarea { width: 240px; height: 60px; }");

        f.Focus();
        f.Input().SetSelectionRange(0, 5);
        f.Key(PhysicalKey.KeyC, mod);
        f.Key(PhysicalKey.KeyX, mod);
        f.Key(PhysicalKey.KeyV, mod);

        Assert.Equal(["copy:hello", "cut:hello", "paste"], log);
        Assert.Equal("hello", f.Input().Value);
    }

    [Fact]
    public void DoubleClick_fires_with_ClickCount_two_on_rapid_left_clicks()
    {
        var clickCounts = new List<int>();
        var doubleClicks = 0;
        var f = new TextInputFixture(_ => new Div
        {
            Id = "target",
            Style = "width: 120px; height: 40px;",
            OnClick = e => clickCounts.Add(e.ClickCount),
            OnDoubleClick = e =>
            {
                Assert.Equal(2, e.ClickCount);
                doubleClicks++;
            },
        }, "");

        f.Click(20, 20, timestampMs: 100);
        f.Click(20, 20, timestampMs: 250);

        Assert.Equal([1, 2], clickCounts);
        Assert.Equal(1, doubleClicks);
    }

    [Fact]
    public void Composition_events_fire_and_KeyEvent_reports_IsComposing()
    {
        var log = new List<string>();
        bool? sawComposingKey = null;
        var f = new TextInputFixture(_ => new TextArea
        {
            Id = "in",
            Value = "",
            OnCompositionStart = e => log.Add("start:" + e.Data),
            OnCompositionUpdate = e => log.Add("update:" + e.Data),
            OnCompositionEnd = e => log.Add("end:" + e.Data),
            OnKeyDown = e => sawComposingKey = e.IsComposing,
        }, "textarea { width: 240px; height: 60px; }");

        f.Focus();
        f.Ime.Compose("ni", 0, 2);
        f.Key(PhysicalKey.Enter);
        f.Ime.CommitComposition("你");

        Assert.True(sawComposingKey);
        Assert.Equal(["start:ni", "update:ni", "end:你"], log);
        Assert.Equal("你", f.Input().Value);
    }
}
