using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Platform;
using AwAUI.Wayland;
using static AwAUI.WebView.Linux.Interop.WebKitGtkNative;
using static AwAUI.WebView.Linux.Interop.WpeNative;

namespace AwAUI.WebView.Linux;

/// <summary>把 WPE 可编辑元素接入父窗口的 text-input-v3，避免为嵌入视图绑定第二个 seat。</summary>
internal sealed unsafe class WpeInputMethod(TextInputMethod input, WpeView view) : ITextInputClient
{
    IntPtr _context;
    Rect _caret;
    string _surrounding = string.Empty;
    string _preedit = string.Empty;
    uint _preeditCursor;
    TextInputRange _selection;

    public TextInputOptions Options { get; private set; }
    public int Length => _surrounding.Length + _preedit.Length;
    public TextInputRange? Composition => _preedit.Length == 0 ? null : new(_selection.End, _selection.End + _preedit.Length);
    public TextInputRange Selection
    {
        get => _preedit.Length == 0 ? _selection : TextInputRange.Caret(_selection.End + (int)_preeditCursor);
        set => _selection = value.Clamp(_surrounding.Length);
    }

    public string GetText(TextInputRange range)
    {
        range = range.Clamp(Length);
        string text = _preedit.Length == 0 ? _surrounding : _surrounding.Insert(_selection.End, _preedit);
        return text.Substring(range.Start, range.Length);
    }

    public Rect GetCaretRect() => new(view.Bounds.X + _caret.X, view.Bounds.Y + _caret.Y, _caret.Width, _caret.Height);
    public Rect GetTextBounds(TextInputRange range) => GetCaretRect();

    internal void NotifyCaretChanged()
    {
        if (input.Client == this) input.NotifyStateChanged();
    }

    internal void Blur()
    {
        if (input.Client == this) input.SetClient(null);
        _preedit = _surrounding = string.Empty;
        _preeditCursor = 0;
        _selection = default;
        if (_context == IntPtr.Zero) return;
        IntPtr context = _context;
        _context = IntPtr.Zero;
        g_object_unref(context);
    }

    public void Commit(string text)
    {
        if (_context == IntPtr.Zero) return;
        fixed (byte* utf8 = Encoding.UTF8.GetBytes(text + "\0"))
            Emit("committed"u8, utf8);
    }

    public void SetComposition(string text, TextInputRange selection)
    {
        if (_context == IntPtr.Zero || (text.Length == 0 && _preedit.Length == 0)) return;
        if (_preedit.Length == 0) Emit("preedit-started"u8);
        _preedit = text;
        _preeditCursor = (uint)selection.Clamp(text.Length).Start;
        Emit("preedit-changed"u8);
        if (text.Length == 0) Emit("preedit-finished"u8);
    }

    public void ReplaceRange(TextInputRange range, string text)
    {
        range = range.Clamp(_surrounding.Length);
        if (!range.IsEmpty) Emit("delete-surrounding"u8, null, range.Start - _selection.End, (uint)range.Length);
        if (text.Length != 0) Commit(text);
    }

    // g_signal_emit_by_name 是可变参数函数。使用固定 ABI 的 emitv，第二项起为信号参数。
    void Emit(ReadOnlySpan<byte> name, byte* text = null, int offset = 0, uint count = 0)
    {
        if (_context == IntPtr.Zero) return;
        nuint type = wpe_input_method_context_get_type();
        uint id;
        fixed (byte* signal = name) id = g_signal_lookup(signal, type);
        if (id == 0) return;
        GValue* args = stackalloc GValue[3] { default, default, default };
        g_value_set_object(g_value_init(args, type), _context);
        if (text != null)
            g_value_set_static_string(g_value_init(args + 1, 16 << 2), text); // G_TYPE_STRING
        else if (count != 0)
        {
            g_value_set_int(g_value_init(args + 1, 6 << 2), offset); // G_TYPE_INT
            g_value_set_uint(g_value_init(args + 2, 7 << 2), count); // G_TYPE_UINT
        }
        g_signal_emitv(args, id, 0, null);
        if (args[2].Type != 0) g_value_unset(args + 2);
        if (args[1].Type != 0) g_value_unset(args + 1);
        g_value_unset(args);
    }

    internal static TextInputOptions MapOptions(int purpose, uint hints) => new(purpose switch
    {
        2 or 3 => TextInputContentType.Number,
        4 => TextInputContentType.Phone,
        5 => TextInputContentType.Url,
        6 => TextInputContentType.Email,
        8 or 9 => TextInputContentType.Password,
        11 => TextInputContentType.Search,
        _ => TextInputContentType.Text,
    }, autoCorrect: (hints & ((1u << 1) | (1u << 11))) == 0);

    // 两个原生 API 使用 UTF-8 字节下标，ITextInputClient 使用 UTF-16。只保留协议允许的光标附近文本。
    internal static (string Text, TextInputRange Selection) DecodeSurrounding(ReadOnlySpan<byte> text, int cursor, int anchor)
    {
        const int limit = WaylandTextInputLogic.MaxSurroundingTextBytes;
        cursor = Math.Clamp(cursor, 0, text.Length);
        anchor = Math.Clamp(anchor, 0, text.Length);
        if (Math.Abs(anchor - cursor) > limit) anchor = cursor;
        int start = Math.Max(0, Math.Min(anchor, cursor) - (limit - Math.Abs(anchor - cursor)) / 2);
        int end = start + Math.Min(text.Length - start, limit);
        while (start < end && (text[start] & 0xc0) == 0x80) start++;
        while (end < text.Length && end > start && (text[end] & 0xc0) == 0x80) end--;
        text = text[start..end];
        int a = Encoding.UTF8.GetCharCount(text[..Math.Clamp(anchor - start, 0, text.Length)]);
        int b = Encoding.UTF8.GetCharCount(text[..Math.Clamp(cursor - start, 0, text.Length)]);
        return (Encoding.UTF8.GetString(text), new TextInputRange(a, b));
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct InputMethodClass
    {
        public delegate* unmanaged[Cdecl]<IntPtr, byte**, IntPtr*, uint*, void> GetPreeditString;
        public IntPtr FilterKeyEvent;
        public delegate* unmanaged[Cdecl]<IntPtr, void> FocusIn;
        public delegate* unmanaged[Cdecl]<IntPtr, void> FocusOut;
        public delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, void> SetCursorArea;
        public delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, uint, uint, void> SetSurrounding;
        public delegate* unmanaged[Cdecl]<IntPtr, void> Reset;
    }

    internal static void Initialize(InputMethodClass* table)
    {
        table->GetPreeditString = &GetPreedit;
        table->FocusIn = &FocusIn;
        table->FocusOut = &FocusOut;
        table->SetCursorArea = &SetCursorArea;
        table->SetSurrounding = &SetSurrounding;
        table->Reset = &Reset;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void GetPreedit(IntPtr context, byte** text, IntPtr* underlines, uint* cursor)
    {
        var client = WpeDisplay.FindInputMethod(context);
        if (underlines != null) *underlines = IntPtr.Zero;
        if (cursor != null) *cursor = client?._preeditCursor ?? 0;
        if (text != null)
        {
            fixed (byte* value = Encoding.UTF8.GetBytes((client?._preedit ?? string.Empty) + "\0"))
                *text = g_strdup(value);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void FocusIn(IntPtr context)
    {
        try
        {
            if (WpeDisplay.FindInputMethod(context) is not { } client) return;
            client.Focus(context);
        }
        catch (Exception ex) { WpeView.LogFailure(ex.Message); }
    }

    bool UpdateOptions(IntPtr context)
    {
        uint hints = wpe_input_method_context_get_input_hints(context);
        Options = MapOptions(wpe_input_method_context_get_input_purpose(context), hints);
        return Options.IsPassword || (hints & (1u << 11)) != 0; // WPE_INPUT_HINT_PRIVATE
    }

    void Focus(IntPtr context)
    {
        if (_context != IntPtr.Zero && _context != context) Blur();
        if (_context == IntPtr.Zero) _context = g_object_ref(context);
        if (UpdateOptions(context)) (_surrounding, _selection) = (string.Empty, default);
        input.SetClient(this);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void FocusOut(IntPtr context)
    {
        try { WpeDisplay.FindInputMethod(context)?.Blur(); }
        catch (Exception ex) { WpeView.LogFailure(ex.Message); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void SetCursorArea(IntPtr context, int x, int y, int width, int height)
    {
        try
        {
            if (WpeDisplay.FindInputMethod(context) is not { } client) return;
            client._caret = new(x, y, Math.Max(width, 1), Math.Max(height, 1));
            client.NotifyCaretChanged();
        }
        catch (Exception ex) { WpeView.LogFailure(ex.Message); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void SetSurrounding(IntPtr context, byte* text, uint length, uint cursor, uint anchor)
    {
        try
        {
            if (WpeDisplay.FindInputMethod(context) is not { } client) return;
            if (client.UpdateOptions(context) || text == null || length > int.MaxValue)
                (client._surrounding, client._selection) = (string.Empty, default);
            else
                (client._surrounding, client._selection) = DecodeSurrounding(new(text, (int)length), (int)cursor, (int)anchor);
            client.NotifyCaretChanged();
        }
        catch (Exception ex) { WpeView.LogFailure(ex.Message); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Reset(IntPtr context)
    {
        try { WpeDisplay.FindInputMethod(context)?.ResetPreedit(); }
        catch (Exception ex) { WpeView.LogFailure(ex.Message); }
    }

    void ResetPreedit()
    {
        _preedit = string.Empty;
        _preeditCursor = 0;
        if (input.Client == this) input.ResetComposition();
    }
}
