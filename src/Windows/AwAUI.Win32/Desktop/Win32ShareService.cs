using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Win32.Interop;

namespace AwAUI.Win32;

/// <summary>
/// Windows 系统分享面板（WinRT <c>DataTransferManager</c>，经 <c>IDataTransferManagerInterop</c> 绑定到 HWND）。
/// 只分享文本与链接，附带的文件会被忽略；只有文件时返回 false。
/// </summary>
internal sealed unsafe class Win32ShareService : IShareService, IDisposable
{
    // windows.applicationmodel.datatransfer.h / windows.foundation.h
    static readonly Guid IID_IDataTransferManagerInterop = new("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8");
    static readonly Guid IID_IDataTransferManager = new("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");
    static readonly Guid IID_IDataPackage2 = new("041C1FE9-2409-45E1-A538-4C53EEEE04A7");
    static readonly Guid IID_IUriRuntimeClassFactory = new("44A9796F-723E-4FDF-A218-033E75B0C084");
    static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    static readonly Guid IID_IAgileObject = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");

    const string DataTransferManagerClass = "Windows.ApplicationModel.DataTransfer.DataTransferManager";
    const int S_OK = 0;
    const int E_NOINTERFACE = unchecked((int)0x80004002);
    const int E_POINTER = unchecked((int)0x80004003);

    readonly Win32Platform _platform;
    readonly Dictionary<IntPtr, (IntPtr Manager, long Token)> _registered = new();
    IntPtr _interop;
    IntPtr _handler;
    GCHandle _self;
    ShareRequest? _pending;
    bool? _supported;
    bool _disposed;

    public Win32ShareService(Win32Platform platform) => _platform = platform;

    public bool IsSupported => _supported ??= OperatingSystem.IsWindowsVersionAtLeast(10) && Probe();

    /// <summary>只探测激活工厂是否可用；可能在任意线程上调用，取到的指针立即释放，真正使用时在 UI 线程上重新获取。</summary>
    static bool Probe()
    {
        if (!WinRt.TryGetActivationFactory(DataTransferManagerClass, IID_IDataTransferManagerInterop, out IntPtr factory))
            return false;
        WinRt.Release(factory);
        return true;
    }

    public Task<bool> ShareAsync(ShareRequest request)
    {
        if (!Win32ShareLogic.CanShare(request) || _disposed) return Task.FromResult(false);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Run()
        {
            try { tcs.TrySetResult(ShowOnUiThread(request)); }
            catch { tcs.TrySetResult(false); }
        }
        if (_platform.Dispatcher.CheckAccess()) Run();
        else _platform.Dispatcher.Post(Run);
        return tcs.Task;
    }

    bool ShowOnUiThread(ShareRequest request)
    {
        if (!IsSupported || _disposed || !EnsureInterop()) return false;
        IntPtr hwnd = FindHostWindow();
        if (hwnd == IntPtr.Zero) return false;
        if (!_registered.ContainsKey(hwnd) && !Register(hwnd)) return false;

        _pending = request;
        var show = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)_interop)[4];
        if (show(_interop, hwnd) >= 0) return true;
        _pending = null;
        return false;
    }

    IntPtr FindHostWindow()
    {
        IntPtr active = User32.GetActiveWindow();
        foreach (var w in _platform.Windows)
            if (w.Handle == active && active != IntPtr.Zero) return active;
        foreach (var w in _platform.Windows)
            if (w.IsVisible && w.Handle != IntPtr.Zero) return w.Handle;
        return IntPtr.Zero;
    }

    bool EnsureInterop()
    {
        if (_interop != IntPtr.Zero) return true;
        _ = WinRt.RoInitialize(0); // RO_INIT_SINGLETHREADED；RPC_E_CHANGED_MODE 也可继续
        return WinRt.TryGetActivationFactory(DataTransferManagerClass, IID_IDataTransferManagerInterop, out _interop);
    }

    /// <summary>为窗口取得 DataTransferManager 并挂上 DataRequested（不弹出分享面板；冒烟测试直接调用）。</summary>
    internal bool Register(IntPtr hwnd)
    {
        if (_disposed || !EnsureInterop()) return false;
        if (_handler == IntPtr.Zero)
        {
            _self = GCHandle.Alloc(this);
            _handler = DataRequestedHandler.Create(GCHandle.ToIntPtr(_self));
        }

        IntPtr manager;
        Guid iid = IID_IDataTransferManager;
        var getForWindow = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)_interop)[3];
        if (getForWindow(_interop, hwnd, &iid, &manager) < 0 || manager == IntPtr.Zero) return false;

        long token;
        var add = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)(*(IntPtr**)manager)[6];
        if (add(manager, _handler, &token) < 0)
        {
            WinRt.Release(manager);
            return false;
        }
        _registered[hwnd] = (manager, token);
        return true;
    }

    /// <summary>DataRequested 回调：把待分享内容写入系统提供的 DataPackage。</summary>
    void OnDataRequested(IntPtr args)
    {
        var request = _pending;
        _pending = null;
        if (request is null || args == IntPtr.Zero) return;

        IntPtr dataRequest = IntPtr.Zero, package = IntPtr.Zero;
        try
        {
            var getRequest = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)args)[6];
            if (getRequest(args, &dataRequest) < 0 || dataRequest == IntPtr.Zero) return;
            var getData = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)dataRequest)[6];
            if (getData(dataRequest, &package) < 0 || package == IntPtr.Zero) return;
            FillPackage(package, request);
        }
        finally
        {
            WinRt.Release(package);
            WinRt.Release(dataRequest);
        }
    }

    /// <summary>写入标题、文本与链接（<c>IDataPackage</c> / <c>IDataPackage2</c>）。供 Windows 上的测试直接验证 vtable 布局。</summary>
    internal static bool FillPackage(IntPtr package, ShareRequest request)
    {
        IntPtr props = IntPtr.Zero;
        try
        {
            var getProperties = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)package)[7];
            if (getProperties(package, &props) < 0 || props == IntPtr.Zero) return false;
            if (!WinRt.CallWithHString(props, 7, Win32ShareLogic.Title(request))) return false; // put_Title

            if (!string.IsNullOrEmpty(request.Text) && !WinRt.CallWithHString(package, 16, request.Text!)) // SetText
                return false;
            if (request.Uri is { IsAbsoluteUri: true } uri && !SetLink(package, uri)) return false;
            return true;
        }
        finally
        {
            WinRt.Release(props);
        }
    }

    static bool SetLink(IntPtr package, Uri uri)
    {
        IntPtr factory = IntPtr.Zero, winrtUri = IntPtr.Zero, package2 = IntPtr.Zero;
        IntPtr h = WinRt.CreateHString(uri.AbsoluteUri);
        try
        {
            if (h == IntPtr.Zero) return false;
            if (!WinRt.TryGetActivationFactory("Windows.Foundation.Uri", IID_IUriRuntimeClassFactory, out factory)) return false;
            var createUri = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)factory)[6];
            if (createUri(factory, h, &winrtUri) < 0 || winrtUri == IntPtr.Zero) return false;

            // 优先 SetWebLink（IDataPackage2）；老系统退回已过时的 SetUri
            if (WinRt.TryQueryInterface(package, IID_IDataPackage2, out package2))
            {
                var setWebLink = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)package2)[7];
                return setWebLink(package2, winrtUri) >= 0;
            }
            var setUri = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)package)[17];
            return setUri(package, winrtUri) >= 0;
        }
        finally
        {
            WinRt.DeleteHString(h);
            WinRt.Release(package2);
            WinRt.Release(winrtUri);
            WinRt.Release(factory);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pending = null;
        foreach (var (manager, token) in _registered.Values)
        {
            var remove = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)(*(IntPtr**)manager)[7];
            _ = remove(manager, token);
            WinRt.Release(manager);
        }
        _registered.Clear();
        WinRt.Release(_handler); // 最后一次 Release 释放 GCHandle
        _handler = IntPtr.Zero;
        WinRt.Release(_interop);
        _interop = IntPtr.Zero;
    }

    /// <summary>手写的 COM 委托对象：IUnknown + Invoke(sender, args)。</summary>
    static class DataRequestedHandler
    {
        struct Object
        {
            public IntPtr* Vtbl;
            public int RefCount;
            public IntPtr State;
        }

        static readonly IntPtr* s_vtbl = CreateVtbl();

        static IntPtr* CreateVtbl()
        {
            var v = (IntPtr*)NativeMemory.Alloc((nuint)(4 * sizeof(IntPtr)));
            v[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&QueryInterface;
            v[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRef;
            v[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Release;
            v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)&Invoke;
            return v;
        }

        public static IntPtr Create(IntPtr state)
        {
            var obj = (Object*)NativeMemory.Alloc((nuint)sizeof(Object));
            obj->Vtbl = s_vtbl;
            obj->RefCount = 1;
            obj->State = state;
            return (IntPtr)obj;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int QueryInterface(IntPtr self, Guid* iid, IntPtr* ppv)
        {
            if (ppv == null) return E_POINTER;
            if (*iid == IID_IUnknown || *iid == Win32ShareLogic.DataRequestedHandlerIid || *iid == IID_IAgileObject)
            {
                Interlocked.Increment(ref ((Object*)self)->RefCount);
                *ppv = self;
                return S_OK;
            }
            *ppv = IntPtr.Zero;
            return E_NOINTERFACE;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint AddRef(IntPtr self) => (uint)Interlocked.Increment(ref ((Object*)self)->RefCount);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint Release(IntPtr self)
        {
            var obj = (Object*)self;
            int count = Interlocked.Decrement(ref obj->RefCount);
            if (count == 0)
            {
                if (obj->State != IntPtr.Zero) GCHandle.FromIntPtr(obj->State).Free();
                NativeMemory.Free(obj);
            }
            return (uint)count;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int Invoke(IntPtr self, IntPtr sender, IntPtr args)
        {
            try
            {
                if (GCHandle.FromIntPtr(((Object*)self)->State).Target is Win32ShareService service)
                    service.OnDataRequested(args);
            }
            catch
            {
                // 回调不能把异常抛回 COM
            }
            return S_OK;
        }
    }
}

/// <summary>最小的 WinRT 调用辅助（HSTRING、激活工厂、QueryInterface）。</summary>
internal static unsafe class WinRt
{
    public static IntPtr CreateHString(string value)
    {
        IntPtr h;
        fixed (char* p = value)
            return WindowsCreateString(p, (uint)value.Length, &h) >= 0 ? h : IntPtr.Zero;
    }

    public static void DeleteHString(IntPtr h)
    {
        if (h != IntPtr.Zero) _ = WindowsDeleteString(h);
    }

    /// <summary>调用形如 <c>HRESULT M(this, HSTRING)</c> 的方法。</summary>
    public static bool CallWithHString(IntPtr obj, int slot, string value)
    {
        IntPtr h = CreateHString(value);
        if (h == IntPtr.Zero && value.Length > 0) return false;
        try
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)obj)[slot];
            return fn(obj, h) >= 0;
        }
        finally { DeleteHString(h); }
    }

    public static bool TryActivate(string activatableClassId, out IntPtr instance)
    {
        instance = IntPtr.Zero;
        IntPtr h = CreateHString(activatableClassId);
        if (h == IntPtr.Zero) return false;
        try
        {
            IntPtr ptr;
            if (RoActivateInstance(h, &ptr) >= 0 && ptr != IntPtr.Zero) { instance = ptr; return true; }
            return false;
        }
        finally { DeleteHString(h); }
    }

    public static bool TryGetActivationFactory(string activatableClassId, Guid iid, out IntPtr factory)
    {
        factory = IntPtr.Zero;
        IntPtr h = CreateHString(activatableClassId);
        if (h == IntPtr.Zero) return false;
        try
        {
            IntPtr ptr;
            if (RoGetActivationFactory(h, &iid, &ptr) >= 0 && ptr != IntPtr.Zero) { factory = ptr; return true; }
            return false;
        }
        finally { DeleteHString(h); }
    }

    public static bool TryQueryInterface(IntPtr unk, Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (unk == IntPtr.Zero) return false;
        var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)unk)[0];
        IntPtr ptr;
        if (qi(unk, &iid, &ptr) >= 0 && ptr != IntPtr.Zero) { result = ptr; return true; }
        return false;
    }

    public static void Release(IntPtr unk)
    {
        if (unk == IntPtr.Zero) return;
        var rel = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)unk)[2];
        _ = rel(unk);
    }

    /// <summary>读取形如 <c>HRESULT get_X(this, HSTRING*)</c> 的字符串属性（测试用）。</summary>
    public static string? GetHString(IntPtr obj, int slot)
    {
        IntPtr h;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)obj)[slot];
        if (fn(obj, &h) < 0) return null;
        try
        {
            uint len;
            char* p = WindowsGetStringRawBuffer(h, &len);
            return p == null ? "" : new string(p, 0, (int)len);
        }
        finally { DeleteHString(h); }
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    public static extern int RoInitialize(int initType);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int WindowsCreateString(char* sourceString, uint length, IntPtr* hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern char* WindowsGetStringRawBuffer(IntPtr hstring, uint* length);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int RoActivateInstance(IntPtr activatableClassId, IntPtr* instance);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int RoGetActivationFactory(IntPtr activatableClassId, Guid* iid, IntPtr* factory);
}
