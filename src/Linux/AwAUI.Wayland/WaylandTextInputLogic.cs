using System;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.Wayland;

internal readonly struct WaylandSurroundingText
{
    public WaylandSurroundingText(string text, int cursorUtf16Index, int anchorUtf16Index, int startUtf16Index)
    {
        Text = text;
        CursorUtf16Index = cursorUtf16Index;
        AnchorUtf16Index = anchorUtf16Index;
        StartUtf16Index = startUtf16Index;
    }

    public string Text { get; }
    public int CursorUtf16Index { get; }
    public int AnchorUtf16Index { get; }
    public int StartUtf16Index { get; }
    public int CursorUtf8Index => WaylandTextInputLogic.Utf16IndexToUtf8ByteIndex(Text, CursorUtf16Index);
    public int AnchorUtf8Index => WaylandTextInputLogic.Utf16IndexToUtf8ByteIndex(Text, AnchorUtf16Index);
}

/// <summary>Pure conversions for zwp_text_input_v3. Protocol indices are UTF-8 byte offsets; AwAUI uses UTF-16 code units.</summary>
internal static class WaylandTextInputLogic
{
    public const int MaxSurroundingTextBytes = 4000;

    public static int Utf16IndexToUtf8ByteIndex(string text, int utf16Index)
    {
        if (utf16Index <= 0) return 0;
        if (utf16Index > text.Length) utf16Index = text.Length;
#if NETSTANDARD2_0
        return Encoding.UTF8.GetByteCount(text.Substring(0, utf16Index));
#else
        return Encoding.UTF8.GetByteCount(text.AsSpan(0, utf16Index));
#endif
    }

    /// <summary>Converts a UTF-8 byte count inside a substring to a UTF-16 length, stopping at the first incomplete character.</summary>
    public static int Utf8ByteCountToUtf16Length(string text, int startUtf16Index, int byteCount)
    {
        int end = Math.Min(text.Length, startUtf16Index + Math.Max(0, byteCount) * 2 + 4);
        int bestLength = 0;
        int bytes = 0;
        int pos = startUtf16Index;
        while (pos < end)
        {
            int charLen = char.IsHighSurrogate(text[pos]) && pos + 1 < end && char.IsLowSurrogate(text[pos + 1]) ? 2 : 1;
            int charBytes = Utf8ByteCount(text, pos, charLen);
            if (bytes + charBytes > byteCount) break;
            bytes += charBytes;
            bestLength += charLen;
            pos += charLen;
        }
        return bestLength;
    }

    static int Utf8ByteCount(string text, int index, int utf16Length)
    {
#if NETSTANDARD2_0
        return Encoding.UTF8.GetByteCount(text.Substring(index, utf16Length));
#else
        return Encoding.UTF8.GetByteCount(text.AsSpan(index, utf16Length));
#endif
    }

    /// <summary>Returns the document range described by delete_surrounding_text around <paramref name="caretUtf16Index"/>.</summary>
    public static TextInputRange DeleteRange(string document, int caretUtf16Index, uint beforeBytes, uint afterBytes)
    {
        caretUtf16Index = Math.Min(document.Length, Math.Max(0, caretUtf16Index));
        int beforeLen = beforeBytes == 0 ? 0 : Utf8ByteCountToUtf16LengthBackward(document, caretUtf16Index, (int)Math.Min(int.MaxValue, beforeBytes));
        int afterLen = afterBytes == 0 ? 0 : Utf8ByteCountToUtf16Length(document, caretUtf16Index, (int)Math.Min(int.MaxValue, afterBytes));
        return new TextInputRange(caretUtf16Index - beforeLen, caretUtf16Index + afterLen).Clamp(document.Length);
    }

    static int Utf8ByteCountToUtf16LengthBackward(string text, int endUtf16Index, int byteCount)
    {
        int bytes = 0, length = 0, pos = endUtf16Index;
        while (pos > 0)
        {
            int charLen = char.IsLowSurrogate(text[pos - 1]) && pos >= 2 && char.IsHighSurrogate(text[pos - 2]) ? 2 : 1;
            int charBytes = Utf8ByteCount(text, pos - charLen, charLen);
            if (bytes + charBytes > byteCount) break;
            bytes += charBytes;
            length += charLen;
            pos -= charLen;
        }
        return length;
    }

    /// <summary>
    /// Builds surrounding text for the protocol. The composition is removed (the protocol counts bytes in committed text),
    /// and the result is capped at the protocol's 4000-byte limit around the active selection end.
    /// </summary>
    public static WaylandSurroundingText CreateSurroundingText(string document, TextInputRange selection, TextInputRange? composition, int maxBytes = MaxSurroundingTextBytes)
    {
        selection = selection.Clamp(document.Length);
        int adjustCursor = 0, adjustAnchor = 0;
        if (composition is { } comp)
        {
            comp = comp.Clamp(document.Length);
            document = document.Remove(comp.Start, comp.Length);
            int Shift(int index)
            {
                if (index >= comp.End) return index - comp.Length;
                if (index > comp.Start) return comp.Start;
                return index;
            }
            adjustCursor = Shift(selection.End);
            adjustAnchor = Shift(selection.Start);
            selection = new TextInputRange(adjustAnchor, adjustCursor);
        }

        if (Encoding.UTF8.GetByteCount(document) <= maxBytes)
            return new WaylandSurroundingText(document, selection.End, selection.Start, 0);

        // If the selection itself is too large, fall back to a caret-sized excerpt around the active end.
        int selStart = Math.Min(selection.Start, selection.End);
        int selEnd = Math.Max(selection.Start, selection.End);
        int start = selStart, end = selEnd;
        if (Utf16IndexToUtf8ByteIndex(document.Substring(selStart, selEnd - selStart), selEnd - selStart) > maxBytes)
            start = end = selection.End;

        int used = Encoding.UTF8.GetByteCount(document.Substring(start, end - start));
        int remaining = maxBytes - used;
        int beforeBytes = remaining / 2;
        int beforeLen = Utf8ByteCountToUtf16LengthBackward(document, start, beforeBytes);
        start -= beforeLen;
        used += beforeLen == 0 ? 0 : Utf16IndexToUtf8ByteIndex(document.Substring(start, beforeLen), beforeLen);

        remaining = maxBytes - used;
        int afterLen = Utf8ByteCountToUtf16Length(document, end, remaining);
        end += afterLen;
        string text = document.Substring(start, end - start);
        int cursor = Math.Max(0, Math.Min(text.Length, selection.End - start));
        int anchor = selection.Start >= start && selection.Start <= end ? selection.Start - start : cursor;
        return new WaylandSurroundingText(text, cursor, anchor, start);
    }

    /// <summary>Maps zwp_text_input_v3 preedit cursor byte offsets to UTF-16 selection relative to the preedit start.</summary>
    public static TextInputRange PreeditSelection(string preedit, int cursorBegin, int cursorEnd)
    {
        if (cursorBegin < 0 || cursorEnd < 0)
            return TextInputRange.Caret(preedit.Length);
        int begin = Utf8ByteCountToUtf16Length(preedit, 0, cursorBegin);
        int end = Utf8ByteCountToUtf16Length(preedit, 0, cursorEnd);
        return new TextInputRange(begin, end).Clamp(preedit.Length);
    }

    public static (uint Hint, uint Purpose) MapContentType(TextInputOptions options)
    {
        uint purpose = options.ContentType switch
        {
            TextInputContentType.Number => 3,
            TextInputContentType.Email => 6,
            TextInputContentType.Url => 5,
            TextInputContentType.Phone => 4,
            TextInputContentType.Password => 8,
            _ => 0,
        };
        uint hint = 0;
        if (options.AutoCorrect && options.ShowSuggestions) hint |= 0x1 | 0x2;
        if (options.Multiline) hint |= 0x200;
        if (options.IsSensitive || options.IsPassword) hint |= 0x80;
        if (options.IsPassword) hint |= 0x40;
        return (hint, purpose);
    }
}
