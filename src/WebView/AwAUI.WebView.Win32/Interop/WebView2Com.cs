using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.WebView.Win32.Interop;

/// <summary>
/// WebView2 公开 COM ABI 常量与 vtable 槽位索引（严格对齐 Microsoft <c>WebView2.h</c> 不可变二进制契约）。
/// 单独公开槽位常量便于跨平台单元测试校验 ABI 布局。
/// </summary>
public static class WebView2VtableSlots
{
    // IUnknown
    public const int IUnknown_QueryInterface = 0;
    public const int IUnknown_AddRef = 1;
    public const int IUnknown_Release = 2;

    // ICoreWebView2Environment (IID: B96D755E-0319-4E92-A296-23436F46A1FC)
    public const int Env_CreateCoreWebView2Controller = 3;
    public const int Env_CreateWebResourceResponse = 4;

    // ICoreWebView2Environment3 (IID: 80A22AE3-BE7C-4CE2-AFE1-5A50056CDEEB)
    public const int Env3_CreateCoreWebView2CompositionController = 9;
    public const int Env3_CreateCoreWebView2PointerInfo = 10;

    // ICoreWebView2Environment10 (IID: EE0EB9DF-6F12-46CE-B53F-3F47B9C928E0)
    public const int Env10_CreateCoreWebView2ControllerOptions = 20;
    public const int Env10_CreateCoreWebView2ControllerWithOptions = 21;
    public const int Env10_CreateCoreWebView2CompositionControllerWithOptions = 22;

    // ICoreWebView2ControllerOptions (IID: 12AAE616-8CCB-44EC-BCB3-EB1831881635)
    public const int ControllerOptions_put_IsInPrivateModeEnabled = 6;

    // ICoreWebView2ControllerOptions3 (IID: B32B191A-8998-57CA-B7CB-E04617E4CE4A)
    public const int ControllerOptions3_get_DefaultBackgroundColor = 9;
    public const int ControllerOptions3_put_DefaultBackgroundColor = 10;

    // ICoreWebView2Controller (IID: 4D00C0D1-9434-4EB6-8078-8697A560334F)
    public const int Controller_put_IsVisible = 4;
    public const int Controller_put_Bounds = 6;
    public const int Controller_put_ZoomFactor = 8;
    public const int Controller_MoveFocus = 12;
    public const int Controller_add_MoveFocusRequested = 13;
    public const int Controller_remove_MoveFocusRequested = 14;
    public const int Controller_add_GotFocus = 15;
    public const int Controller_remove_GotFocus = 16;
    public const int Controller_add_LostFocus = 17;
    public const int Controller_remove_LostFocus = 18;
    public const int Controller_add_AcceleratorKeyPressed = 19;
    public const int Controller_remove_AcceleratorKeyPressed = 20;
    public const int Controller_NotifyParentWindowPositionChanged = 23;
    public const int Controller_Close = 24;
    public const int Controller_get_CoreWebView2 = 25;

    // ICoreWebView2Controller2 (IID: C979903E-D4CA-4228-92EB-47EE3FA96EAB)
    public const int Controller2_put_DefaultBackgroundColor = 27;

    // ICoreWebView2Controller3 (IID: F9614724-5D2B-41DC-AEF7-73D62B51543B)
    public const int Controller3_get_RasterizationScale = 28;
    public const int Controller3_put_RasterizationScale = 29;
    public const int Controller3_get_ShouldDetectMonitorScaleChanges = 30;
    public const int Controller3_put_ShouldDetectMonitorScaleChanges = 31;
    public const int Controller3_get_BoundsMode = 34;
    public const int Controller3_put_BoundsMode = 35;

    // ICoreWebView2CompositionController (直接继承 IUnknown; IID: 3DF9B733-B9AE-4A15-86B4-EB9EE9826469)
    public const int CompositionController_get_RootVisualTarget = 3;
    public const int CompositionController_put_RootVisualTarget = 4;
    public const int CompositionController_SendMouseInput = 5;
    public const int CompositionController_SendPointerInput = 6;
    public const int CompositionController_get_Cursor = 7;
    public const int CompositionController_get_SystemCursorId = 8;
    public const int CompositionController_add_CursorChanged = 9;
    public const int CompositionController_remove_CursorChanged = 10;

    // ICoreWebView2CompositionController2 (IID: 0B6A3D24-49CB-4806-BA20-B5E0734A7B26)
    public const int CompositionController2_get_AutomationProvider = 11;

    // ICoreWebView2CompositionController3 (IID: 9570570E-4D76-4361-9EE1-F04D0DBDFB1E)
    public const int CompositionController3_DragEnter = 12;
    public const int CompositionController3_DragLeave = 13;
    public const int CompositionController3_DragOver = 14;
    public const int CompositionController3_Drop = 15;

    // ICoreWebView2PointerInfo (IID: E6995887-D10D-4F5D-9359-4CE46E4F96B9)
    public const int PointerInfo_put_PointerKind = 4;
    public const int PointerInfo_put_PointerId = 6;
    public const int PointerInfo_put_FrameId = 8;
    public const int PointerInfo_put_PointerFlags = 10;
    public const int PointerInfo_put_PointerDeviceRect = 12;
    public const int PointerInfo_put_DisplayRect = 14;
    public const int PointerInfo_put_PixelLocation = 16;
    public const int PointerInfo_put_HimetricLocation = 18;
    public const int PointerInfo_put_PixelLocationRaw = 20;
    public const int PointerInfo_put_HimetricLocationRaw = 22;
    public const int PointerInfo_put_Time = 24;
    public const int PointerInfo_put_HistoryCount = 26;
    public const int PointerInfo_put_InputData = 28;
    public const int PointerInfo_put_KeyStates = 30;
    public const int PointerInfo_put_PerformanceCount = 32;
    public const int PointerInfo_put_ButtonChangeKind = 34;
    public const int PointerInfo_put_PenFlags = 36;
    public const int PointerInfo_put_PenMask = 38;
    public const int PointerInfo_put_PenPressure = 40;
    public const int PointerInfo_put_PenRotation = 42;
    public const int PointerInfo_put_PenTiltX = 44;
    public const int PointerInfo_put_PenTiltY = 46;
    public const int PointerInfo_put_TouchFlags = 48;
    public const int PointerInfo_put_TouchMask = 50;
    public const int PointerInfo_put_TouchContact = 52;
    public const int PointerInfo_put_TouchContactRaw = 54;
    public const int PointerInfo_put_TouchOrientation = 56;
    public const int PointerInfo_put_TouchPressure = 58;

    // COREWEBVIEW2_BOUNDS_MODE / COREWEBVIEW2_MOVE_FOCUS_REASON / COREWEBVIEW2_POINTER_EVENT_KIND
    public const int BoundsMode_UseRawPixels = 0;
    public const int BoundsMode_UseRasterizationScale = 1;
    public const int MoveFocusReason_Programmatic = 0;
    public const int MoveFocusReason_Next = 1;
    public const int MoveFocusReason_Previous = 2;
    public const uint PointerEventKind_Update = 581;
    public const uint PointerEventKind_Down = 582;
    public const uint PointerEventKind_Up = 583;
    public const uint PointerEventKind_Enter = 585;
    public const uint PointerEventKind_Leave = 586;
    public const uint PointerEventKind_Activate = 587;

    // ICoreWebView2 (IID: 76ECEACB-0462-4D94-AC83-423A6793775E)
    public const int WebView_get_Settings = 3;
    public const int WebView_get_Source = 4;
    public const int WebView_Navigate = 5;
    public const int WebView_NavigateToString = 6;
    public const int WebView_add_NavigationStarting = 7;
    public const int WebView_add_NavigationCompleted = 15;
    public const int WebView_add_ProcessFailed = 25;
    public const int WebView_AddScriptToExecuteOnDocumentCreated = 27;
    public const int WebView_ExecuteScript = 29;
    public const int WebView_CapturePreview = 30;
    public const int WebView_Reload = 31;
    public const int WebView_PostWebMessageAsString = 33;
    public const int WebView_add_WebMessageReceived = 34;
    public const int WebView_get_CanGoBack = 38;
    public const int WebView_get_CanGoForward = 39;
    public const int WebView_GoBack = 40;
    public const int WebView_GoForward = 41;
    public const int WebView_Stop = 43;
    public const int WebView_add_NewWindowRequested = 44;
    public const int WebView_add_DocumentTitleChanged = 46;
    public const int WebView_get_DocumentTitle = 48;
    public const int WebView_OpenDevToolsWindow = 51;
    public const int WebView_add_WebResourceRequested = 55;
    public const int WebView_AddWebResourceRequestedFilter = 57;

    // ICoreWebView2Settings (IID: E562E4F0-D7FA-43AC-8D71-C05150499F00; 21 slots: 0..20)
    public const int Settings_put_IsScriptEnabled = 4;
    public const int Settings_put_IsWebMessageEnabled = 6;
    public const int Settings_put_AreDevToolsEnabled = 12;

    // ICoreWebView2Settings2 : ICoreWebView2Settings (IID: EE9A0F68-F46C-4E32-AC23-EF8CAC224D2A)
    public const int Settings2_get_UserAgent = 21;
    public const int Settings2_put_UserAgent = 22;

    // EventArgs getters
    public const int NavStartingArgs_get_Uri = 3;
    public const int NavStartingArgs_get_IsUserInitiated = 4;
    public const int NavStartingArgs_get_IsRedirected = 5;
    public const int NavStartingArgs_put_Cancel = 8;

    public const int NavCompletedArgs_get_IsSuccess = 3;
    public const int NavCompletedArgs_get_WebErrorStatus = 4;
    public const int NavCompletedArgs2_get_HttpStatusCode = 6;

    public const int WebMessageArgs_get_Source = 3;
    public const int WebMessageArgs_TryGetWebMessageAsString = 5;

    public const int NewWindowArgs_get_Uri = 3;
    public const int NewWindowArgs_put_Handled = 6;
    public const int NewWindowArgs_get_IsUserInitiated = 8;

    public const int ProcessFailedArgs_get_ProcessFailedKind = 3;
    public const int MoveFocusArgs_get_Reason = 3;
    public const int MoveFocusArgs_put_Handled = 5;

    // ICoreWebView2WebResourceRequestedEventArgs / ICoreWebView2WebResourceRequest / ICoreWebView2Deferral
    public const int WebResourceRequestedArgs_get_Request = 3;
    public const int WebResourceRequestedArgs_put_Response = 5;
    public const int WebResourceRequestedArgs_GetDeferral = 6;
    public const int WebResourceRequestedArgs_get_ResourceContext = 7;
    public const int WebResourceRequest_get_Uri = 3;
    public const int WebResourceRequest_get_Method = 5;
    public const int WebResourceRequest_get_Content = 7;
    public const int WebResourceRequest_get_Headers = 9;
    public const int HttpRequestHeaders_GetIterator = 8;
    public const int HttpHeadersIterator_GetCurrentHeader = 3;
    public const int HttpHeadersIterator_get_HasCurrentHeader = 4;
    public const int HttpHeadersIterator_MoveNext = 5;
    public const int Deferral_Complete = 3;

    // ISequentialStream / IStream (objidl.h)
    public const int IStream_Read = 3;
    public const int IStream_Write = 4;
    public const int IStream_Seek = 5;
    public const int IStream_SetSize = 6;
    public const int IStream_CopyTo = 7;
    public const int IStream_Commit = 8;
    public const int IStream_Revert = 9;
    public const int IStream_LockRegion = 10;
    public const int IStream_UnlockRegion = 11;
    public const int IStream_Stat = 12;
    public const int IStream_Clone = 13;

    // COREWEBVIEW2_WEB_RESOURCE_CONTEXT
    public const int WebResourceContext_All = 0;
    public const int WebResourceContext_Document = 1;
}

internal static class WebView2Guids
{
    public static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid ISequentialStream = new("0C733A30-2A1C-11CE-ADE5-00AA0044773D");
    public static readonly Guid IStream = new("0000000C-0000-0000-C000-000000000046");
    public static readonly Guid IAgileObject = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");
    public static readonly Guid ICoreWebView2Controller = new("4D00C0D1-9434-4EB6-8078-8697A560334F");
    public static readonly Guid ICoreWebView2Controller2 = new("C979903E-D4CA-4228-92EB-47EE3FA96EAB");
    public static readonly Guid ICoreWebView2Controller3 = new("F9614724-5D2B-41DC-AEF7-73D62B51543B");
    public static readonly Guid ICoreWebView2ControllerOptions3 = new("B32B191A-8998-57CA-B7CB-E04617E4CE4A");
    public static readonly Guid ICoreWebView2CompositionController = new("3DF9B733-B9AE-4A15-86B4-EB9EE9826469");
    public static readonly Guid ICoreWebView2CompositionController2 = new("0B6A3D24-49CB-4806-BA20-B5E0734A7B26");
    public static readonly Guid ICoreWebView2CompositionController3 = new("9570570E-4D76-4361-9EE1-F04D0DBDFB1E");
    public static readonly Guid ICoreWebView2Environment3 = new("80A22AE3-BE7C-4CE2-AFE1-5A50056CDEEB");
    public static readonly Guid ICoreWebView2Environment10 = new("EE0EB9DF-6F12-46CE-B53F-3F47B9C928E0");
    public static readonly Guid ICoreWebView2Settings2 = new("EE9A0F68-F46C-4E32-AC23-EF8CAC224D2A");
    public static readonly Guid ICoreWebView2PointerInfo = new("E6995887-D10D-4F5D-9359-4CE46E4F96B9");
    public static readonly Guid ICoreWebView2NavigationCompletedEventArgs2 = new("FDF8B738-EE1E-4DB2-A329-8D7D7B74D792");
    public static readonly Guid CreateEnvironmentCompletedHandler = new("4E8A3389-C9D8-4BD2-B6B5-124FEE6CC14D");
    public static readonly Guid CapturePreviewCompletedHandler = new("697E05E9-3D8F-45FA-96F4-8FFE1EDEDAF5");
    public static readonly Guid CreateControllerCompletedHandler = new("6C4819F3-C9B7-4260-8127-C9F5BDE7F68C");
    public static readonly Guid CreateCompositionControllerCompletedHandler = new("02FAB84B-1428-4FB7-AD45-1B2E64736184");
    public static readonly Guid ExecuteScriptCompletedHandler = new("49511172-CC67-4BCA-9923-137112F4C4CC");
    public static readonly Guid NavigationStartingHandler = new("9ADBE429-F36D-432B-9DDC-F8881FBD76E3");
    public static readonly Guid NavigationCompletedHandler = new("D33A35BF-1C49-4F98-93AB-006E0533FE1C");
    public static readonly Guid WebMessageReceivedHandler = new("57213F19-00E6-49FA-8E07-898EA01ECBD2");
    public static readonly Guid DocumentTitleChangedHandler = new("F5F2B923-953E-4042-9F95-F3A118E1AFD4");
    public static readonly Guid ProcessFailedHandler = new("79E0AEA4-990B-42D9-AA1D-0FCC2E5BC7F1");
    public static readonly Guid NewWindowRequestedHandler = new("D4C185FE-C81C-4989-97AF-2D3FA7AB5651");
    public static readonly Guid MoveFocusRequestedHandler = new("69035451-6DC7-4CB8-9BCE-B2BD70AD289F");
    public static readonly Guid FocusChangedHandler = new("05EA24BD-6452-4926-9014-4B82B498135D");
    public static readonly Guid CursorChangedHandler = new("9DA43CCC-26E1-4DAD-B56C-D8961C94C571");
    public static readonly Guid AcceleratorKeyPressedHandler = new("B29C7E28-FA79-41A8-8E44-65811C76DCB2");
    public static readonly Guid WebResourceRequestedHandler = new("AB00B74C-15F1-4646-80E8-E76341D25D71");
    public static readonly Guid ICoreWebView2EnvironmentOptions = new("2FDE08A8-1E9A-4766-8C05-95A9CEB9D1C5");
    public static readonly Guid ICoreWebView2EnvironmentOptions4 = new("AC52D13F-0D38-475A-9DCA-876580D6793E");
    public static readonly Guid ICoreWebView2CustomSchemeRegistration = new("D60AC92C-37A6-4B26-A39E-95CFE59047BB");
}

[StructLayout(LayoutKind.Sequential)]
internal struct RECT { public int Left, Top, Right, Bottom; }

[StructLayout(LayoutKind.Sequential)]
internal struct POINT { public int X, Y; }

[StructLayout(LayoutKind.Sequential)]
internal struct COREWEBVIEW2_COLOR { public byte A, R, G, B; }

[StructLayout(LayoutKind.Sequential)]
internal struct EventRegistrationToken { public long Value; }

[StructLayout(LayoutKind.Sequential)]
internal struct STATSTG
{
    public IntPtr pwcsName;
    public uint type;
    public ulong cbSize;
    public ulong mtime;
    public ulong ctime;
    public ulong atime;
    public uint grfMode;
    public uint grfLocksSupported;
    public Guid clsid;
    public uint grfStateBits;
    public uint reserved;
}

/// <summary>纯 blittable Win32/COM 基础辅助（无运行时 COM 封送，支持 netstandard2.0 与 NativeAOT）。</summary>
internal static unsafe class WebView2Com
{
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_ABORT = unchecked((int)0x80004004);
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int STG_E_INVALIDFUNCTION = unchecked((int)0x80030001);
    public const int STG_E_INVALIDPOINTER = unchecked((int)0x80030003);
    public const int STG_E_READFAULT = unchecked((int)0x8003001E);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr LoadLibraryW(char* lpLibFileName);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr GetProcAddress(IntPtr hModule, byte* lpProcName);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CreateStreamOnHGlobal(IntPtr hGlobal, int fDeleteOnRelease, out IntPtr ppStm);

    /// <summary>Creates an IStream holding a copy of the given bytes (shlwapi; used for WebView2 resource responses).</summary>
    [DllImport("shlwapi.dll", ExactSpelling = true)]
    public static extern IntPtr SHCreateMemStream(byte* pInit, uint cbInit);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern int PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int GetHGlobalFromStream(IntPtr pStm, out IntPtr hGlobal);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    public static extern UIntPtr GlobalSize(IntPtr hMem);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    public static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    public static extern int GlobalUnlock(IntPtr hMem);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern IntPtr CreateWindowExW(uint exStyle, char* cls, char* name, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern int DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern int GetClientRect(IntPtr hwnd, RECT* rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern IntPtr CallWindowProcW(IntPtr prevWndFunc, IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", ExactSpelling = true)]
    public static extern int SetWindowLongW(IntPtr hwnd, int index, int value);

    public static IntPtr SetWndProc(IntPtr hwnd, IntPtr newProc) =>
        IntPtr.Size == 8
            ? SetWindowLongPtrW(hwnd, -4, newProc)
            : new IntPtr(SetWindowLongW(hwnd, -4, newProc.ToInt32()));

    [DllImport("kernel32.dll", ExactSpelling = true)]
    public static extern IntPtr GetModuleHandleW(char* moduleName);

    public static IntPtr GetVtableSlot(IntPtr comPtr, int slotIndex)
    {
        IntPtr vtbl = *(IntPtr*)comPtr;
        return ((IntPtr*)vtbl)[slotIndex];
    }

    public static void AddRef(IntPtr comPtr)
    {
        if (comPtr == IntPtr.Zero) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtableSlot(comPtr, WebView2VtableSlots.IUnknown_AddRef);
        fn(comPtr);
    }

    public static int QueryInterface(IntPtr comPtr, in Guid iid, out IntPtr result)
    {
        if (comPtr == IntPtr.Zero) { result = IntPtr.Zero; return E_NOINTERFACE; }
        Guid g = iid;
        IntPtr r = IntPtr.Zero;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)GetVtableSlot(comPtr, WebView2VtableSlots.IUnknown_QueryInterface);
        int hr = fn(comPtr, &g, &r);
        result = r;
        return hr;
    }

    public static uint Release(IntPtr comPtr)
    {
        if (comPtr == IntPtr.Zero) return 0;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtableSlot(comPtr, WebView2VtableSlots.IUnknown_Release);
        return fn(comPtr);
    }

    public static string TakeCoTaskMemString(IntPtr pwstr)
    {
        if (pwstr == IntPtr.Zero) return string.Empty;
        try
        {
            return Marshal.PtrToStringUni(pwstr) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pwstr);
        }
    }

    /// <summary>复制 CreateStreamOnHGlobal 创建的 IStream 实际已写入字节内容。</summary>
    public static byte[]? ReadHGlobalStreamBytes(IntPtr stream)
    {
        if (stream == IntPtr.Zero) return null;
        if (GetHGlobalFromStream(stream, out IntPtr hglobal) < 0 || hglobal == IntPtr.Zero) return null;
        ulong capacity = GlobalSize(hglobal).ToUInt64();
        if (capacity == 0 || capacity > int.MaxValue) return null;

        // IStream::Seek (vtable slot 5) with STREAM_SEEK_END (2) returns exact written byte length,
        // avoiding trailing heap-aligned padding bytes from GlobalSize().
        ulong length = capacity;
        var seek = (delegate* unmanaged[Stdcall]<IntPtr, long, uint, ulong*, int>)GetVtableSlot(stream, 5);
        ulong endPos = 0;
        if (seek(stream, 0L, 2u, &endPos) >= 0 && endPos <= capacity)
            length = endPos;
        if (length == 0 || length > int.MaxValue) return null;

        IntPtr data = GlobalLock(hglobal);
        if (data == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[(int)length];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            GlobalUnlock(hglobal);
        }
    }
}

/// <summary>
/// 通用单方法手写 COM 回调对象（覆盖所有 <c>ICoreWebView2*CompletedHandler</c> 与 <c>ICoreWebView2*EventHandler</c>）：
/// 内存布局为 <c>{ IntPtr Vtbl, IntPtr GCHandle }</c>，兼容 netstandard2.0 与 NativeAOT。
/// </summary>
internal sealed unsafe class WebView2ComCallback : IDisposable
{
#if NET8_0_OR_GREATER
    static readonly IntPtr s_vtblPtrPtr = AllocVtable(
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OnQueryInterface,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnAddRef,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnRelease,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)&OnInvokePtrPtr);

    static readonly IntPtr s_vtblHrPtr = AllocVtable(
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OnQueryInterface,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnAddRef,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnRelease,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr, int>)&OnInvokeHrPtr);

    static readonly IntPtr s_vtblHr = AllocVtable(
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OnQueryInterface,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnAddRef,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnRelease,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int>)&OnInvokeHr);
#else
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int QueryInterfaceDelegate(IntPtr self, Guid* iid, IntPtr* ppv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate uint AddRefDelegate(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate uint ReleaseDelegate(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int InvokePtrPtrDelegate(IntPtr self, IntPtr arg1, IntPtr arg2);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int InvokeHrPtrDelegate(IntPtr self, int hr, IntPtr arg2);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int InvokeHrDelegate(IntPtr self, int hr);

    static readonly QueryInterfaceDelegate s_qi = OnQueryInterface;
    static readonly AddRefDelegate s_addRef = OnAddRef;
    static readonly ReleaseDelegate s_release = OnRelease;
    static readonly InvokePtrPtrDelegate s_invokePtrPtr = OnInvokePtrPtr;
    static readonly InvokeHrPtrDelegate s_invokeHrPtr = OnInvokeHrPtr;
    static readonly InvokeHrDelegate s_invokeHr = OnInvokeHr;

    static readonly IntPtr s_vtblPtrPtr = AllocVtable(
        Marshal.GetFunctionPointerForDelegate(s_qi),
        Marshal.GetFunctionPointerForDelegate(s_addRef),
        Marshal.GetFunctionPointerForDelegate(s_release),
        Marshal.GetFunctionPointerForDelegate(s_invokePtrPtr));

    static readonly IntPtr s_vtblHrPtr = AllocVtable(
        Marshal.GetFunctionPointerForDelegate(s_qi),
        Marshal.GetFunctionPointerForDelegate(s_addRef),
        Marshal.GetFunctionPointerForDelegate(s_release),
        Marshal.GetFunctionPointerForDelegate(s_invokeHrPtr));

    static readonly IntPtr s_vtblHr = AllocVtable(
        Marshal.GetFunctionPointerForDelegate(s_qi),
        Marshal.GetFunctionPointerForDelegate(s_addRef),
        Marshal.GetFunctionPointerForDelegate(s_release),
        Marshal.GetFunctionPointerForDelegate(s_invokeHr));
#endif

    readonly Guid _iid;
    readonly Action<IntPtr, IntPtr>? _ptrPtrAction;
    readonly Action<int, IntPtr>? _hrPtrAction;
    readonly Action<int>? _hrAction;
    GCHandle _selfHandle;
    IntPtr _comBlock;
    int _refCount;
    int _managedRefReleased;

    WebView2ComCallback(Guid iid, Action<IntPtr, IntPtr>? ptrPtrAction, Action<int, IntPtr>? hrPtrAction, Action<int>? hrAction)
    {
        _iid = iid;
        _ptrPtrAction = ptrPtrAction;
        _hrPtrAction = hrPtrAction;
        _hrAction = hrAction;
        _refCount = 1;
        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        _comBlock = Marshal.AllocHGlobal(IntPtr.Size * 2);
        IntPtr vtbl = hrAction is not null ? s_vtblHr : (hrPtrAction is not null ? s_vtblHrPtr : s_vtblPtrPtr);
        Marshal.WriteIntPtr(_comBlock, 0, vtbl);
        Marshal.WriteIntPtr(_comBlock, IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));
    }

    public static WebView2ComCallback CreateCompletedHandler(Guid iid, Action<int, IntPtr> onInvoke) =>
        new(iid, null, onInvoke, null);

    public static WebView2ComCallback CreateCompletedHandler(Guid iid, Action<int> onInvoke) =>
        new(iid, null, null, onInvoke);

    public static WebView2ComCallback CreateEventHandler(Guid iid, Action<IntPtr, IntPtr> onInvoke) =>
        new(iid, onInvoke, null, null);

    public IntPtr ComPointer => _comBlock;

    /// <summary>
    /// 释放托管侧持有的初始 COM 引用计数（将生命周期安全交由 COM AddRef/Release 规则决定；
    /// 引用计数归零时自动释放原生块与 GCHandle，避免提前 free 导致的 UAF 或永久泄漏）。
    /// </summary>
    public void ReleaseManagedRef()
    {
        if (System.Threading.Interlocked.Exchange(ref _managedRefReleased, 1) != 0) return;
        if (System.Threading.Interlocked.Decrement(ref _refCount) <= 0)
            FreeNative();
    }

    static IntPtr AllocVtable(IntPtr qi, IntPtr addRef, IntPtr release, IntPtr invoke)
    {
        IntPtr vtbl = Marshal.AllocHGlobal(IntPtr.Size * 4);
        Marshal.WriteIntPtr(vtbl, 0 * IntPtr.Size, qi);
        Marshal.WriteIntPtr(vtbl, 1 * IntPtr.Size, addRef);
        Marshal.WriteIntPtr(vtbl, 2 * IntPtr.Size, release);
        Marshal.WriteIntPtr(vtbl, 3 * IntPtr.Size, invoke);
        return vtbl;
    }

    static WebView2ComCallback FromSelf(IntPtr self)
    {
        IntPtr handlePtr = Marshal.ReadIntPtr(self, IntPtr.Size);
        return (WebView2ComCallback)GCHandle.FromIntPtr(handlePtr).Target!;
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static int OnQueryInterface(IntPtr self, Guid* iid, IntPtr* ppv)
    {
        if (ppv is null) return WebView2Com.E_NOINTERFACE;
        try
        {
            var obj = FromSelf(self);
            if (*iid == obj._iid || *iid == WebView2Guids.IUnknown)
            {
                System.Threading.Interlocked.Increment(ref obj._refCount);
                *ppv = self;
                return WebView2Com.S_OK;
            }
        }
        catch { }
        *ppv = IntPtr.Zero;
        return WebView2Com.E_NOINTERFACE;
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static uint OnAddRef(IntPtr self)
    {
        try { return (uint)System.Threading.Interlocked.Increment(ref FromSelf(self)._refCount); }
        catch { return 0; }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static uint OnRelease(IntPtr self)
    {
        try
        {
            var obj = FromSelf(self);
            int remaining = System.Threading.Interlocked.Decrement(ref obj._refCount);
            if (remaining <= 0)
            {
                obj.FreeNative();
                return 0;
            }
            return (uint)remaining;
        }
        catch { return 0; }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static int OnInvokePtrPtr(IntPtr self, IntPtr arg1, IntPtr arg2)
    {
        try
        {
            FromSelf(self)._ptrPtrAction?.Invoke(arg1, arg2);
            return WebView2Com.S_OK;
        }
        catch { return WebView2Com.E_FAIL; }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static int OnInvokeHrPtr(IntPtr self, int hr, IntPtr arg2)
    {
        try
        {
            FromSelf(self)._hrPtrAction?.Invoke(hr, arg2);
            return WebView2Com.S_OK;
        }
        catch { return WebView2Com.E_FAIL; }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static int OnInvokeHr(IntPtr self, int hr)
    {
        try
        {
            FromSelf(self)._hrAction?.Invoke(hr);
            return WebView2Com.S_OK;
        }
        catch { return WebView2Com.E_FAIL; }
    }

    void FreeNative()
    {
        IntPtr block = System.Threading.Interlocked.Exchange(ref _comBlock, IntPtr.Zero);
        if (block == IntPtr.Zero) return;
        Marshal.FreeHGlobal(block);
        var h = _selfHandle;
        _selfHandle = default;
        if (h.IsAllocated) h.Free();
    }

    public void Dispose() => ReleaseManagedRef();
}

/// <summary>
/// 读取 <c>ICoreWebView2WebResourceRequest::get_Headers</c> 并遍历 <c>ICoreWebView2HttpHeadersCollectionIterator</c>，
/// 在原生回调有效期内把请求头复制为保留顺序的多值列表（#251）。
/// </summary>
internal static unsafe class WebView2RequestHeaders
{
    public static List<KeyValuePair<string, string>>? ReadEntries(IntPtr request)
    {
        if (request == IntPtr.Zero) return null;
        IntPtr headersPtr = IntPtr.Zero;
        var getHeaders = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
            WebView2Com.GetVtableSlot(request, WebView2VtableSlots.WebResourceRequest_get_Headers);
        if (getHeaders(request, &headersPtr) < 0 || headersPtr == IntPtr.Zero) return null;
        try
        {
            IntPtr iteratorPtr = IntPtr.Zero;
            var getIterator = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
                WebView2Com.GetVtableSlot(headersPtr, WebView2VtableSlots.HttpRequestHeaders_GetIterator);
            if (getIterator(headersPtr, &iteratorPtr) < 0 || iteratorPtr == IntPtr.Zero) return null;
            try
            {
                var getHasCurrent = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)
                    WebView2Com.GetVtableSlot(iteratorPtr, WebView2VtableSlots.HttpHeadersIterator_get_HasCurrentHeader);
                var getCurrent = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, IntPtr*, int>)
                    WebView2Com.GetVtableSlot(iteratorPtr, WebView2VtableSlots.HttpHeadersIterator_GetCurrentHeader);
                var moveNext = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)
                    WebView2Com.GetVtableSlot(iteratorPtr, WebView2VtableSlots.HttpHeadersIterator_MoveNext);

                int hasCurrent = 0;
                if (getHasCurrent(iteratorPtr, &hasCurrent) < 0 || hasCurrent == 0) return null;

                var entries = new List<KeyValuePair<string, string>>();
                while (hasCurrent != 0)
                {
                    IntPtr namePtr = IntPtr.Zero, valuePtr = IntPtr.Zero;
                    if (getCurrent(iteratorPtr, &namePtr, &valuePtr) >= 0)
                    {
                        string name = WebView2Com.TakeCoTaskMemString(namePtr);
                        string value = WebView2Com.TakeCoTaskMemString(valuePtr);
                        if (name.Length > 0)
                            entries.Add(new KeyValuePair<string, string>(name, value));
                    }
                    int hasNext = 0;
                    if (moveNext(iteratorPtr, &hasNext) < 0 || hasNext == 0) break;
                    hasCurrent = hasNext;
                }
                return entries.Count > 0 ? entries : null;
            }
            finally
            {
                WebView2Com.Release(iteratorPtr);
            }
        }
        finally
        {
            WebView2Com.Release(headersPtr);
        }
    }

    public static Dictionary<string, string>? Read(IntPtr request)
    {
        var entries = ReadEntries(request);
        if (entries is null || entries.Count == 0) return null;
        var result = new Dictionary<string, string>(entries.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < entries.Count; i++)
        {
            string name = entries[i].Key;
            string value = entries[i].Value;
            result[name] = result.TryGetValue(name, out var existing) && existing.Length > 0
                ? string.Concat(existing, ", ", value)
                : value;
        }
        return result;
    }
}

/// <summary>
/// 读取 <c>ICoreWebView2WebResourceRequest::get_Content</c> 返回的 COM <c>IStream</c> 请求正文（#251）。
/// 在回调有效期内完整复制为托管只读 <see cref="System.IO.MemoryStream"/>，避免跨线程/STA 生命周期隐患。
/// </summary>
internal static unsafe class WebView2RequestBody
{
    const int ChunkBytes = 64 * 1024;

    public static (System.IO.Stream? Content, long? ContentLength) Read(IntPtr request)
    {
        if (request == IntPtr.Zero) return (null, null);
        IntPtr streamPtr = IntPtr.Zero;
        var getContent = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
            WebView2Com.GetVtableSlot(request, WebView2VtableSlots.WebResourceRequest_get_Content);
        int hr = getContent(request, &streamPtr);
        if (hr < 0) return (null, null);
        if (streamPtr == IntPtr.Zero) return (System.IO.Stream.Null, 0);

        try
        {
            var readFn = (delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)
                WebView2Com.GetVtableSlot(streamPtr, WebView2VtableSlots.IStream_Read);
            using var bufferStream = new System.IO.MemoryStream();
            var chunk = new byte[ChunkBytes];
            fixed (byte* pChunk = chunk)
            {
                while (true)
                {
                    uint bytesRead = 0;
                    int readHr = readFn(streamPtr, pChunk, (uint)chunk.Length, &bytesRead);
                    if (readHr < 0) return (null, null);
                    if (bytesRead == 0) break;
                    bufferStream.Write(chunk, 0, (int)bytesRead);
                }
            }
            if (bufferStream.Length == 0) return (System.IO.Stream.Null, 0);
            var bytes = bufferStream.ToArray();
            return (new System.IO.MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true), bytes.Length);
        }
        finally
        {
            WebView2Com.Release(streamPtr);
        }
    }
}

/// <summary>
/// 面向 <c>ICoreWebView2Environment::CreateWebResourceResponse</c> 的托管 COM <c>IStream</c> 包装（#251）：
/// 支持按需流式读取、严格遵守 <see cref="WebResourceResponse.ContentLength"/> 边界（提前 EOF 返回错误）、
/// 取消感知（<c>E_ABORT</c>），以及在 COM 引用归零时可靠释放底层 <see cref="WebResourceResponse"/> 一次。
/// </summary>
internal sealed unsafe class WebView2ManagedIStream
{
    const uint STGTY_STREAM = 2;
    const uint STREAM_SEEK_SET = 0;
    const uint STREAM_SEEK_CUR = 1;
    const uint STREAM_SEEK_END = 2;

    static readonly IntPtr s_vtbl = AllocVtable();

    readonly object _gate = new();
    readonly WebResourceResponse _response;
    readonly System.IO.Stream _stream;
    readonly long? _contentLength;
    readonly long _startOffset;
    readonly System.Threading.CancellationToken _ct;
    GCHandle _selfHandle;
    IntPtr _comBlock;
    long _position;
    long _remaining;
    bool _faulted;
    int _refCount;

    public WebView2ManagedIStream(WebResourceResponse response, System.Threading.CancellationToken ct = default)
    {
        _response = response ?? throw new ArgumentNullException(nameof(response));
        _stream = response.Content;
        _contentLength = response.ContentLength;
        _remaining = _contentLength ?? 0;
        _startOffset = TryGetPosition(_stream);
        _ct = ct;
        _refCount = 1;
        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        _comBlock = Marshal.AllocHGlobal(IntPtr.Size * 2);
        Marshal.WriteIntPtr(_comBlock, 0, s_vtbl);
        Marshal.WriteIntPtr(_comBlock, IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));
    }

    public IntPtr ComPointer => _comBlock;
    internal int RefCount => System.Threading.Volatile.Read(ref _refCount);

    public uint Release() => ReleaseCore();

    uint ReleaseCore()
    {
        int remaining = System.Threading.Interlocked.Decrement(ref _refCount);
        if (remaining <= 0)
        {
            FreeNative();
            return 0;
        }
        return (uint)remaining;
    }

    static long TryGetPosition(System.IO.Stream stream)
    {
        try { return stream.CanSeek ? stream.Position : 0; }
        catch { return 0; }
    }

    static long? TryGetSeekableLength(System.IO.Stream stream, long startOffset)
    {
        try
        {
            if (stream.CanSeek) return Math.Max(0, stream.Length - startOffset);
        }
        catch { }
        return null;
    }

    static IntPtr AllocVtable()
    {
        IntPtr vtbl = Marshal.AllocHGlobal(IntPtr.Size * 14);
        Marshal.WriteIntPtr(vtbl, 0 * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OnQueryInterface);
        Marshal.WriteIntPtr(vtbl, 1 * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnAddRef);
        Marshal.WriteIntPtr(vtbl, 2 * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnRelease);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_Read * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)&OnRead);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_Write * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)&OnWrite);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_Seek * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, long, uint, ulong*, int>)&OnSeek);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_SetSize * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)&OnSetSize);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_CopyTo * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ulong, ulong*, ulong*, int>)&OnCopyTo);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_Commit * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, int>)&OnCommit);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_Revert * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&OnRevert);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_LockRegion * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, uint, int>)&OnLockRegion);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_UnlockRegion * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, uint, int>)&OnUnlockRegion);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_Stat * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, STATSTG*, uint, int>)&OnStat);
        Marshal.WriteIntPtr(vtbl, WebView2VtableSlots.IStream_Clone * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&OnClone);
        return vtbl;
    }

    static WebView2ManagedIStream FromSelf(IntPtr self) =>
        (WebView2ManagedIStream)GCHandle.FromIntPtr(Marshal.ReadIntPtr(self, IntPtr.Size)).Target!;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnQueryInterface(IntPtr self, Guid* iid, IntPtr* ppv)
    {
        if (ppv is null) return WebView2Com.STG_E_INVALIDPOINTER;
        try
        {
            Guid g = *iid;
            if (g == WebView2Guids.IUnknown
                || g == WebView2Guids.ISequentialStream
                || g == WebView2Guids.IStream
                || g == WebView2Guids.IAgileObject)
            {
                var obj = FromSelf(self);
                System.Threading.Interlocked.Increment(ref obj._refCount);
                *ppv = self;
                return WebView2Com.S_OK;
            }
        }
        catch { }
        *ppv = IntPtr.Zero;
        return WebView2Com.E_NOINTERFACE;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint OnAddRef(IntPtr self)
    {
        try { return (uint)System.Threading.Interlocked.Increment(ref FromSelf(self)._refCount); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint OnRelease(IntPtr self)
    {
        if (self == IntPtr.Zero) return 0;
        try { return FromSelf(self).ReleaseCore(); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnRead(IntPtr self, byte* pv, uint cb, uint* pcbRead)
    {
        if (pv is null) return WebView2Com.STG_E_INVALIDPOINTER;
        if (pcbRead is not null) *pcbRead = 0;
        if (cb == 0) return WebView2Com.S_OK;
        try
        {
            var obj = FromSelf(self);
            if (obj._ct.IsCancellationRequested) return WebView2Com.E_ABORT;

            lock (obj._gate)
            {
                if (obj._faulted) return WebView2Com.STG_E_READFAULT;
                if (obj._ct.IsCancellationRequested) return WebView2Com.E_ABORT;

                int requested = (int)Math.Min(cb, int.MaxValue);
                int total = 0;

                if (obj._contentLength.HasValue)
                {
                    if (obj._remaining == 0) return WebView2Com.S_FALSE;
                    int target = (int)Math.Min(requested, obj._remaining);
                    while (total < target)
                    {
                        if (obj._ct.IsCancellationRequested) return WebView2Com.E_ABORT;
                        int n = obj._stream.Read(new Span<byte>(pv + total, target - total));
                        if (n <= 0)
                        {
                            // 提前到达 EOF 视为读取失败
                            obj._faulted = true;
                            if (pcbRead is not null) *pcbRead = 0;
                            return WebView2Com.STG_E_READFAULT;
                        }
                        total += n;
                        obj._remaining -= n;
                        obj._position += n;
                    }
                }
                else
                {
                    while (total < requested)
                    {
                        if (obj._ct.IsCancellationRequested) return WebView2Com.E_ABORT;
                        int n = obj._stream.Read(new Span<byte>(pv + total, requested - total));
                        if (n <= 0) break;
                        total += n;
                        obj._position += n;
                    }
                }

                if (pcbRead is not null) *pcbRead = (uint)total;
                return total < cb ? WebView2Com.S_FALSE : WebView2Com.S_OK;
            }
        }
        catch
        {
            try { FromSelf(self)._faulted = true; } catch { }
            return WebView2Com.STG_E_READFAULT;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnWrite(IntPtr self, byte* pv, uint cb, uint* pcbWritten)
    {
        if (pcbWritten is not null) *pcbWritten = 0;
        return WebView2Com.E_NOTIMPL;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnSeek(IntPtr self, long dlibMove, uint dwOrigin, ulong* plibNewPosition)
    {
        try
        {
            var obj = FromSelf(self);
            lock (obj._gate)
            {
                if (dwOrigin == STREAM_SEEK_CUR && dlibMove == 0)
                {
                    if (plibNewPosition is not null) *plibNewPosition = (ulong)obj._position;
                    return WebView2Com.S_OK;
                }
                if (dwOrigin == STREAM_SEEK_SET && dlibMove == obj._position)
                {
                    if (plibNewPosition is not null) *plibNewPosition = (ulong)obj._position;
                    return WebView2Com.S_OK;
                }
                if (!obj._stream.CanSeek)
                    return WebView2Com.STG_E_INVALIDFUNCTION;

                long? totalLen = obj._contentLength ?? TryGetSeekableLength(obj._stream, obj._startOffset);
                if (!totalLen.HasValue)
                    return WebView2Com.STG_E_INVALIDFUNCTION;

                long target = dwOrigin switch
                {
                    STREAM_SEEK_SET => dlibMove,
                    STREAM_SEEK_CUR => checked(obj._position + dlibMove),
                    STREAM_SEEK_END => checked(totalLen.Value + dlibMove),
                    _ => -1,
                };
                if (target < 0 || target > totalLen.Value)
                    return WebView2Com.STG_E_INVALIDFUNCTION;

                obj._stream.Seek(obj._startOffset + target, System.IO.SeekOrigin.Begin);
                obj._position = target;
                if (obj._contentLength.HasValue)
                    obj._remaining = obj._contentLength.Value - target;
                if (plibNewPosition is not null) *plibNewPosition = (ulong)target;
                return WebView2Com.S_OK;
            }
        }
        catch
        {
            return WebView2Com.STG_E_INVALIDFUNCTION;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnSetSize(IntPtr self, ulong libNewSize) => WebView2Com.E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnCopyTo(IntPtr self, IntPtr pstm, ulong cb, ulong* pcbRead, ulong* pcbWritten)
    {
        if (pcbRead is not null) *pcbRead = 0;
        if (pcbWritten is not null) *pcbWritten = 0;
        return WebView2Com.E_NOTIMPL;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnCommit(IntPtr self, uint grfCommitFlags) => WebView2Com.S_OK;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnRevert(IntPtr self) => WebView2Com.E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnLockRegion(IntPtr self, ulong libOffset, ulong cb, uint dwLockType) => WebView2Com.E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnUnlockRegion(IntPtr self, ulong libOffset, ulong cb, uint dwLockType) => WebView2Com.E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnStat(IntPtr self, STATSTG* pstatstg, uint grfStatFlag)
    {
        if (pstatstg is null) return WebView2Com.STG_E_INVALIDPOINTER;
        try
        {
            var obj = FromSelf(self);
            lock (obj._gate)
            {
                long? knownSize = obj._contentLength ?? TryGetSeekableLength(obj._stream, obj._startOffset);
                if (!knownSize.HasValue) return WebView2Com.E_NOTIMPL;
                *pstatstg = default;
                pstatstg->type = STGTY_STREAM;
                pstatstg->cbSize = (ulong)knownSize.Value;
                return WebView2Com.S_OK;
            }
        }
        catch
        {
            return WebView2Com.E_FAIL;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnClone(IntPtr self, IntPtr* ppstm)
    {
        if (ppstm is not null) *ppstm = IntPtr.Zero;
        return WebView2Com.E_NOTIMPL;
    }

    void FreeNative()
    {
        IntPtr block = System.Threading.Interlocked.Exchange(ref _comBlock, IntPtr.Zero);
        if (block == IntPtr.Zero) return;
        try { _response.Dispose(); } catch { }
        Marshal.FreeHGlobal(block);
        var h = _selfHandle;
        _selfHandle = default;
        if (h.IsAllocated) h.Free();
    }
}
