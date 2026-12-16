using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace AwAUI.WebView.Win32.Interop;

/// <summary>
/// Hand-written COM base for small multi-interface objects passed into WebView2.
/// Each interface pointer is a native block laid out as <c>{ IntPtr Vtbl, IntPtr GCHandle }</c>.
/// The first block is the COM identity (<c>IUnknown</c>).
/// </summary>
internal abstract unsafe class WebView2ComObject
{
    readonly Guid[] _iids;
    readonly IntPtr[] _blocks;
    GCHandle _self;
    int _refCount = 1;

    protected WebView2ComObject(ReadOnlySpan<(Guid Iid, IntPtr Vtable)> interfaces)
    {
        _iids = new Guid[interfaces.Length];
        _blocks = new IntPtr[interfaces.Length];
        _self = GCHandle.Alloc(this, GCHandleType.Normal);
        for (int i = 0; i < interfaces.Length; i++)
        {
            _iids[i] = interfaces[i].Iid;
            IntPtr block = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(block, 0, interfaces[i].Vtable);
            Marshal.WriteIntPtr(block, IntPtr.Size, GCHandle.ToIntPtr(_self));
            _blocks[i] = block;
        }
    }

    /// <summary>The identity interface pointer. The caller of the constructor owns one reference.</summary>
    public IntPtr ComPointer => _blocks[0];

    internal int RefCount => Volatile.Read(ref _refCount);

    internal IntPtr InterfacePointer(int index) => _blocks[index];

    public uint AddRef() => (uint)Interlocked.Increment(ref _refCount);

    public uint Release()
    {
        int remaining = Interlocked.Decrement(ref _refCount);
        if (remaining > 0) return (uint)remaining;
        if (remaining == 0)
        {
            OnFinalRelease();
            for (int i = 0; i < _blocks.Length; i++)
            {
                IntPtr block = Interlocked.Exchange(ref _blocks[i], IntPtr.Zero);
                if (block != IntPtr.Zero) Marshal.FreeHGlobal(block);
            }
            if (_self.IsAllocated) _self.Free();
        }
        return 0;
    }

    protected virtual void OnFinalRelease() { }

    internal static T FromSelf<T>(IntPtr self) where T : WebView2ComObject =>
        (T)GCHandle.FromIntPtr(Marshal.ReadIntPtr(self, IntPtr.Size)).Target!;

    protected static IntPtr AllocVtable(params IntPtr[] slots)
    {
        IntPtr vtbl = Marshal.AllocHGlobal(IntPtr.Size * slots.Length);
        for (int i = 0; i < slots.Length; i++)
            Marshal.WriteIntPtr(vtbl, i * IntPtr.Size, slots[i]);
        return vtbl;
    }

    protected static IntPtr QueryInterfaceSlot => (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OnQueryInterface;
    protected static IntPtr AddRefSlot => (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnAddRef;
    protected static IntPtr ReleaseSlot => (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnRelease;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnQueryInterface(IntPtr self, Guid* iid, IntPtr* ppv)
    {
        if (ppv is null) return E_POINTER;
        *ppv = IntPtr.Zero;
        if (iid is null) return E_POINTER;
        try
        {
            var obj = FromSelf<WebView2ComObject>(self);
            IntPtr found = *iid == WebView2Guids.IUnknown ? obj._blocks[0] : IntPtr.Zero;
            for (int i = 0; found == IntPtr.Zero && i < obj._iids.Length; i++)
            {
                if (obj._iids[i] == *iid) found = obj._blocks[i];
            }
            if (found == IntPtr.Zero) return WebView2Com.E_NOINTERFACE;
            obj.AddRef();
            *ppv = found;
            return WebView2Com.S_OK;
        }
        catch { return WebView2Com.E_NOINTERFACE; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint OnAddRef(IntPtr self)
    {
        try { return FromSelf<WebView2ComObject>(self).AddRef(); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint OnRelease(IntPtr self)
    {
        try { return FromSelf<WebView2ComObject>(self).Release(); }
        catch { return 0; }
    }

    internal const int E_POINTER = unchecked((int)0x80004003);
    internal const int E_NOTIMPL = unchecked((int)0x80004001);

    /// <summary>Returns a CoTaskMem copy (the WebView2 contract for <c>LPWSTR*</c> out values), or null.</summary>
    protected static IntPtr CoTaskMemString(string? value) =>
        value is null ? IntPtr.Zero : Marshal.StringToCoTaskMemUni(value);
}

/// <summary>
/// Minimal <c>ICoreWebView2EnvironmentOptions</c> + <c>ICoreWebView2EnvironmentOptions4</c> implementation.
/// WebView2 only routes a non-HTTP scheme to <c>WebResourceRequested</c> after it was registered on the environment;
/// without it, navigating to such a URI fails.
/// </summary>
internal sealed unsafe class WebView2EnvironmentOptions : WebView2ComObject
{
    /// <summary>
    /// Custom scheme registration first shipped in WebView2 SDK 1.0.1587.40 (runtime 110.0.1587.40).
    /// The SDK's own options object reports its build version here; the runtime uses it as a minimum.
    /// </summary>
    internal const string TargetCompatibleBrowserVersion = "110.0.1587.40";

    static readonly IntPtr s_optionsVtbl = AllocVtable(
        QueryInterfaceSlot, AddRefSlot, ReleaseSlot,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetNullString,      // get_AdditionalBrowserArguments
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&PutNotImplemented,    // put_AdditionalBrowserArguments
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetNullString,      // get_Language
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&PutNotImplemented,    // put_Language
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetTargetVersion,   // get_TargetCompatibleBrowserVersion
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&PutNotImplemented,    // put_TargetCompatibleBrowserVersion
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetFalse,              // get_AllowSingleSignOnUsingOSPrimaryAccount
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int>)&PutBoolNotImplemented); // put_AllowSingleSignOnUsingOSPrimaryAccount

    static readonly IntPtr s_options4Vtbl = AllocVtable(
        QueryInterfaceSlot, AddRefSlot, ReleaseSlot,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)&GetCustomSchemeRegistrations,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)&SetCustomSchemeRegistrations);

    readonly WebView2CustomSchemeRegistration[] _schemes;

    WebView2EnvironmentOptions(WebView2CustomSchemeRegistration[] schemes)
        : base([(WebView2Guids.ICoreWebView2EnvironmentOptions, s_optionsVtbl), (WebView2Guids.ICoreWebView2EnvironmentOptions4, s_options4Vtbl)])
    {
        _schemes = schemes;
    }

    internal int SchemeCount => _schemes.Length;

    /// <summary>Creates an options object, or returns null when no scheme needs registering (default environment).</summary>
    internal static WebView2EnvironmentOptions? Create(IReadOnlyList<CustomSchemeRegistration> schemes)
    {
        var registrations = new List<WebView2CustomSchemeRegistration>(schemes.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < schemes.Count; i++)
        {
            var scheme = schemes[i];
            if (IsBuiltInScheme(scheme.Scheme) || !seen.Add(scheme.Scheme)) continue;
            registrations.Add(new WebView2CustomSchemeRegistration(scheme));
        }
        return registrations.Count == 0 ? null : new WebView2EnvironmentOptions(registrations.ToArray());
    }

    /// <summary>A stable key for options that must match between environments sharing a user data folder.</summary>
    internal static string Signature(IReadOnlyList<CustomSchemeRegistration> schemes)
    {
        var parts = new List<string>(schemes.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < schemes.Count; i++)
        {
            var s = schemes[i];
            if (IsBuiltInScheme(s.Scheme) || !seen.Add(s.Scheme)) continue;
            parts.Add($"{s.Scheme}:{(s.IsStandard ? 1 : 0)}{(s.IsSecure ? 1 : 0)}{(s.AllowCors ? 1 : 0)}{(s.AllowFetch ? 1 : 0)}");
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Join(";", parts);
    }

    internal static bool IsBuiltInScheme(string scheme) =>
        scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("file", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("about", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("data", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("blob", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("javascript", StringComparison.OrdinalIgnoreCase);

    protected override void OnFinalRelease()
    {
        for (int i = 0; i < _schemes.Length; i++) _schemes[i].Release();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetNullString(IntPtr self, IntPtr* value)
    {
        if (value is null) return E_POINTER;
        *value = IntPtr.Zero;
        return WebView2Com.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetTargetVersion(IntPtr self, IntPtr* value)
    {
        if (value is null) return E_POINTER;
        *value = CoTaskMemString(TargetCompatibleBrowserVersion);
        return WebView2Com.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetFalse(IntPtr self, int* value)
    {
        if (value is null) return E_POINTER;
        *value = 0;
        return WebView2Com.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int PutNotImplemented(IntPtr self, IntPtr value) => E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int PutBoolNotImplemented(IntPtr self, int value) => E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetCustomSchemeRegistrations(IntPtr self, uint* count, IntPtr* registrations)
    {
        if (count is null || registrations is null) return E_POINTER;
        *count = 0;
        *registrations = IntPtr.Zero;
        try
        {
            var schemes = FromSelf<WebView2EnvironmentOptions>(self)._schemes;
            if (schemes.Length == 0) return WebView2Com.S_OK;
            IntPtr array = Marshal.AllocCoTaskMem(IntPtr.Size * schemes.Length);
            for (int i = 0; i < schemes.Length; i++)
            {
                schemes[i].AddRef();
                Marshal.WriteIntPtr(array, i * IntPtr.Size, schemes[i].ComPointer);
            }
            *registrations = array;
            *count = (uint)schemes.Length;
            return WebView2Com.S_OK;
        }
        catch { return WebView2Com.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int SetCustomSchemeRegistrations(IntPtr self, uint count, IntPtr registrations) => E_NOTIMPL;
}

/// <summary><c>ICoreWebView2CustomSchemeRegistration</c> for one <see cref="CustomSchemeRegistration"/>.</summary>
internal sealed unsafe class WebView2CustomSchemeRegistration : WebView2ComObject
{
    static readonly IntPtr s_vtbl = AllocVtable(
        QueryInterfaceSlot, AddRefSlot, ReleaseSlot,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetSchemeName,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetTreatAsSecure,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int>)&PutBoolNotImplemented,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)&GetAllowedOrigins,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)&SetAllowedOrigins,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetHasAuthorityComponent,
        (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int>)&PutBoolNotImplemented);

    internal WebView2CustomSchemeRegistration(CustomSchemeRegistration scheme)
        : base([(WebView2Guids.ICoreWebView2CustomSchemeRegistration, s_vtbl)])
    {
        SchemeName = scheme.Scheme;
        // A standard scheme has an authority (scheme://host/path), so pages get a real origin, not an opaque one.
        HasAuthorityComponent = scheme.IsStandard;
        // TreatAsSecure only takes effect together with an authority component.
        TreatAsSecure = scheme.IsSecure && scheme.IsStandard;
        // Requests with an Origin header (module scripts, fetch, XHR), even same-origin ones, must match this list.
        AllowedOrigins = scheme.AllowCors ? ["*"]
            : scheme.AllowFetch ? [scheme.IsStandard ? scheme.Scheme + "://*" : "*"]
            : [];
    }

    internal string SchemeName { get; }
    internal bool HasAuthorityComponent { get; }
    internal bool TreatAsSecure { get; }
    internal string[] AllowedOrigins { get; }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetSchemeName(IntPtr self, IntPtr* value)
    {
        if (value is null) return E_POINTER;
        try
        {
            *value = CoTaskMemString(FromSelf<WebView2CustomSchemeRegistration>(self).SchemeName);
            return WebView2Com.S_OK;
        }
        catch { *value = IntPtr.Zero; return WebView2Com.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetTreatAsSecure(IntPtr self, int* value)
    {
        if (value is null) return E_POINTER;
        try { *value = FromSelf<WebView2CustomSchemeRegistration>(self).TreatAsSecure ? 1 : 0; return WebView2Com.S_OK; }
        catch { return WebView2Com.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetHasAuthorityComponent(IntPtr self, int* value)
    {
        if (value is null) return E_POINTER;
        try { *value = FromSelf<WebView2CustomSchemeRegistration>(self).HasAuthorityComponent ? 1 : 0; return WebView2Com.S_OK; }
        catch { return WebView2Com.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetAllowedOrigins(IntPtr self, uint* count, IntPtr* origins)
    {
        if (count is null || origins is null) return E_POINTER;
        *count = 0;
        *origins = IntPtr.Zero;
        try
        {
            var allowed = FromSelf<WebView2CustomSchemeRegistration>(self).AllowedOrigins;
            if (allowed.Length == 0) return WebView2Com.S_OK;
            IntPtr array = Marshal.AllocCoTaskMem(IntPtr.Size * allowed.Length);
            for (int i = 0; i < allowed.Length; i++)
                Marshal.WriteIntPtr(array, i * IntPtr.Size, Marshal.StringToCoTaskMemUni(allowed[i]));
            *origins = array;
            *count = (uint)allowed.Length;
            return WebView2Com.S_OK;
        }
        catch { return WebView2Com.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int SetAllowedOrigins(IntPtr self, uint count, IntPtr origins) => E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int PutBoolNotImplemented(IntPtr self, int value) => E_NOTIMPL;
}
