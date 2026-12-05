using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS.Interop;

/// <summary>
/// 供 OpenHarmony NDK <c>ArkUI_AccessibilityProvider</c> 读取的 blittable 无障碍节点结构体（物理像素坐标）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct OhosAccessibilityNativeNodeInfo
{
    public const uint FlagEnabled = 1u << 0;
    public const uint FlagFocusable = 1u << 1;
    public const uint FlagFocused = 1u << 2;
    public const uint FlagAccessibilityFocused = 1u << 3;
    public const uint FlagCheckable = 1u << 4;
    public const uint FlagChecked = 1u << 5;
    public const uint FlagSelected = 1u << 6;
    public const uint FlagPassword = 1u << 7;
    public const uint FlagClickable = 1u << 8;
    public const uint FlagScrollable = 1u << 9;
    public const uint FlagEditable = 1u << 10;
    public const uint FlagHeading = 1u << 11;

    public long ElementId;
    public long ParentElementId;
    public int LeftPx;
    public int TopPx;
    public int RightPx;
    public int BottomPx;
    public int ChildCount;
    public uint Flags;
}

/// <summary>
/// NativeAOT C ABI 导出函数：为鸿蒙 NAPI 壳层提供真实的无障碍节点树查询接口以及跨应用拖放入站/结束回调。
/// </summary>
public static unsafe class OhosAccessibilityAndDragExports
{
    // ---------- 真实 ArkUI 无障碍查询导出 ----------

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_a11y_get_node_info", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte GetNodeInfo(long elementId, OhosAccessibilityNativeNodeInfo* outInfo)
    {
        if (outInfo == null) return 0;
        var window = OhosNativeHost.CurrentPlatform?.CurrentWindow;
        if (window is null) return 0;

        var a11y = window.OhosAccessibility;
        var info = a11y.FindNodeByElementId(elementId);
        if (info is null) return 0;

        double scale = OhosInputMapping.NormalizeScale(window.RenderScale);
        int leftPx;
        int topPx;
        int rightPx;
        int bottomPx;
        if (elementId == OhosAccessibilityBridge.RootElementId && info.BoundsDip.Width <= 0 && info.BoundsDip.Height <= 0)
        {
            leftPx = 0;
            topPx = 0;
            rightPx = (int)Math.Round(window.ClientSize.Width * scale);
            bottomPx = (int)Math.Round(window.ClientSize.Height * scale);
        }
        else
        {
            leftPx = (int)Math.Round(info.BoundsDip.X * scale);
            topPx = (int)Math.Round(info.BoundsDip.Y * scale);
            rightPx = (int)Math.Round(info.BoundsDip.Right * scale);
            bottomPx = (int)Math.Round(info.BoundsDip.Bottom * scale);
        }

        uint flags = 0;
        if (info.IsEnabled) flags |= OhosAccessibilityNativeNodeInfo.FlagEnabled;
        if (info.IsFocusable) flags |= OhosAccessibilityNativeNodeInfo.FlagFocusable;
        if (a11y.IsInputFocused(elementId)) flags |= OhosAccessibilityNativeNodeInfo.FlagFocused;
        if (a11y.AccessibilityFocusedElementId == elementId && elementId >= 0) flags |= OhosAccessibilityNativeNodeInfo.FlagAccessibilityFocused;
        if (info.IsCheckable) flags |= OhosAccessibilityNativeNodeInfo.FlagCheckable;
        if (info.IsChecked) flags |= OhosAccessibilityNativeNodeInfo.FlagChecked;
        if (info.IsSelected) flags |= OhosAccessibilityNativeNodeInfo.FlagSelected;
        if (info.IsPassword) flags |= OhosAccessibilityNativeNodeInfo.FlagPassword;
        if (info.IsClickable) flags |= OhosAccessibilityNativeNodeInfo.FlagClickable;
        if (info.IsScrollable) flags |= OhosAccessibilityNativeNodeInfo.FlagScrollable;
        if (info.IsEditable) flags |= OhosAccessibilityNativeNodeInfo.FlagEditable;
        if (info.IsHeading) flags |= OhosAccessibilityNativeNodeInfo.FlagHeading;

        *outInfo = new OhosAccessibilityNativeNodeInfo
        {
            ElementId = info.ElementId,
            ParentElementId = info.ParentElementId,
            LeftPx = leftPx,
            TopPx = topPx,
            RightPx = rightPx,
            BottomPx = bottomPx,
            ChildCount = info.ChildElementIds.Count,
            Flags = flags,
        };
        return 1;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_a11y_get_children", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int GetChildren(long elementId, long* outChildIds, int capacity)
    {
        if (outChildIds == null || capacity <= 0) return 0;
        var window = OhosNativeHost.CurrentPlatform?.CurrentWindow;
        var info = window?.OhosAccessibility.FindNodeByElementId(elementId);
        if (info is null) return 0;

        int count = Math.Min(info.ChildElementIds.Count, capacity);
        for (int i = 0; i < count; i++)
            outChildIds[i] = info.ChildElementIds[i];
        return count;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_a11y_get_text", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int GetText(long elementId, int fieldKind, byte* outUtf8, int capacity)
    {
        var window = OhosNativeHost.CurrentPlatform?.CurrentWindow;
        var info = window?.OhosAccessibility.FindNodeByElementId(elementId);
        if (info is null) return -1;

        string? value = fieldKind switch
        {
            0 => info.ComponentType,
            1 => info.Name,
            2 => info.Value,
            3 => info.Description,
            _ => null,
        };
        if (fieldKind is < 0 or > 3) return -1;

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
            // 避免截断 UTF-8 多字节字符（如 CJK）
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

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_a11y_find_by_text", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int FindByText(long rootElementId, IntPtr utf8Ptr, int byteLength, long* outElementIds, int capacity)
    {
        if (utf8Ptr == IntPtr.Zero || byteLength <= 0 || outElementIds == null || capacity <= 0)
            return 0;

        var a11y = OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosAccessibility;
        if (a11y is null) return 0;

        string text = Marshal.PtrToStringUTF8(utf8Ptr, byteLength);
        var matches = a11y.FindNodesByText(rootElementId, text);
        int count = Math.Min(matches.Count, capacity);
        for (int i = 0; i < count; i++)
            outElementIds[i] = matches[i].ElementId;
        return count;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_a11y_find_focused", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static long FindFocused(byte accessibilityFocus)
    {
        var node = OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosAccessibility.FindFocusedNode(accessibilityFocus != 0);
        return node?.ElementId ?? -1L;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_a11y_find_next_focus", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static long FindNextFocus(long elementId, int direction)
    {
        var node = OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosAccessibility.FindNextFocusNode(elementId, direction);
        return node?.ElementId ?? -1L;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_a11y_clear_focus", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void ClearFocus() =>
        OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosAccessibility.ClearAccessibilityFocus();

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_a11y_set_focus", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void SetFocus(long elementId) =>
        OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosAccessibility.SetAccessibilityFocus(elementId);

    // ---------- 跨应用拖放导出 ----------

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_drag_enter", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int DragEnter(
        float physicalX,
        float physicalY,
        IntPtr textUtf8,
        int textLen,
        IntPtr htmlUtf8,
        int htmlLen,
        IntPtr filesUtf8Newline,
        int filesLen,
        int allowedEffects,
        int modifiers)
    {
        var drag = OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosDragSource;
        if (drag is null) return (int)DragDropEffects.None;

        var effect = drag.NotifyDragEnter(
            physicalX,
            physicalY,
            DecodeUtf8(textUtf8, textLen),
            DecodeUtf8(htmlUtf8, htmlLen),
            DecodeFilePaths(filesUtf8Newline, filesLen),
            (DragDropEffects)allowedEffects,
            (OhosKeyModifierFlags)modifiers);
        return (int)effect;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_drag_over", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int DragOver(float physicalX, float physicalY, int allowedEffects, int modifiers)
    {
        var drag = OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosDragSource;
        if (drag is null) return (int)DragDropEffects.None;

        var effect = drag.NotifyDragOver(
            physicalX,
            physicalY,
            (DragDropEffects)allowedEffects,
            (OhosKeyModifierFlags)modifiers);
        return (int)effect;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_drag_leave", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void DragLeave() =>
        OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosDragSource.NotifyDragLeave();

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_drag_drop", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int DragDrop(
        float physicalX,
        float physicalY,
        IntPtr textUtf8,
        int textLen,
        IntPtr htmlUtf8,
        int htmlLen,
        IntPtr filesUtf8Newline,
        int filesLen,
        int allowedEffects,
        int modifiers)
    {
        var drag = OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosDragSource;
        if (drag is null) return (int)DragDropEffects.None;

        var effect = drag.NotifyDrop(
            physicalX,
            physicalY,
            DecodeUtf8(textUtf8, textLen),
            DecodeUtf8(htmlUtf8, htmlLen),
            DecodeFilePaths(filesUtf8Newline, filesLen),
            (DragDropEffects)allowedEffects,
            (OhosKeyModifierFlags)modifiers);
        return (int)effect;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_drag_ended", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void DragEnded(byte accepted) =>
        OhosNativeHost.CurrentPlatform?.CurrentWindow?.OhosDragSource.NotifyDragEnded(accepted != 0);

    static string? DecodeUtf8(IntPtr ptr, int byteLength) =>
        ptr != IntPtr.Zero && byteLength > 0 ? Marshal.PtrToStringUTF8(ptr, byteLength) : null;

    static IReadOnlyList<string>? DecodeFilePaths(IntPtr ptr, int byteLength)
    {
        string? raw = DecodeUtf8(ptr, byteLength);
        if (string.IsNullOrEmpty(raw)) return null;

        string[] lines = raw!.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var paths = new List<string>(lines.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length > 0)
                paths.Add(trimmed);
        }
        return paths.Count > 0 ? paths : null;
    }
}
