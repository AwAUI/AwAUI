using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace AwAUI.HarmonyOS.Interop;

/// <summary>
/// NativeAOT C ABI 导出函数：为鸿蒙 NAPI / <c>OH_TextEditorProxy</c> 提供光标上下文查询、
/// 光标移动、选区设置、扩展编辑动作以及 LTPO 动态刷新率范围设置接口。
/// </summary>
public static unsafe class OhosInputMethodExports
{
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_get_left_text", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int ImeGetLeftText(int maxChars, byte* outUtf8, int capacity)
    {
        try
        {
            var ime = OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosTextInput;
            if (ime is null || !ime.IsActive) return -1;
            string text = ime.GetLeftTextOfCursor(maxChars);
            return WriteUtf8Truncated(text, outUtf8, capacity);
        }
        catch
        {
            return -1;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_get_right_text", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int ImeGetRightText(int maxChars, byte* outUtf8, int capacity)
    {
        try
        {
            var ime = OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosTextInput;
            if (ime is null || !ime.IsActive) return -1;
            string text = ime.GetRightTextOfCursor(maxChars);
            return WriteUtf8Truncated(text, outUtf8, capacity);
        }
        catch
        {
            return -1;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_get_cursor_index", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int ImeGetCursorIndex()
    {
        try
        {
            return OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosTextInput.GetTextIndexAtCursor() ?? -1;
        }
        catch
        {
            return -1;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_move_cursor", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeMoveCursor(int direction)
    {
        try
        {
            return (OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosTextInput.MoveCursor(direction) ?? false) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_set_selection", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeSetSelection(int start, int end)
    {
        try
        {
            return (OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosTextInput.HandleSetSelection(start, end) ?? false) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_extend_action", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeExtendAction(int action)
    {
        try
        {
            return (OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosTextInput.HandleExtendAction(action) ?? false) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_frame_rate_range", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void FrameRateRange(int minHz, int maxHz, int expectedHz) =>
        OhosNativeHost.CurrentPlatform?.CurrentWindow?.SetExpectedFrameRateRange(
            new OhosFrameRateRange(minHz, maxHz, expectedHz));

    static int WriteUtf8Truncated(string value, byte* outUtf8, int capacity)
    {
        if (string.IsNullOrEmpty(value))
        {
            if (outUtf8 != null && capacity > 0)
                outUtf8[0] = 0;
            return 0;
        }

        if (outUtf8 == null || capacity <= 0)
            return 0;

        byte[] encoded = Encoding.UTF8.GetBytes(value);
        int toCopy = Math.Min(encoded.Length, capacity);
        if (toCopy < encoded.Length)
        {
            // 避免截断 UTF-8 多字节字符（如 CJK / Emoji），向前回退到完整字符边界
            while (toCopy > 0 && (encoded[toCopy] & 0xC0) == 0x80)
                toCopy--;
        }

        if (toCopy > 0)
        {
            fixed (byte* src = encoded)
                Buffer.MemoryCopy(src, outUtf8, capacity, toCopy);
        }

        if (toCopy < capacity)
            outUtf8[toCopy] = 0;

        return toCopy;
    }
}
