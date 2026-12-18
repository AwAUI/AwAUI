using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using AwAUI.Platform;
using static AwAUI.WebView.Linux.Interop.WebKitGtkNative;
using static AwAUI.WebView.Linux.Interop.WpeNative;

namespace AwAUI.WebView.Linux;

internal sealed partial class WpeView
{
    readonly record struct KeyStroke(uint Key, uint Symbol, uint Time, bool Down, KeyModifiers Modifiers);
    List<KeyStroke>? _pendingPaste;
    ulong _clipboardSignal;
    bool _importingText;

    internal static bool IsPaste(uint symbol, KeyModifiers modifiers) =>
        (symbol is 'v' or 'V' && (modifiers & ~KeyModifiers.Shift) == KeyModifiers.Control)
        || (symbol == 0xff63 && modifiers == KeyModifiers.Shift); // Shift+Insert

    unsafe void ConnectClipboard()
    {
        fixed (byte* signal = "notify::change-count"u8)
            _clipboardSignal = g_signal_connect_data(WpeDisplay.Clipboard, signal,
                (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&ClipboardChanged,
                GCHandle.ToIntPtr(_self), IntPtr.Zero, 0);
    }

    unsafe void DisconnectClipboard()
    {
        _pendingPaste = null;
        if (_clipboardSignal == 0) return;
        g_signal_handler_disconnect(WpeDisplay.Clipboard, _clipboardSignal);
        _clipboardSignal = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static unsafe void ClipboardChanged(IntPtr clipboard, IntPtr property, IntPtr data)
    {
        try
        {
            if (GCHandle.FromIntPtr(data).Target is not WpeView view || view._importingText || !view._focused
                || view._window.Clipboard is not { } system) return;
            IntPtr content = wpe_clipboard_get_content(clipboard);
            if (content == IntPtr.Zero) return;
            byte* text = wpe_clipboard_content_get_text(content);
            if (text != null) _ = system.SetTextAsync(ReadUtf8(text));
        }
        catch (Exception ex) { LogFailure(ex.Message); }
    }

    // 只在用户发出粘贴快捷键后读取系统剪贴板。保留按键顺序，焦点变化时丢弃旧请求。
    async Task PasteAsync(Clipboard clipboard, List<KeyStroke> pending)
    {
        string? text = null;
        try { text = await clipboard.GetTextAsync().ConfigureAwait(false); }
        catch (Exception ex) { LogFailure(ex.Message); }

        void Apply()
        {
            if (_disposed || !_focused || _pendingPaste != pending) return;
            _pendingPaste = null;
            try { ImportText(text); }
            catch (Exception ex) { LogFailure(ex.Message); }
            foreach (var key in pending)
            {
                if (_disposed || !_focused) return;
                SendKey(key.Key, key.Symbol, key.Time, key.Down, key.Modifiers);
            }
        }

        var dispatcher = _window.HostPlatform.Dispatcher;
        if (dispatcher.CheckAccess()) Apply();
        else dispatcher.Post(Apply);
    }

    unsafe void ImportText(string? text)
    {
        IntPtr content = IntPtr.Zero;
        _importingText = true;
        try
        {
            if (text is not null)
            {
                content = wpe_clipboard_content_new();
                fixed (byte* utf8 = Encoding.UTF8.GetBytes(text + "\0"))
                    wpe_clipboard_content_set_text(content, utf8);
            }
            wpe_clipboard_set_content(WpeDisplay.Clipboard, content);
        }
        finally
        {
            if (content != IntPtr.Zero) wpe_clipboard_content_unref(content);
            _importingText = false;
        }
    }
}
