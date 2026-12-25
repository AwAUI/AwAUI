using AwAUI.iOS;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

public class MobileTextInputEditingTests
{
    [Fact]
    public void Grapheme_boundaries_keep_extended_clusters_together()
    {
        const string text = "a👨‍👩‍👧‍👦b";

        Assert.Equal(1, MobileTextInputEditing.NextGraphemeBoundary(text, 0));
        Assert.Equal(12, MobileTextInputEditing.NextGraphemeBoundary(text, 1));
        Assert.Equal(13, MobileTextInputEditing.NextGraphemeBoundary(text, 12));
        Assert.Equal(1, MobileTextInputEditing.PreviousGraphemeBoundary(text, 12));
        Assert.Equal(0, MobileTextInputEditing.PreviousGraphemeBoundary(text, 1));
    }

    [Fact]
    public void Grapheme_boundaries_cover_flags_combining_marks_and_emoji_modifiers()
    {
        Assert.Equal(4, MobileTextInputEditing.NextGraphemeBoundary("🇺🇸x", 0));
        Assert.Equal(2, MobileTextInputEditing.NextGraphemeBoundary("e\u0301x", 0));
        Assert.Equal(4, MobileTextInputEditing.NextGraphemeBoundary("👍🏽x", 0));
    }

    [Fact]
    public void Move_by_graphemes_counts_visible_characters_not_utf16_units()
    {
        const string text = "a👨‍👩‍👧‍👦b";

        Assert.Equal(12, MobileTextInputEditing.MoveByGraphemes(text, 1, 1));
        Assert.Equal(1, MobileTextInputEditing.MoveByGraphemes(text, 12, -1));
        Assert.Equal(13, MobileTextInputEditing.MoveByGraphemes(text, 0, 3));
        Assert.Null(MobileTextInputEditing.MoveByGraphemes(text, 0, 4));
        Assert.Null(MobileTextInputEditing.MoveByGraphemes(text, 13, -4));
    }

    [Fact]
    public void Directional_movement_clamps_at_document_edges()
    {
        const string text = "a👨‍👩‍👧‍👦b";

        Assert.Equal(text.Length, MobileTextInputEditing.MoveInDirection(text, 12, forward: true, 10));
        Assert.Equal(0, MobileTextInputEditing.MoveInDirection(text, 1, forward: false, 10));
    }

    [Fact]
    public void Delete_backward_deletes_selection_or_previous_grapheme()
    {
        const string text = "a👨‍👩‍👧‍👦b";

        Assert.Equal(new TextInputRange(2, 6), MobileTextInputEditing.DeleteBackwardRange(text, new TextInputRange(2, 6)));
        Assert.Equal(new TextInputRange(1, 12), MobileTextInputEditing.DeleteBackwardRange(text, TextInputRange.Caret(12)));
        Assert.Equal(new TextInputRange(12, 13), MobileTextInputEditing.DeleteBackwardRange(text, TextInputRange.Caret(13)));
        Assert.Equal(new TextInputRange(0, 0), MobileTextInputEditing.DeleteBackwardRange(text, TextInputRange.Caret(0)));
    }

    [Fact]
    public void Grapheme_range_at_offset_returns_whole_cluster()
    {
        const string text = "a👨‍👩‍👧‍👦b";

        Assert.Equal(new TextInputRange(1, 12), MobileTextInputEditing.GraphemeRangeAt(text, 1));
        Assert.Equal(new TextInputRange(1, 12), MobileTextInputEditing.GraphemeRangeAt(text, 8));
        Assert.Equal(new TextInputRange(12, 13), MobileTextInputEditing.GraphemeRangeAt(text, 12));
    }

    [Theory]
    [InlineData(5, 1, 5)]
    [InlineData(5, 0, 0)]
    [InlineData(5, -2, 0)]
    [InlineData(5, 3, 5)]
    [InlineData(0, 1, 0)]
    public void Android_cursor_position_is_translated_and_clamped(int textLength, int newCursorPosition, int expected)
    {
        Assert.Equal(expected, MobileTextInputEditing.AndroidCursorOffsetInInsertedText(textLength, newCursorPosition));
    }

    [Fact]
    public void Context_queries_use_selection_edges_and_clamp_lengths()
    {
        var client = new FakeClient("0123456789") { Selection = new TextInputRange(4, 6) };

        Assert.Equal("23", MobileTextInputEditing.GetTextBeforeCursor(client, 2));
        Assert.Equal("6789", MobileTextInputEditing.GetTextAfterCursor(client, 10));
        Assert.Equal("45", MobileTextInputEditing.GetSelectedText(client));
        client.Selection = TextInputRange.Caret(4);
        Assert.Equal(string.Empty, MobileTextInputEditing.GetSelectedText(client));
    }

    [Fact]
    public void Surrounding_text_reports_relative_selection_and_document_offset()
    {
        var client = new FakeClient("0123456789") { Selection = new TextInputRange(4, 6) };

        var surrounding = MobileTextInputEditing.GetSurroundingText(client, beforeLength: 3, afterLength: 2);

        Assert.Equal("1234567", surrounding.Text);
        Assert.Equal(3, surrounding.SelectionStart);
        Assert.Equal(5, surrounding.SelectionEnd);
        Assert.Equal(1, surrounding.Offset);
    }

    [Fact]
    public void Delete_surrounding_text_preserves_the_selection_itself()
    {
        var client = new FakeClient("abcdeFG") { Selection = new TextInputRange(2, 4) };

        MobileTextInputEditing.DeleteSurroundingText(client, beforeLength: 2, afterLength: 2);

        Assert.Equal("cdG", client.Text);
        Assert.Equal(2, client.ReplaceCount);
    }

    [Fact]
    public void Delete_surrounding_zero_zero_is_a_noop()
    {
        var client = new FakeClient("abcde") { Selection = new TextInputRange(1, 3) };

        MobileTextInputEditing.DeleteSurroundingText(client, 0, 0);

        Assert.Equal("abcde", client.Text);
        Assert.Equal(0, client.ReplaceCount);
    }

    [Fact]
    public void Character_index_uses_client_caret_geometry()
    {
        var client = new FakeClient(new string('x', 10));

        Assert.Equal(2, MobileTextInputEditing.CharacterIndexAtPoint(client, new Point(25, 5)));
        Assert.Equal(0, MobileTextInputEditing.CharacterIndexAtPoint(client, new Point(-100, 5)));
        Assert.Equal(10, MobileTextInputEditing.CharacterIndexAtPoint(client, new Point(1000, 5)));
    }

    [Fact]
    public void Delete_forward_range_preserves_grapheme_clusters_and_selection()
    {
        Assert.Equal(TextInputRange.Caret(0), MobileTextInputEditing.DeleteForwardRange("", TextInputRange.Caret(0)));
        Assert.Equal(new TextInputRange(0, 2), MobileTextInputEditing.DeleteForwardRange("👍a", TextInputRange.Caret(0)));
        Assert.Equal(new TextInputRange(1, 3), MobileTextInputEditing.DeleteForwardRange("hello", new TextInputRange(1, 3)));
    }

    [Fact]
    public void Edit_menu_capabilities_respect_selection_password_and_readonly()
    {
        var normal = new FakeClient("hello world") { Selection = new TextInputRange(0, 5) };
        Assert.True(MobileTextInputEditing.CanCopy(normal));
        Assert.True(MobileTextInputEditing.CanCut(normal));
        Assert.True(MobileTextInputEditing.CanPaste(normal, clipboardHasText: true));
        Assert.False(MobileTextInputEditing.CanPaste(normal, clipboardHasText: false));
        Assert.True(MobileTextInputEditing.CanSelectAll(normal));

        Assert.True(MobileTextInputEditing.SelectAll(normal));
        Assert.False(MobileTextInputEditing.CanSelectAll(normal));

        var pwd = new FakeClient("secret")
        {
            Options = new TextInputOptions(TextInputContentType.Password),
            Selection = new TextInputRange(0, 6),
        };
        Assert.False(MobileTextInputEditing.CanCopy(pwd));
        Assert.False(MobileTextInputEditing.CanCut(pwd));
        Assert.True(MobileTextInputEditing.CanPaste(pwd, clipboardHasText: true));

        var ro = new FakeClient("readonly")
        {
            Options = new TextInputOptions { IsReadOnly = true },
            Selection = new TextInputRange(0, 4),
        };
        Assert.True(MobileTextInputEditing.CanCopy(ro));
        Assert.False(MobileTextInputEditing.CanCut(ro));
        Assert.False(MobileTextInputEditing.CanPaste(ro, clipboardHasText: true));
    }

    [Fact]
    public void Copy_cut_paste_word_selection_and_composing_region_work()
    {
        var client = new FakeClient("hello world") { Selection = new TextInputRange(6, 11) };
        Assert.True(MobileTextInputEditing.TryCopySelection(client, out string copied));
        Assert.Equal("world", copied);

        Assert.True(MobileTextInputEditing.TryCutSelection(client, out string cut));
        Assert.Equal("world", cut);
        Assert.Equal("hello ", client.Text);

        Assert.True(MobileTextInputEditing.PasteText(client, "AwAUI"));
        Assert.Equal("hello AwAUI", client.Text);

        Assert.Equal(new TextInputRange(6, 11), MobileTextInputEditing.WordRangeAt("hello AwAUI", 8));
        Assert.Equal(new TextInputRange(0, 5), MobileTextInputEditing.WordRangeAt("hello AwAUI", 5));

        Assert.True(MobileTextInputEditing.SetComposingRegion(client, 6, 11));
        Assert.Equal(new TextInputRange(6, 11), client.Composition);
        Assert.Equal("hello AwAUI", client.Text);
    }

    [Fact]
    public void Windowed_client_editing_avoids_full_document_copy_on_large_documents()
    {
        string prefix = new string('a', 20_000);
        string suffix = new string('b', 20_000);
        const string middle = " hello 👨‍👩‍👧‍👦 world ";
        var client = new FakeClient(prefix + middle + suffix);
        int wordStart = prefix.Length + 1;
        int emojiStart = prefix.Length + 7;
        int emojiEnd = emojiStart + "👨‍👩‍👧‍👦".Length;

        client.Selection = TextInputRange.Caret(emojiEnd);
        client.ResetReadTracking();

        var back = MobileTextInputEditing.DeleteBackwardRange(client);
        Assert.Equal(new TextInputRange(emojiStart, emojiEnd), back);
        Assert.True(client.MaxGetTextLength < 512, $"Expected windowed read, got {client.MaxGetTextLength}");

        client.Selection = TextInputRange.Caret(emojiStart);
        client.ResetReadTracking();
        var fwd = MobileTextInputEditing.DeleteForwardRange(client);
        Assert.Equal(new TextInputRange(emojiStart, emojiEnd), fwd);
        Assert.True(client.MaxGetTextLength < 512, $"Expected windowed read, got {client.MaxGetTextLength}");

        client.ResetReadTracking();
        Assert.Equal(emojiEnd, MobileTextInputEditing.MoveByGraphemes(client, emojiStart, 1));
        Assert.Equal(emojiStart, MobileTextInputEditing.MoveByGraphemes(client, emojiEnd, -1));
        Assert.Equal(new TextInputRange(emojiStart, emojiEnd), MobileTextInputEditing.GraphemeRangeAt(client, emojiStart + 2));
        Assert.Equal(new TextInputRange(wordStart, wordStart + 5), MobileTextInputEditing.WordRangeAt(client, wordStart + 2));
        Assert.True(client.MaxGetTextLength < 512, $"Expected windowed reads, got {client.MaxGetTextLength}");
    }

    [Fact]
    public void Delete_backward_edits_active_composition_without_forcing_commit()
    {
        var client = new FakeClient("hello") { Selection = TextInputRange.Caret(5) };
        client.SetComposition("nih", TextInputRange.Caret(3));
        Assert.Equal("hellonih", client.Text);
        Assert.Equal(new TextInputRange(5, 8), client.Composition);

        Assert.True(MobileTextInputEditing.DeleteBackward(client));
        Assert.Equal("helloni", client.Text);
        Assert.Equal(new TextInputRange(5, 7), client.Composition);
        Assert.Equal(TextInputRange.Caret(7), client.Selection);
        Assert.Equal(0, client.ReplaceCount);

        Assert.True(MobileTextInputEditing.DeleteBackward(client));
        Assert.Equal("hellon", client.Text);
        Assert.Equal(new TextInputRange(5, 6), client.Composition);

        Assert.True(MobileTextInputEditing.DeleteBackward(client));
        Assert.Equal("hello", client.Text);
        Assert.Null(client.Composition);
        Assert.Equal(TextInputRange.Caret(5), client.Selection);
        Assert.Equal(0, client.ReplaceCount);

        // Once composition is cleared, subsequent backspace deletes normally via ReplaceRange.
        Assert.True(MobileTextInputEditing.DeleteBackward(client));
        Assert.Equal("hell", client.Text);
        Assert.Equal(1, client.ReplaceCount);
    }

    [Fact]
    public void Single_line_return_text_detection_distinguishes_multiline_and_single_line()
    {
        var single = new FakeClient("abc") { Options = new TextInputOptions(TextInputContentType.Text, multiline: false) };
        var multi = new FakeClient("abc") { Options = new TextInputOptions(TextInputContentType.Text, multiline: true) };

        Assert.True(MobileTextInputEditing.IsSingleLineReturnText(single, "\n"));
        Assert.True(MobileTextInputEditing.IsSingleLineReturnText(single, "\r\n"));
        Assert.False(MobileTextInputEditing.IsSingleLineReturnText(single, "a\n"));
        Assert.False(MobileTextInputEditing.IsSingleLineReturnText(multi, "\n"));
    }

    [Fact]
    public void Ios_utf16_position_offset_is_exact_inverse_across_surrogates_and_emoji()
    {
        const string text = "a👨‍👩‍👧‍👦b";
        int len = text.Length; // 13 UTF-16 code units

        Assert.Equal(12, IosInputMapping.OffsetUtf16Position(1, 11, len));
        Assert.Equal(1, IosInputMapping.OffsetUtf16Position(12, -11, len));
        Assert.Equal(len, IosInputMapping.OffsetUtf16Position(0, len, len));
        Assert.Null(IosInputMapping.OffsetUtf16Position(0, len + 1, len));
        Assert.Null(IosInputMapping.OffsetUtf16Position(0, -1, len));
    }

    [Fact]
    public void Ios_sync_state_suppresses_redundant_delegate_notifications_and_detects_app_edits()
    {
        var client = new FakeClient("hello") { Selection = TextInputRange.Caret(5) };
        client.SetComposition("ni", TextInputRange.Caret(2));

        // After a UIKit-initiated SetMarkedText, capturing state suppresses a redundant AfterFrame notification.
        var synced = IosTextInputSyncState.Capture(client);
        Assert.Equal(IosTextInputDelegateNotification.None, IosInputMapping.DiffTextInputSyncState(synced, IosTextInputSyncState.Capture(client)));

        // A pure selection change (e.g. touch tap) only triggers Selection notification.
        client.Selection = new TextInputRange(5, 7);
        var selDiff = IosInputMapping.DiffTextInputSyncState(synced, IosTextInputSyncState.Capture(client));
        Assert.Equal(IosTextInputDelegateNotification.Selection, selDiff);

        // A same-length programmatic text replacement triggers both Text and Selection notifications.
        client.Commit("ni");
        synced = IosTextInputSyncState.Capture(client);
        client.ReplaceRange(new TextInputRange(0, 7), "goodbye");
        var textDiff = IosInputMapping.DiffTextInputSyncState(synced, IosTextInputSyncState.Capture(client));
        Assert.Equal(IosTextInputDelegateNotification.Text | IosTextInputDelegateNotification.Selection, textDiff);
    }

    [Fact]
    public void Ios_long_press_point_filter_accepts_inside_field_and_rejects_far_points()
    {
        var client = new FakeClient("hello") { Options = new TextInputOptions(TextInputContentType.Text, multiline: false) };
        Assert.True(IosInputMapping.IsPointNearClientBounds(client, new Point(20, 5)));
        Assert.False(IosInputMapping.IsPointNearClientBounds(client, new Point(20, 200)));
        Assert.False(IosInputMapping.IsPointNearClientBounds(client, new Point(20, -100)));
    }

    sealed class FakeClient : ITextInputClient
    {
        string _text;

        public FakeClient(string text) => _text = text;

        public string Text => _text;
        public int ReplaceCount { get; private set; }
        public int MaxGetTextLength { get; private set; }
        public void ResetReadTracking() => MaxGetTextLength = 0;
        public TextInputOptions Options { get; set; }
        public int Length => _text.Length;
        public TextInputRange Selection { get; set; }
        public TextInputRange? Composition { get; private set; }

        public string GetText(TextInputRange range)
        {
            var r = range.Clamp(Length);
            if (r.Length > MaxGetTextLength) MaxGetTextLength = r.Length;
            return r.IsEmpty ? string.Empty : _text.Substring(r.Start, r.Length);
        }

        public Rect GetCaretRect() => GetTextBounds(TextInputRange.Caret(Selection.Start));
        public Rect GetTextBounds(TextInputRange range) => new(range.Start * 10, 0, 10, 10);

        public void SetComposition(string text, TextInputRange selection)
        {
            var target = Composition ?? Selection.Clamp(Length);
            Replace(target, text);
            Composition = text.Length == 0 ? null : new TextInputRange(target.Start, target.Start + text.Length);
            var rel = selection.Clamp(text.Length);
            Selection = new TextInputRange(target.Start + rel.Start, target.Start + rel.End);
        }

        public void Commit(string text)
        {
            var target = Composition ?? Selection.Clamp(Length);
            Replace(target, text);
            Composition = null;
            Selection = TextInputRange.Caret(target.Start + text.Length);
        }

        public void ReplaceRange(TextInputRange range, string text)
        {
            ReplaceCount++;
            Replace(range.Clamp(Length), text);
        }

        void Replace(TextInputRange range, string text)
        {
            _text = _text.Remove(range.Start, range.Length).Insert(range.Start, text);
            int delta = text.Length - range.Length;
            if (Composition is { } comp)
            {
                if (range.End <= comp.Start)
                    Composition = new TextInputRange(comp.Start + delta, comp.End + delta);
                else if (range.Start < comp.End)
                    Composition = null;
            }
            Selection = TextInputRange.Caret(range.Start + text.Length);
        }
    }
}
