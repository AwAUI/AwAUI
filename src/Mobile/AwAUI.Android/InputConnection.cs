using System;
using System.Diagnostics.CodeAnalysis;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.Android;

/// <summary>
/// Android <see cref="BaseInputConnection"/> implementation which exposes the AwAUI text model
/// to input methods and forwards their edit operations to <see cref="ITextInputClient"/>.
/// </summary>
internal sealed class AwAUIInputConnection : BaseInputConnection
{
    readonly ITextInputClient _client;
    readonly AndroidTextInput _inputMethod;
    int _batchDepth;

    public AwAUIInputConnection(View targetView, ITextInputClient client, AndroidTextInput inputMethod)
        : base(targetView, true)
    {
        _client = client;
        _inputMethod = inputMethod;
    }

    public override bool CommitText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        string value = text?.ToString() ?? string.Empty;
        int lengthBefore = _client.Length;
        int insertionStart = (_client.Composition ?? _client.Selection).Clamp(lengthBefore).Start;

        _client.Commit(value);
        int caret = insertionStart + MobileTextInputEditing.AndroidCursorOffsetInInsertedText(value.Length, newCursorPosition);
        caret = Math.Clamp(caret, 0, _client.Length);
        _client.Selection = TextInputRange.Caret(caret);
        NotifyStateChanged();
        return true;
    }

    public override bool SetComposingText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        string value = text?.ToString() ?? string.Empty;
        if (_client.Options.IsPassword)
        {
            CommitText(text, newCursorPosition);
            return true;
        }

        int relativeCaret = MobileTextInputEditing.AndroidCursorOffsetInInsertedText(value.Length, newCursorPosition);
        _client.SetComposition(value, TextInputRange.Caret(relativeCaret));
        NotifyStateChanged();
        return true;
    }

    public override bool FinishComposingText()
    {
        if (_client.Composition is { } composition)
        {
            string text = _client.GetText(composition);
            var selection = _client.Selection;
            _client.Commit(text);
            _client.Selection = selection.Clamp(_client.Length);
            NotifyStateChanged();
        }
        return true;
    }

    public override bool DeleteSurroundingText(int beforeLength, int afterLength)
    {
        MobileTextInputEditing.DeleteSurroundingText(_client, beforeLength, afterLength);
        NotifyStateChanged();
        return true;
    }

    public override bool SetSelection(int start, int end)
    {
        _client.Selection = new TextInputRange(start, end);
        NotifyStateChanged();
        return true;
    }

    public override Java.Lang.ICharSequence? GetTextBeforeCursorFormatted(int length, GetTextFlags flags)
    {
        if (length < 0) return null;
        string result = MobileTextInputEditing.GetTextBeforeCursor(_client, length);
        return ToCharSequence(result, flags);
    }

    public override Java.Lang.ICharSequence? GetTextAfterCursorFormatted(int length, GetTextFlags flags)
    {
        if (length < 0) return null;
        string result = MobileTextInputEditing.GetTextAfterCursor(_client, length);
        return ToCharSequence(result, flags);
    }

    public override Java.Lang.ICharSequence? GetSelectedTextFormatted(GetTextFlags flags)
    {
        var selection = _client.Selection.Clamp(_client.Length);
        if (selection.IsEmpty) return null;
        return ToCharSequence(_client.GetText(selection), flags);
    }

    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "This override is only called by Android API 31+.")]
    public override SurroundingText? GetSurroundingText(int beforeLength, int afterLength, int flags)
    {
        if (beforeLength < 0 || afterLength < 0) return null;
        var surrounding = MobileTextInputEditing.GetSurroundingText(_client, beforeLength, afterLength);
        return new SurroundingText(surrounding.Text, surrounding.SelectionStart, surrounding.SelectionEnd, surrounding.Offset);
    }

    public override CapitalizationMode GetCursorCapsMode(CapitalizationMode reqModes)
    {
        var selection = _client.Selection.Clamp(_client.Length);
        return TextUtils.GetCapsMode(_client.GetText(new TextInputRange(0, selection.End)), selection.End, reqModes);
    }

    public override ExtractedText? GetExtractedText(ExtractedTextRequest? request, GetTextFlags flags)
    {
        if (request is null) return null;
        string document = _client.GetText(new TextInputRange(0, _client.Length));
        var selection = _client.Selection.Clamp(document.Length);
        return new ExtractedText
        {
            Text = new Java.Lang.String(document),
            PartialStartOffset = -1,
            PartialEndOffset = document.Length,
            SelectionStart = selection.Start,
            SelectionEnd = selection.End,
            StartOffset = 0,
        };
    }

    public override bool BeginBatchEdit()
    {
        _batchDepth++;
        return true;
    }

    public override bool EndBatchEdit()
    {
        if (_batchDepth > 0 && --_batchDepth == 0)
            NotifyStateChanged();
        return true;
    }

    public override bool SendKeyEvent(KeyEvent? e)
    {
        if (e?.KeyCode != Keycode.Del)
            return base.SendKeyEvent(e);

        if (e.Action == KeyEventActions.Down)
        {
            string document = _client.GetText(new TextInputRange(0, _client.Length));
            TextInputRange range = MobileTextInputEditing.DeleteBackwardRange(document, _client.Selection);
            if (!range.IsEmpty)
            {
                _client.ReplaceRange(range, string.Empty);
                NotifyStateChanged();
            }
        }
        return true;
    }

    public override bool RequestCursorUpdates(int cursorUpdateMode)
    {
        _inputMethod.SetCursorUpdateRequest(cursorUpdateMode);
        if ((cursorUpdateMode & (int)CursorUpdate.Immediate) != 0)
            _inputMethod.NotifyEditorStateChanged(forceCursorAnchorInfo: true);
        return true;
    }

    public override void CloseConnection()
    {
        FinishComposingText();
        _inputMethod.SetCursorUpdateRequest(0);
        base.CloseConnection();
    }

    void NotifyStateChanged()
    {
        if (_batchDepth == 0)
            _inputMethod.NotifyEditorStateChanged();
    }

    static Java.Lang.ICharSequence ToCharSequence(string value, GetTextFlags flags)
    {
        // AwAUI only exposes immutable string snapshots. Styles therefore cannot be attached here;
        // asking for them degrades to the plain string, matching BaseInputConnection's fallback.
        return new Java.Lang.String(value);
    }
}
