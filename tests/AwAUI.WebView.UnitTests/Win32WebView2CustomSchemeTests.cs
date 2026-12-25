using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.WebView.Win32.Interop;
using Xunit;

namespace AwAUI.WebView.UnitTests;

/// <summary>
/// The WebView2 runtime only calls these objects through their vtables, so the tests do the same.
/// No WebView2 runtime is involved, so they run on every OS.
/// </summary>
public sealed unsafe class Win32WebView2CustomSchemeTests
{
    static int QueryInterface(IntPtr unknown, Guid iid, out IntPtr result)
    {
        IntPtr found = IntPtr.Zero;
        var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)WebView2Com.GetVtableSlot(unknown, 0);
        int hr = qi(unknown, &iid, &found);
        result = found;
        return hr;
    }

    static uint Release(IntPtr unknown) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)WebView2Com.GetVtableSlot(unknown, 2))(unknown);

    static string? TakeString(IntPtr value)
    {
        if (value == IntPtr.Zero) return null;
        string text = Marshal.PtrToStringUni(value)!;
        Marshal.FreeCoTaskMem(value);
        return text;
    }

    static string? GetString(IntPtr target, int slot)
    {
        IntPtr value = new(1);
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)WebView2Com.GetVtableSlot(target, slot))(target, &value);
        Assert.Equal(0, hr);
        return TakeString(value);
    }

    static bool GetBool(IntPtr target, int slot)
    {
        int value = -1;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(target, slot))(target, &value);
        Assert.Equal(0, hr);
        return value != 0;
    }

    [Fact]
    public void Environment_options_register_custom_schemes_through_ICoreWebView2EnvironmentOptions4()
    {
        var options = WebView2EnvironmentOptions.Create(
            [new CustomSchemeRegistration("awaview"), new CustomSchemeRegistration("https"), new CustomSchemeRegistration("AWAVIEW")]);
        Assert.NotNull(options);
        IntPtr identity = options!.ComPointer;

        // ICoreWebView2EnvironmentOptions: slot 3 AdditionalBrowserArguments, 5 Language, 7 TargetCompatibleBrowserVersion, 9 SSO.
        Assert.Equal(0, QueryInterface(identity, WebView2Guids.ICoreWebView2EnvironmentOptions, out IntPtr options1));
        Assert.Equal(identity, options1);
        Assert.Null(GetString(options1, 3));
        Assert.Null(GetString(options1, 5));
        Assert.Equal(WebView2EnvironmentOptions.TargetCompatibleBrowserVersion, GetString(options1, 7));
        Assert.False(GetBool(options1, 9));
        Release(options1);

        Assert.Equal(WebView2Com.E_NOINTERFACE, QueryInterface(identity, Guid.NewGuid(), out IntPtr missing));
        Assert.Equal(IntPtr.Zero, missing);

        Assert.Equal(0, QueryInterface(identity, WebView2Guids.ICoreWebView2EnvironmentOptions4, out IntPtr options4));
        Assert.NotEqual(identity, options4);
        // COM identity: IUnknown from any interface is the same pointer.
        Assert.Equal(0, QueryInterface(options4, WebView2Guids.IUnknown, out IntPtr unknown));
        Assert.Equal(identity, unknown);
        Release(unknown);

        uint count = 0;
        IntPtr array = IntPtr.Zero;
        var getRegistrations = (delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)WebView2Com.GetVtableSlot(options4, 3);
        Assert.Equal(0, getRegistrations(options4, &count, &array));
        Release(options4);
        // Built-in https and the duplicate (case-insensitive) awaview are not registered.
        Assert.Equal(1u, count);
        IntPtr registration = Marshal.ReadIntPtr(array);
        Marshal.FreeCoTaskMem(array);

        Assert.Equal(0, QueryInterface(registration, WebView2Guids.ICoreWebView2CustomSchemeRegistration, out IntPtr same));
        Assert.Equal(registration, same);
        Release(same);
        // ICoreWebView2CustomSchemeRegistration: 3 SchemeName, 4 TreatAsSecure, 6 GetAllowedOrigins, 8 HasAuthorityComponent.
        Assert.Equal("awaview", GetString(registration, 3));
        Assert.True(GetBool(registration, 4));
        Assert.True(GetBool(registration, 8));

        uint originCount = 0;
        IntPtr origins = IntPtr.Zero;
        var getOrigins = (delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)WebView2Com.GetVtableSlot(registration, 6);
        Assert.Equal(0, getOrigins(registration, &originCount, &origins));
        Assert.Equal(1u, originCount);
        Assert.Equal("*", TakeString(Marshal.ReadIntPtr(origins)));
        Marshal.FreeCoTaskMem(origins);

        // The registration handed out was AddRef'd for the caller; the options object still owns its own reference.
        Assert.Equal(1u, Release(registration));
        Assert.Equal(1, options.RefCount);
        Assert.Equal(0u, options.Release());
    }

    [Fact]
    public void Scheme_registration_maps_flags_and_origins()
    {
        var opaque = new WebView2CustomSchemeRegistration(new CustomSchemeRegistration("app", isStandard: false, isSecure: true, allowCors: false, allowFetch: true));
        Assert.False(opaque.HasAuthorityComponent);
        Assert.False(opaque.TreatAsSecure);
        Assert.Equal(new[] { "*" }, opaque.AllowedOrigins);
        opaque.Release();

        var sameScheme = new WebView2CustomSchemeRegistration(new CustomSchemeRegistration("app", allowCors: false, allowFetch: true));
        Assert.Equal(new[] { "app://*" }, sameScheme.AllowedOrigins);
        sameScheme.Release();

        var closed = new WebView2CustomSchemeRegistration(new CustomSchemeRegistration("app", allowCors: false, allowFetch: false));
        Assert.Empty(closed.AllowedOrigins);
        closed.Release();
    }

    [Fact]
    public void Environment_options_are_skipped_without_custom_schemes_and_signature_is_order_independent()
    {
        Assert.Null(WebView2EnvironmentOptions.Create([]));
        Assert.Null(WebView2EnvironmentOptions.Create([new CustomSchemeRegistration("https")]));
        Assert.Equal(string.Empty, WebView2EnvironmentOptions.Signature([new CustomSchemeRegistration("file")]));
        Assert.Equal(
            WebView2EnvironmentOptions.Signature([new CustomSchemeRegistration("b"), new CustomSchemeRegistration("a")]),
            WebView2EnvironmentOptions.Signature([new CustomSchemeRegistration("a"), new CustomSchemeRegistration("b")]));
        Assert.NotEqual(
            WebView2EnvironmentOptions.Signature([new CustomSchemeRegistration("a")]),
            WebView2EnvironmentOptions.Signature([new CustomSchemeRegistration("a", isSecure: false)]));
    }

    [Fact]
    public async Task Environment_cache_does_not_share_environments_with_different_options()
    {
        int created = 0;
        var cache = new WebView2EnvironmentCache(_ => { }, _ => { });
        var first = await cache.AcquireAsync(null, () => Task.FromResult(new IntPtr(++created)), CancellationToken.None, "awaview:1111");
        var same = await cache.AcquireAsync(null, () => Task.FromResult(new IntPtr(++created)), CancellationToken.None, "awaview:1111");
        var other = await cache.AcquireAsync(null, () => Task.FromResult(new IntPtr(++created)), CancellationToken.None);
        Assert.Equal(first.Environment, same.Environment);
        Assert.NotEqual(first.Environment, other.Environment);
        Assert.Equal(2, created);
        first.Dispose();
        same.Dispose();
        other.Dispose();
    }

    [Fact]
    public void Resource_response_carries_status_reason_and_safe_headers()
    {
        var forbidden = WebView2ResourceResponse.FromCompletedTask(
            Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText("Forbidden", statusCode: 403)));
        Assert.Equal(403, forbidden.StatusCode);
        Assert.Equal("Forbidden", forbidden.ReasonPhrase);
        Assert.Equal("Forbidden", Encoding.UTF8.GetString(forbidden.Body));
        Assert.Equal("Content-Type: text/plain; charset=utf-8", forbidden.Headers);

        var html = WebResourceResponse.FromText("<p>x</p>", "text/html; charset=utf-8");
        html.Headers["Cache-Control"] = "no-cache";
        html.Headers["X-Bad"] = "a\r\nSet-Cookie: x=1";
        html.Headers["content-type"] = "text/plain";
        var ok = WebView2ResourceResponse.From(html);
        Assert.Equal(200, ok.StatusCode);
        Assert.Equal("OK", ok.ReasonPhrase);
        Assert.Equal("Content-Type: text/html; charset=utf-8\r\nCache-Control: no-cache", ok.Headers);

        Assert.Equal(404, WebView2ResourceResponse.FromCompletedTask(Task.FromResult<WebResourceResponse?>(null)).StatusCode);
        Assert.Equal(500, WebView2ResourceResponse.FromCompletedTask(Task.FromException<WebResourceResponse?>(new IOException())).StatusCode);
    }

    [Fact]
    public void Resource_response_reads_memory_buffers_in_place_and_streams_fully()
    {
        byte[] data = Encoding.ASCII.GetBytes("0123456789");
        var memory = new MemoryStream(data, 0, data.Length, writable: false, publiclyVisible: true) { Position = 4 };
        var slice = WebView2ResourceResponse.ReadAll(memory);
        Assert.Same(data, slice.Array);
        Assert.Equal("456789", Encoding.ASCII.GetString(slice));

        string path = Path.Combine(Path.GetTempPath(), "awaui-wv2-" + Guid.NewGuid().ToString("N") + ".js");
        byte[] large = new byte[300_000];
        new Random(7).NextBytes(large);
        File.WriteAllBytes(path, large);
        try
        {
            var handler = new StaticFolderResourceHandler(Path.GetDirectoryName(path)!);
            var task = handler.HandleAsync(new WebResourceRequest(new Uri("awaview://wv-test/" + Path.GetFileName(path))), CancellationToken.None);
            var response = WebView2ResourceResponse.FromCompletedTask(task);
            Assert.Equal(200, response.StatusCode);
            Assert.StartsWith("Content-Type: text/javascript", response.Headers);
            Assert.True(response.Body.AsSpan().SequenceEqual(large));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Request_headers_are_read_through_ICoreWebView2HttpHeadersCollectionIterator()
    {
        Assert.True(new AwAUI.WebView.Win32.Win32WebViewBackend().Capabilities.HasFlag(WebViewCapabilities.CustomSchemeRequestHeaders));

        using var fakeRequest = new FakeWebResourceRequest(
            new[]
            {
                ("Range", "bytes=2-5"),
                ("Content-Type", "application/json"),
                ("X-Multi", "a"),
                ("x-multi", "b"),
            });

        var headers = WebView2RequestHeaders.Read(fakeRequest.ComPointer);
        Assert.NotNull(headers);
        Assert.Equal("bytes=2-5", headers!["range"]);
        Assert.Equal("application/json", headers["CONTENT-TYPE"]);
        Assert.Equal("a, b", headers["X-Multi"]);
        Assert.Equal(0, fakeRequest.HeadersRefCount);
        Assert.Equal(0, fakeRequest.IteratorRefCount);

        var req = new WebResourceRequest(new Uri("app://demo/archive.pmtiles"), "GET", headers);
        Assert.Equal("bytes=2-5", req.Headers["RANGE"]);
    }

    sealed unsafe class FakeWebResourceRequest : IDisposable
    {
        readonly (string Name, string Value)[] _entries;
        readonly IntPtr _reqVtable;
        readonly IntPtr _reqObj;
        readonly IntPtr _hdrVtable;
        readonly IntPtr _hdrObj;
        readonly IntPtr _iterVtable;
        readonly IntPtr _iterObj;
        readonly GCHandle _self;
        int _index;
        public int HeadersRefCount;
        public int IteratorRefCount;

        public IntPtr ComPointer => _reqObj;

        public FakeWebResourceRequest((string Name, string Value)[] entries)
        {
            _entries = entries;
            _self = GCHandle.Alloc(this);
            IntPtr selfPtr = GCHandle.ToIntPtr(_self);

            _reqVtable = Marshal.AllocHGlobal(IntPtr.Size * 10);
            for (int i = 0; i < 10; i++) Marshal.WriteIntPtr(_reqVtable, i * IntPtr.Size, IntPtr.Zero);
            Marshal.WriteIntPtr(_reqVtable, WebView2VtableSlots.WebResourceRequest_get_Headers * IntPtr.Size,
                (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&ReqGetHeaders);
            _reqObj = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(_reqObj, 0, _reqVtable);
            Marshal.WriteIntPtr(_reqObj, IntPtr.Size, selfPtr);

            _hdrVtable = Marshal.AllocHGlobal(IntPtr.Size * 9);
            for (int i = 0; i < 9; i++) Marshal.WriteIntPtr(_hdrVtable, i * IntPtr.Size, IntPtr.Zero);
            Marshal.WriteIntPtr(_hdrVtable, 2 * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&HdrRelease);
            Marshal.WriteIntPtr(_hdrVtable, WebView2VtableSlots.HttpRequestHeaders_GetIterator * IntPtr.Size,
                (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&HdrGetIterator);
            _hdrObj = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(_hdrObj, 0, _hdrVtable);
            Marshal.WriteIntPtr(_hdrObj, IntPtr.Size, selfPtr);

            _iterVtable = Marshal.AllocHGlobal(IntPtr.Size * 6);
            for (int i = 0; i < 6; i++) Marshal.WriteIntPtr(_iterVtable, i * IntPtr.Size, IntPtr.Zero);
            Marshal.WriteIntPtr(_iterVtable, 2 * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&IterRelease);
            Marshal.WriteIntPtr(_iterVtable, WebView2VtableSlots.HttpHeadersIterator_GetCurrentHeader * IntPtr.Size,
                (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, IntPtr*, int>)&IterGetCurrent);
            Marshal.WriteIntPtr(_iterVtable, WebView2VtableSlots.HttpHeadersIterator_get_HasCurrentHeader * IntPtr.Size,
                (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&IterHasCurrent);
            Marshal.WriteIntPtr(_iterVtable, WebView2VtableSlots.HttpHeadersIterator_MoveNext * IntPtr.Size,
                (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&IterMoveNext);
            _iterObj = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(_iterObj, 0, _iterVtable);
            Marshal.WriteIntPtr(_iterObj, IntPtr.Size, selfPtr);
        }

        static FakeWebResourceRequest Self(IntPtr obj) => (FakeWebResourceRequest)GCHandle.FromIntPtr(Marshal.ReadIntPtr(obj, IntPtr.Size)).Target!;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static int ReqGetHeaders(IntPtr self, IntPtr* outHeaders)
        {
            var s = Self(self);
            s.HeadersRefCount++;
            *outHeaders = s._hdrObj;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static uint HdrRelease(IntPtr self) => (uint)Math.Max(0, --Self(self).HeadersRefCount);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static int HdrGetIterator(IntPtr self, IntPtr* outIter)
        {
            var s = Self(self);
            s.IteratorRefCount++;
            s._index = 0;
            *outIter = s._iterObj;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static uint IterRelease(IntPtr self) => (uint)Math.Max(0, --Self(self).IteratorRefCount);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static int IterHasCurrent(IntPtr self, int* hasCurrent)
        {
            var s = Self(self);
            *hasCurrent = s._index < s._entries.Length ? 1 : 0;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static int IterGetCurrent(IntPtr self, IntPtr* outName, IntPtr* outValue)
        {
            var s = Self(self);
            var (name, value) = s._entries[s._index];
            *outName = Marshal.StringToCoTaskMemUni(name);
            *outValue = Marshal.StringToCoTaskMemUni(value);
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static int IterMoveNext(IntPtr self, int* hasNext)
        {
            var s = Self(self);
            s._index++;
            *hasNext = s._index < s._entries.Length ? 1 : 0;
            return 0;
        }

        public void Dispose()
        {
            Marshal.FreeHGlobal(_iterObj);
            Marshal.FreeHGlobal(_iterVtable);
            Marshal.FreeHGlobal(_hdrObj);
            Marshal.FreeHGlobal(_hdrVtable);
            Marshal.FreeHGlobal(_reqObj);
            Marshal.FreeHGlobal(_reqVtable);
            if (_self.IsAllocated) _self.Free();
        }
    }

    [Fact]
    public void Win32_backend_advertises_phase2_capabilities_and_vtable_slots()
    {
        var caps = new AwAUI.WebView.Win32.Win32WebViewBackend().Capabilities;
        Assert.True(caps.HasFlag(WebViewCapabilities.CustomSchemeRequestHeaders));
        Assert.True(caps.HasFlag(WebViewCapabilities.CustomSchemeRequestBody));
        Assert.True(caps.HasFlag(WebViewCapabilities.CustomSchemeStreamingResponse));
        Assert.Equal(7, WebView2VtableSlots.WebResourceRequest_get_Content);
        Assert.Equal(3, WebView2VtableSlots.IStream_Read);
        Assert.Equal(5, WebView2VtableSlots.IStream_Seek);
        Assert.Equal(12, WebView2VtableSlots.IStream_Stat);
    }

    [Fact]
    public void Request_headers_ReadEntries_preserves_multi_value_headers_and_commas()
    {
        using var fakeRequest = new FakeWebResourceRequest(
            new[]
            {
                ("Accept", "text/html, application/xhtml+xml"),
                ("X-Multi", "a, b"),
                ("x-multi", "c"),
            });

        var entries = WebView2RequestHeaders.ReadEntries(fakeRequest.ComPointer);
        Assert.NotNull(entries);
        var req = new WebResourceRequest(new Uri("app://demo/test"), "GET", entries);
        Assert.Equal(new[] { "text/html, application/xhtml+xml" }, req.GetHeaderValues("accept"));
        Assert.Equal(new[] { "a, b", "c" }, req.GetHeaderValues("X-MULTI"));
        Assert.Equal("a, b, c", req.Headers["X-Multi"]);
        Assert.Equal(0, fakeRequest.HeadersRefCount);
        Assert.Equal(0, fakeRequest.IteratorRefCount);
    }

    [Fact]
    public void Resource_response_BuildHeaders_emits_separate_lines_for_AppendHeader()
    {
        using var resp = WebResourceResponse.FromText("ok", "application/json");
        resp.AppendHeader("Set-Cookie", "a=1; Path=/");
        resp.AppendHeader("Set-Cookie", "b=2; HttpOnly");
        resp.Headers["Cache-Control"] = "no-cache";
        resp.AppendHeader("X-Bad", "evil\r\nInjected: 1");

        string headerBlock = WebView2ResourceResponse.BuildHeaders(resp);
        Assert.Equal(
            "Content-Type: application/json\r\nSet-Cookie: a=1; Path=/\r\nSet-Cookie: b=2; HttpOnly\r\nCache-Control: no-cache",
            headerBlock);
    }

    [Fact]
    public void Request_body_reads_json_binary_with_nul_empty_and_error_from_COM_IStream()
    {
        // 1. JSON body
        byte[] json = Encoding.UTF8.GetBytes("{\"op\":\"save\",\"text\":\"你好\"}");
        using (var fakeJson = new FakeBodyWebResourceRequest(json, chunkLimit: 7))
        {
            var (content, length) = WebView2RequestBody.Read(fakeJson.ComPointer);
            Assert.NotNull(content);
            Assert.Equal(json.Length, length);
            using var ms = new MemoryStream();
            content!.CopyTo(ms);
            Assert.Equal(json, ms.ToArray());
            Assert.Equal(0, fakeJson.StreamRefCount);
        }

        // 2. Binary body with embedded zero bytes across multiple chunks
        byte[] binary = [0x00, 0xDE, 0xAD, 0x00, 0x00, 0xBE, 0xEF, 0x00];
        using (var fakeBin = new FakeBodyWebResourceRequest(binary, chunkLimit: 3))
        {
            var (content, length) = WebView2RequestBody.Read(fakeBin.ComPointer);
            Assert.NotNull(content);
            Assert.Equal(binary.Length, length);
            using var ms = new MemoryStream();
            content!.CopyTo(ms);
            Assert.Equal(binary, ms.ToArray());
            Assert.Equal(0, fakeBin.StreamRefCount);
        }

        // 3. Null IStream* -> known empty body (Stream.Null, 0)
        using (var fakeEmpty = new FakeBodyWebResourceRequest(null, hr: 0))
        {
            var (content, length) = WebView2RequestBody.Read(fakeEmpty.ComPointer);
            Assert.Same(Stream.Null, content);
            Assert.Equal(0, length);
        }

        // 4. Failed get_Content HRESULT -> unavailable (null, null)
        using (var fakeFail = new FakeBodyWebResourceRequest(null, hr: WebView2Com.E_FAIL))
        {
            var (content, length) = WebView2RequestBody.Read(fakeFail.ComPointer);
            Assert.Null(content);
            Assert.Null(length);
        }
    }

    [Fact]
    public void Managed_IStream_enforces_exact_length_premature_eof_cancellation_and_single_dispose()
    {
        // 1. Exact bounded read from mid-stream without reading past contentLength
        byte[] full = Encoding.ASCII.GetBytes("AA0123456789BB");
        var tracking = new WebResourceHandlerPhase2Tests.TrackingStream(full) { Position = 2 };
        var resp = WebResourceResponse.FromStream(tracking, 10);
        var comStream = new WebView2ManagedIStream(resp);
        IntPtr ptr = comStream.ComPointer;

        // QI supports IUnknown, ISequentialStream, IStream, IAgileObject and rejects unknown IID
        Assert.Equal(WebView2Com.S_OK, QueryInterface(ptr, WebView2Guids.IStream, out IntPtr qiStream));
        Assert.Equal(ptr, qiStream);
        Release(qiStream);
        Assert.Equal(WebView2Com.S_OK, QueryInterface(ptr, WebView2Guids.ISequentialStream, out IntPtr qiSeq));
        Release(qiSeq);
        Assert.Equal(WebView2Com.S_OK, QueryInterface(ptr, WebView2Guids.IAgileObject, out IntPtr qiAgile));
        Release(qiAgile);
        Assert.Equal(WebView2Com.E_NOINTERFACE, QueryInterface(ptr, Guid.NewGuid(), out _));

        // Stat reports exact bounded length
        STATSTG stat = default;
        var statFn = (delegate* unmanaged[Stdcall]<IntPtr, STATSTG*, uint, int>)WebView2Com.GetVtableSlot(ptr, WebView2VtableSlots.IStream_Stat);
        Assert.Equal(WebView2Com.S_OK, statFn(ptr, &stat, 1));
        Assert.Equal(2u, stat.type);
        Assert.Equal(10UL, stat.cbSize);

        // Read in chunks of 4 bytes -> 4, 4, 2 (S_FALSE), 0 (S_FALSE)
        var readFn = (delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)WebView2Com.GetVtableSlot(ptr, WebView2VtableSlots.IStream_Read);
        var collected = new MemoryStream();
        var chunk = new byte[4];
        fixed (byte* pChunk = chunk)
        {
            uint cbRead = 0;
            Assert.Equal(WebView2Com.S_OK, readFn(ptr, pChunk, 4, &cbRead));
            Assert.Equal(4u, cbRead);
            collected.Write(chunk, 0, (int)cbRead);

            Assert.Equal(WebView2Com.S_OK, readFn(ptr, pChunk, 4, &cbRead));
            Assert.Equal(4u, cbRead);
            collected.Write(chunk, 0, (int)cbRead);

            Assert.Equal(WebView2Com.S_FALSE, readFn(ptr, pChunk, 4, &cbRead));
            Assert.Equal(2u, cbRead);
            collected.Write(chunk, 0, (int)cbRead);

            Assert.Equal(WebView2Com.S_FALSE, readFn(ptr, pChunk, 4, &cbRead));
            Assert.Equal(0u, cbRead);
        }
        Assert.Equal("0123456789", Encoding.ASCII.GetString(collected.ToArray()));
        Assert.Equal(12, tracking.Position);
        Assert.Equal(0, tracking.DisposeCount);

        // Release to 0 disposes underlying stream exactly once
        Assert.Equal(0u, Release(ptr));
        Assert.Equal(1, tracking.DisposeCount);
        resp.Dispose();
        Assert.Equal(1, tracking.DisposeCount);

        // 2. Premature EOF returns STG_E_READFAULT and disposes once on Release
        var shortStream = new WebResourceHandlerPhase2Tests.TrackingStream([1, 2, 3]);
        var shortResp = WebResourceResponse.FromStream(shortStream, 10);
        var shortCom = new WebView2ManagedIStream(shortResp);
        fixed (byte* pChunk = chunk)
        {
            uint cbRead = 99;
            int hr = readFn(shortCom.ComPointer, pChunk, 4, &cbRead);
            Assert.Equal(WebView2Com.STG_E_READFAULT, hr);
            Assert.Equal(0u, cbRead);
        }
        Assert.Equal(0u, Release(shortCom.ComPointer));
        Assert.Equal(1, shortStream.DisposeCount);

        // 3. Cancellation returns E_ABORT and disposes once on Release
        using var cts = new CancellationTokenSource();
        var cancelStream = new WebResourceHandlerPhase2Tests.TrackingStream([1, 2, 3, 4, 5]);
        var cancelResp = WebResourceResponse.FromStream(cancelStream, 5);
        var cancelCom = new WebView2ManagedIStream(cancelResp, cts.Token);
        cts.Cancel();
        fixed (byte* pChunk = chunk)
        {
            uint cbRead = 0;
            Assert.Equal(WebView2Com.E_ABORT, readFn(cancelCom.ComPointer, pChunk, 4, &cbRead));
        }
        Assert.Equal(0u, Release(cancelCom.ComPointer));
        Assert.Equal(1, cancelStream.DisposeCount);

        // 4. Unknown-length non-seekable stream: Stat returns E_NOTIMPL, reads to EOF, disposes once
        var unknownStream = new WebResourceHandlerPhase2Tests.NonSeekableStream(Encoding.ASCII.GetBytes("abc"));
        var unknownResp = new WebResourceResponse(unknownStream);
        var unknownCom = new WebView2ManagedIStream(unknownResp);
        Assert.Equal(WebView2Com.E_NOTIMPL, statFn(unknownCom.ComPointer, &stat, 1));
        fixed (byte* pChunk = chunk)
        {
            uint cbRead = 0;
            Assert.Equal(WebView2Com.S_FALSE, readFn(unknownCom.ComPointer, pChunk, 4, &cbRead));
            Assert.Equal(3u, cbRead);
            Assert.Equal("abc", Encoding.ASCII.GetString(chunk, 0, 3));
        }
        Assert.Equal(0u, Release(unknownCom.ComPointer));
        Assert.Equal(1, unknownStream.DisposeCount);
    }

    [Fact]
    public async Task Deferred_streaming_resolution_auto_disposes_late_response_when_cancelled()
    {
        var tcs = new TaskCompletionSource<WebResourceResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();

        var resolveTask = WebView2ResourceResponse.ResolveForStreamingAsync(tcs.Task, cts.Token);
        cts.Cancel();

        var lateStream = new WebResourceHandlerPhase2Tests.TrackingStream(Encoding.UTF8.GetBytes("late-win32"));
        tcs.SetResult(WebResourceResponse.FromStream(lateStream, 10));

        var resolved = await resolveTask;
        Assert.True(resolved.IsCancelled);
        Assert.Null(resolved.Response);
        Assert.Equal(1, lateStream.DisposeCount);
    }

    sealed unsafe class FakeBodyWebResourceRequest : IDisposable
    {
        readonly byte[]? _body;
        readonly int _hr;
        readonly int _chunkLimit;
        readonly IntPtr _reqVtable;
        readonly IntPtr _reqObj;
        readonly IntPtr _stmVtable;
        readonly IntPtr _stmObj;
        readonly GCHandle _self;
        int _offset;
        public int StreamRefCount;

        public IntPtr ComPointer => _reqObj;

        public FakeBodyWebResourceRequest(byte[]? body, int hr = 0, int chunkLimit = 64 * 1024)
        {
            _body = body;
            _hr = hr;
            _chunkLimit = chunkLimit;
            _self = GCHandle.Alloc(this);
            IntPtr selfPtr = GCHandle.ToIntPtr(_self);

            _reqVtable = Marshal.AllocHGlobal(IntPtr.Size * 10);
            for (int i = 0; i < 10; i++) Marshal.WriteIntPtr(_reqVtable, i * IntPtr.Size, IntPtr.Zero);
            Marshal.WriteIntPtr(_reqVtable, WebView2VtableSlots.WebResourceRequest_get_Content * IntPtr.Size,
                (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&ReqGetContent);
            _reqObj = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(_reqObj, 0, _reqVtable);
            Marshal.WriteIntPtr(_reqObj, IntPtr.Size, selfPtr);

            _stmVtable = Marshal.AllocHGlobal(IntPtr.Size * 4);
            for (int i = 0; i < 4; i++) Marshal.WriteIntPtr(_stmVtable, i * IntPtr.Size, IntPtr.Zero);
            Marshal.WriteIntPtr(_stmVtable, 2 * IntPtr.Size, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&StmRelease);
            Marshal.WriteIntPtr(_stmVtable, WebView2VtableSlots.IStream_Read * IntPtr.Size,
                (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)&StmRead);
            _stmObj = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(_stmObj, 0, _stmVtable);
            Marshal.WriteIntPtr(_stmObj, IntPtr.Size, selfPtr);
        }

        static FakeBodyWebResourceRequest Self(IntPtr obj) =>
            (FakeBodyWebResourceRequest)GCHandle.FromIntPtr(Marshal.ReadIntPtr(obj, IntPtr.Size)).Target!;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static int ReqGetContent(IntPtr self, IntPtr* outStream)
        {
            var s = Self(self);
            if (s._hr < 0)
            {
                *outStream = IntPtr.Zero;
                return s._hr;
            }
            if (s._body is null)
            {
                *outStream = IntPtr.Zero;
                return 0;
            }
            s.StreamRefCount++;
            s._offset = 0;
            *outStream = s._stmObj;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static uint StmRelease(IntPtr self) => (uint)Math.Max(0, --Self(self).StreamRefCount);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static int StmRead(IntPtr self, byte* pv, uint cb, uint* pcbRead)
        {
            var s = Self(self);
            int remaining = s._body!.Length - s._offset;
            int toCopy = (int)Math.Min(Math.Min(remaining, s._chunkLimit), cb);
            if (toCopy > 0)
            {
                Marshal.Copy(s._body, s._offset, (IntPtr)pv, toCopy);
                s._offset += toCopy;
            }
            if (pcbRead is not null) *pcbRead = (uint)toCopy;
            return toCopy < cb ? WebView2Com.S_FALSE : WebView2Com.S_OK;
        }

        public void Dispose()
        {
            Marshal.FreeHGlobal(_stmObj);
            Marshal.FreeHGlobal(_stmVtable);
            Marshal.FreeHGlobal(_reqObj);
            Marshal.FreeHGlobal(_reqVtable);
            if (_self.IsAllocated) _self.Free();
        }
    }
}
