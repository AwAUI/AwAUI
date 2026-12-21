using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.WebView.Win32;
using AwAUI.WebView.Win32.Interop;
using Xunit;

namespace AwAUI.WebView.UnitTests;

/// <summary>
/// Cross-platform COM vtable regression tests for Win32 WebView2 <c>ICoreWebView2Settings</c>
/// and <c>ICoreWebView2Settings2</c> (<c>UserAgent</c>) configuration.
/// </summary>
public sealed unsafe class Win32WebView2SettingsTests
{
    [Fact]
    public void Settings2_iid_and_vtable_slots_match_webview2_abi()
    {
        Assert.Equal(new Guid("EE9A0F68-F46C-4E32-AC23-EF8CAC224D2A"), WebView2Guids.ICoreWebView2Settings2);
        Assert.Equal(4, WebView2VtableSlots.Settings_put_IsScriptEnabled);
        Assert.Equal(6, WebView2VtableSlots.Settings_put_IsWebMessageEnabled);
        Assert.Equal(12, WebView2VtableSlots.Settings_put_AreDevToolsEnabled);
        Assert.Equal(21, WebView2VtableSlots.Settings2_get_UserAgent);
        Assert.Equal(22, WebView2VtableSlots.Settings2_put_UserAgent);
    }

    [Fact]
    public void ApplySettings_sets_user_agent_through_ICoreWebView2Settings2_and_releases_com_refs()
    {
        using var mockSettings = new MockCoreWebView2Settings(supportsSettings2: true);
        using var mockWebView = new MockCoreWebView2(mockSettings);
        const string expectedUserAgent = "AwAUI-App/1.0 (Windows NT 10.0; Win64; x64) 定制UA";
        var options = new WebViewCreationOptions
        {
            AllowJavaScript = false,
            EnableDevTools = true,
            UserAgent = expectedUserAgent,
        };

        Win32WebViewInstance.ApplySettings(mockWebView.ComPointer, options);

        Assert.Equal(0, mockSettings.IsScriptEnabled);
        Assert.Equal(1, mockSettings.IsWebMessageEnabled);
        Assert.Equal(1, mockSettings.AreDevToolsEnabled);
        Assert.Equal(1, mockSettings.Settings2QueryCount);
        Assert.Equal(1, mockSettings.PutUserAgentCallCount);
        Assert.Equal(expectedUserAgent, mockSettings.UserAgent);
        Assert.Equal(1, mockSettings.RefCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ApplySettings_skips_ICoreWebView2Settings2_when_user_agent_is_null_or_empty(string? userAgent)
    {
        using var mockSettings = new MockCoreWebView2Settings(supportsSettings2: true);
        using var mockWebView = new MockCoreWebView2(mockSettings);
        var options = new WebViewCreationOptions
        {
            AllowJavaScript = true,
            EnableDevTools = false,
            UserAgent = userAgent,
        };

        Win32WebViewInstance.ApplySettings(mockWebView.ComPointer, options);

        Assert.Equal(1, mockSettings.IsScriptEnabled);
        Assert.Equal(1, mockSettings.IsWebMessageEnabled);
        Assert.Equal(0, mockSettings.AreDevToolsEnabled);
        Assert.Equal(0, mockSettings.Settings2QueryCount);
        Assert.Equal(0, mockSettings.PutUserAgentCallCount);
        Assert.Null(mockSettings.UserAgent);
        Assert.Equal(1, mockSettings.RefCount);
    }

    [Fact]
    public void ApplySettings_degrades_gracefully_when_ICoreWebView2Settings2_is_unsupported()
    {
        using var mockSettings = new MockCoreWebView2Settings(supportsSettings2: false);
        using var mockWebView = new MockCoreWebView2(mockSettings);
        var options = new WebViewCreationOptions
        {
            AllowJavaScript = true,
            EnableDevTools = true,
            UserAgent = "CustomAgent/2.0",
        };

        Win32WebViewInstance.ApplySettings(mockWebView.ComPointer, options);

        Assert.Equal(1, mockSettings.IsScriptEnabled);
        Assert.Equal(1, mockSettings.IsWebMessageEnabled);
        Assert.Equal(1, mockSettings.AreDevToolsEnabled);
        Assert.Equal(1, mockSettings.Settings2QueryCount);
        Assert.Equal(0, mockSettings.PutUserAgentCallCount);
        Assert.Null(mockSettings.UserAgent);
        Assert.Equal(1, mockSettings.RefCount);
    }

    [Fact]
    public void ApplySettings_degrades_gracefully_when_QueryInterface_returns_zero_pointer()
    {
        using var mockSettings = new MockCoreWebView2Settings(supportsSettings2: true, returnNullSettings2: true);
        using var mockWebView = new MockCoreWebView2(mockSettings);
        var options = new WebViewCreationOptions
        {
            UserAgent = "CustomAgent/3.0",
        };

        Win32WebViewInstance.ApplySettings(mockWebView.ComPointer, options);

        Assert.Equal(1, mockSettings.Settings2QueryCount);
        Assert.Equal(0, mockSettings.PutUserAgentCallCount);
        Assert.Null(mockSettings.UserAgent);
        Assert.Equal(1, mockSettings.RefCount);
    }

    [Fact]
    public void ApplySettings_releases_ICoreWebView2Settings2_even_when_put_UserAgent_fails()
    {
        using var mockSettings = new MockCoreWebView2Settings(supportsSettings2: true, putUserAgentHr: WebView2Com.E_FAIL);
        using var mockWebView = new MockCoreWebView2(mockSettings);
        var options = new WebViewCreationOptions
        {
            UserAgent = "CustomAgent/4.0",
        };

        Win32WebViewInstance.ApplySettings(mockWebView.ComPointer, options);

        Assert.Equal(1, mockSettings.Settings2QueryCount);
        Assert.Equal(1, mockSettings.PutUserAgentCallCount);
        Assert.Equal("CustomAgent/4.0", mockSettings.UserAgent);
        Assert.Equal(1, mockSettings.RefCount);
    }

    sealed class MockCoreWebView2 : IDisposable
    {
        static readonly IntPtr s_vtbl = AllocVtable(4, vtbl =>
        {
            vtbl[WebView2VtableSlots.IUnknown_QueryInterface] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OnQueryInterface;
            vtbl[WebView2VtableSlots.IUnknown_AddRef] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnAddRef;
            vtbl[WebView2VtableSlots.IUnknown_Release] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnRelease;
            vtbl[WebView2VtableSlots.WebView_get_Settings] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&OnGetSettings;
        });

        readonly MockCoreWebView2Settings _settings;
        GCHandle _self;
        IntPtr _comBlock;
        int _refCount = 1;

        public MockCoreWebView2(MockCoreWebView2Settings settings)
        {
            _settings = settings;
            _self = GCHandle.Alloc(this, GCHandleType.Normal);
            _comBlock = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(_comBlock, 0, s_vtbl);
            Marshal.WriteIntPtr(_comBlock, IntPtr.Size, GCHandle.ToIntPtr(_self));
        }

        public IntPtr ComPointer => _comBlock;

        static MockCoreWebView2 FromSelf(IntPtr self) =>
            (MockCoreWebView2)GCHandle.FromIntPtr(Marshal.ReadIntPtr(self, IntPtr.Size)).Target!;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnQueryInterface(IntPtr self, Guid* iid, IntPtr* ppv)
        {
            if (ppv is null) return WebView2Com.E_NOINTERFACE;
            *ppv = IntPtr.Zero;
            return WebView2Com.E_NOINTERFACE;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint OnAddRef(IntPtr self) => (uint)Interlocked.Increment(ref FromSelf(self)._refCount);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint OnRelease(IntPtr self) => (uint)Math.Max(0, Interlocked.Decrement(ref FromSelf(self)._refCount));

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnGetSettings(IntPtr self, IntPtr* ppSettings)
        {
            if (ppSettings is null) return WebView2Com.E_FAIL;
            var inst = FromSelf(self);
            inst._settings.AddRef();
            *ppSettings = inst._settings.SettingsPointer;
            return WebView2Com.S_OK;
        }

        public void Dispose()
        {
            IntPtr block = Interlocked.Exchange(ref _comBlock, IntPtr.Zero);
            if (block != IntPtr.Zero) Marshal.FreeHGlobal(block);
            if (_self.IsAllocated) _self.Free();
        }
    }

    sealed class MockCoreWebView2Settings : IDisposable
    {
        static readonly IntPtr s_settingsVtbl = AllocVtable(21, FillBaseSlots);
        static readonly IntPtr s_settings2Vtbl = AllocVtable(23, vtbl =>
        {
            FillBaseSlots(vtbl);
            vtbl[WebView2VtableSlots.Settings2_get_UserAgent] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&OnGetUserAgent;
            vtbl[WebView2VtableSlots.Settings2_put_UserAgent] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, char*, int>)&OnPutUserAgent;
        });

        static void FillBaseSlots(IntPtr* vtbl)
        {
            vtbl[WebView2VtableSlots.IUnknown_QueryInterface] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OnQueryInterface;
            vtbl[WebView2VtableSlots.IUnknown_AddRef] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnAddRef;
            vtbl[WebView2VtableSlots.IUnknown_Release] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnRelease;
            vtbl[WebView2VtableSlots.Settings_put_IsScriptEnabled] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int>)&OnPutIsScriptEnabled;
            vtbl[WebView2VtableSlots.Settings_put_IsWebMessageEnabled] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int>)&OnPutIsWebMessageEnabled;
            vtbl[WebView2VtableSlots.Settings_put_AreDevToolsEnabled] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int>)&OnPutAreDevToolsEnabled;
        }

        readonly bool _supportsSettings2;
        readonly bool _returnNullSettings2;
        readonly int _putUserAgentHr;
        GCHandle _self;
        IntPtr _settingsBlock;
        IntPtr _settings2Block;
        int _refCount = 1;

        public MockCoreWebView2Settings(bool supportsSettings2, bool returnNullSettings2 = false, int putUserAgentHr = WebView2Com.S_OK)
        {
            _supportsSettings2 = supportsSettings2;
            _returnNullSettings2 = returnNullSettings2;
            _putUserAgentHr = putUserAgentHr;
            _self = GCHandle.Alloc(this, GCHandleType.Normal);

            _settingsBlock = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(_settingsBlock, 0, s_settingsVtbl);
            Marshal.WriteIntPtr(_settingsBlock, IntPtr.Size, GCHandle.ToIntPtr(_self));

            _settings2Block = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(_settings2Block, 0, s_settings2Vtbl);
            Marshal.WriteIntPtr(_settings2Block, IntPtr.Size, GCHandle.ToIntPtr(_self));
        }

        public IntPtr SettingsPointer => _settingsBlock;
        public int RefCount => Volatile.Read(ref _refCount);
        public int? IsScriptEnabled { get; private set; }
        public int? IsWebMessageEnabled { get; private set; }
        public int? AreDevToolsEnabled { get; private set; }
        public int Settings2QueryCount { get; private set; }
        public int PutUserAgentCallCount { get; private set; }
        public string? UserAgent { get; private set; }

        public uint AddRef() => (uint)Interlocked.Increment(ref _refCount);

        static MockCoreWebView2Settings FromSelf(IntPtr self) =>
            (MockCoreWebView2Settings)GCHandle.FromIntPtr(Marshal.ReadIntPtr(self, IntPtr.Size)).Target!;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnQueryInterface(IntPtr self, Guid* iid, IntPtr* ppv)
        {
            if (ppv is null) return WebView2Com.E_NOINTERFACE;
            *ppv = IntPtr.Zero;
            if (iid is null) return WebView2Com.E_NOINTERFACE;

            var inst = FromSelf(self);
            if (*iid == WebView2Guids.ICoreWebView2Settings2)
            {
                inst.Settings2QueryCount++;
                if (!inst._supportsSettings2) return WebView2Com.E_NOINTERFACE;
                if (inst._returnNullSettings2) return WebView2Com.S_OK;
                inst.AddRef();
                *ppv = inst._settings2Block;
                return WebView2Com.S_OK;
            }
            if (*iid == WebView2Guids.IUnknown)
            {
                inst.AddRef();
                *ppv = inst._settingsBlock;
                return WebView2Com.S_OK;
            }
            return WebView2Com.E_NOINTERFACE;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint OnAddRef(IntPtr self) => FromSelf(self).AddRef();

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint OnRelease(IntPtr self) => (uint)Math.Max(0, Interlocked.Decrement(ref FromSelf(self)._refCount));

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnPutIsScriptEnabled(IntPtr self, int enabled)
        {
            FromSelf(self).IsScriptEnabled = enabled;
            return WebView2Com.S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnPutIsWebMessageEnabled(IntPtr self, int enabled)
        {
            FromSelf(self).IsWebMessageEnabled = enabled;
            return WebView2Com.S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnPutAreDevToolsEnabled(IntPtr self, int enabled)
        {
            FromSelf(self).AreDevToolsEnabled = enabled;
            return WebView2Com.S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnGetUserAgent(IntPtr self, IntPtr* value)
        {
            if (value is null) return WebView2Com.E_FAIL;
            string? ua = FromSelf(self).UserAgent;
            *value = ua is null ? IntPtr.Zero : Marshal.StringToCoTaskMemUni(ua);
            return WebView2Com.S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int OnPutUserAgent(IntPtr self, char* value)
        {
            var inst = FromSelf(self);
            inst.PutUserAgentCallCount++;
            inst.UserAgent = value is null ? null : Marshal.PtrToStringUni((IntPtr)value);
            return inst._putUserAgentHr;
        }

        public void Dispose()
        {
            IntPtr b1 = Interlocked.Exchange(ref _settingsBlock, IntPtr.Zero);
            if (b1 != IntPtr.Zero) Marshal.FreeHGlobal(b1);
            IntPtr b2 = Interlocked.Exchange(ref _settings2Block, IntPtr.Zero);
            if (b2 != IntPtr.Zero) Marshal.FreeHGlobal(b2);
            if (_self.IsAllocated) _self.Free();
        }
    }

    delegate void VtableFiller(IntPtr* vtbl);

    static IntPtr AllocVtable(int slotCount, VtableFiller fill)
    {
        IntPtr vtbl = Marshal.AllocHGlobal(IntPtr.Size * slotCount);
        NativeMemory.Clear((void*)vtbl, (nuint)(IntPtr.Size * slotCount));
        fill((IntPtr*)vtbl);
        return vtbl;
    }
}
