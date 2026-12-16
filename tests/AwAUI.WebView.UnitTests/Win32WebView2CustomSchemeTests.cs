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
}
