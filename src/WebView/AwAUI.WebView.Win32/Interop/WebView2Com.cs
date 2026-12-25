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

    // ICoreWebView2Environment10 (IID: EE0EB9DF-6F12-46CE-B53F-3F47B9C928E0)
    public const int Env10_CreateCoreWebView2ControllerOptions = 20;
    public const int Env10_CreateCoreWebView2ControllerWithOptions = 21;

    // ICoreWebView2ControllerOptions (IID: 12AAE616-8CCB-44EC-BCB3-EB1831881635)
    public const int ControllerOptions_put_IsInPrivateModeEnabled = 6;

    // ICoreWebView2Controller (IID: 4D00C0D1-9434-4EB6-8078-8697A560334F)
    public const int Controller_put_IsVisible = 4;
    public const int Controller_put_Bounds = 6;
    public const int Controller_put_ZoomFactor = 8;
    public const int Controller_MoveFocus = 12;
    public const int Controller_add_MoveFocusRequested = 13;
    public const int Controller_Close = 24;
    public const int Controller_get_CoreWebView2 = 25;

    // ICoreWebView2Controller2 (IID: C979903E-D4CA-4228-92EB-47EE3FA96EAB)
    public const int Controller2_put_DefaultBackgroundColor = 27;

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
    public const int WebResourceRequest_get_Headers = 9;
    public const int HttpRequestHeaders_GetIterator = 8;
    public const int HttpHeadersIterator_GetCurrentHeader = 3;
    public const int HttpHeadersIterator_get_HasCurrentHeader = 4;
    public const int HttpHeadersIterator_MoveNext = 5;
    public const int Deferral_Complete = 3;

    // COREWEBVIEW2_WEB_RESOURCE_CONTEXT
    public const int WebResourceContext_All = 0;
    public const int WebResourceContext_Document = 1;
}

internal static class WebView2Guids
{
    public static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid ICoreWebView2Controller2 = new("C979903E-D4CA-4228-92EB-47EE3FA96EAB");
    public static readonly Guid ICoreWebView2Environment10 = new("EE0EB9DF-6F12-46CE-B53F-3F47B9C928E0");
    public static readonly Guid ICoreWebView2Settings2 = new("EE9A0F68-F46C-4E32-AC23-EF8CAC224D2A");
    public static readonly Guid ICoreWebView2NavigationCompletedEventArgs2 = new("FDF8B738-EE1E-4DB2-A329-8D7D7B74D792");
    public static readonly Guid CreateEnvironmentCompletedHandler = new("4E8A3389-C9D8-4BD2-B6B5-124FEE6CC14D");
    public static readonly Guid CapturePreviewCompletedHandler = new("697E05E9-3D8F-45FA-96F4-8FFE1EDEDAF5");
    public static readonly Guid CreateControllerCompletedHandler = new("6C4819F3-C9B7-4260-8127-C9F5BDE7F68C");
    public static readonly Guid ExecuteScriptCompletedHandler = new("49511172-CC67-4BCA-9923-137112F4C4CC");
    public static readonly Guid NavigationStartingHandler = new("9ADBE429-F36D-432B-9DDC-F8881FBD76E3");
    public static readonly Guid NavigationCompletedHandler = new("D33A35BF-1C49-4F98-93AB-006E0533FE1C");
    public static readonly Guid WebMessageReceivedHandler = new("57213F19-00E6-49FA-8E07-898EA01ECBD2");
    public static readonly Guid DocumentTitleChangedHandler = new("F5F2B923-953E-4042-9F95-F3A118E1AFD4");
    public static readonly Guid ProcessFailedHandler = new("79E0AEA4-990B-42D9-AA1D-0FCC2E5BC7F1");
    public static readonly Guid NewWindowRequestedHandler = new("D4C185FE-C81C-4989-97AF-2D3FA7AB5651");
    public static readonly Guid MoveFocusRequestedHandler = new("2D6AA13B-3839-4A15-92FC-D88B3C0D9C9D");
    public static readonly Guid WebResourceRequestedHandler = new("AB00B74C-15F1-4646-80E8-E76341D25D71");
    public static readonly Guid ICoreWebView2EnvironmentOptions = new("2FDE08A8-1E9A-4766-8C05-95A9CEB9D1C5");
    public static readonly Guid ICoreWebView2EnvironmentOptions4 = new("AC52D13F-0D38-475A-9DCA-876580D6793E");
    public static readonly Guid ICoreWebView2CustomSchemeRegistration = new("D60AC92C-37A6-4B26-A39E-95CFE59047BB");
}

[StructLayout(LayoutKind.Sequential)]
internal struct RECT { public int Left, Top, Right, Bottom; }

[StructLayout(LayoutKind.Sequential)]
internal struct COREWEBVIEW2_COLOR { public byte A, R, G, B; }

[StructLayout(LayoutKind.Sequential)]
internal struct EventRegistrationToken { public long Value; }

/// <summary>纯 blittable Win32/COM 基础辅助（无运行时 COM 封送，支持 netstandard2.0 与 NativeAOT）。</summary>
internal static unsafe class WebView2Com
{
    public const int S_OK = 0;
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_FAIL = unchecked((int)0x80004005);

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
/// 在原生回调有效期内把请求头复制为大小写不敏感字典（#251）。
/// </summary>
internal static unsafe class WebView2RequestHeaders
{
    public static Dictionary<string, string>? Read(IntPtr request)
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

                var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                while (hasCurrent != 0)
                {
                    IntPtr namePtr = IntPtr.Zero, valuePtr = IntPtr.Zero;
                    if (getCurrent(iteratorPtr, &namePtr, &valuePtr) >= 0)
                    {
                        string name = WebView2Com.TakeCoTaskMemString(namePtr);
                        string value = WebView2Com.TakeCoTaskMemString(valuePtr);
                        if (name.Length > 0)
                        {
                            result[name] = result.TryGetValue(name, out var existing) && existing.Length > 0
                                ? string.Concat(existing, ", ", value)
                                : value;
                        }
                    }
                    int hasNext = 0;
                    if (moveNext(iteratorPtr, &hasNext) < 0 || hasNext == 0) break;
                    hasCurrent = hasNext;
                }
                return result.Count > 0 ? result : null;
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
}
