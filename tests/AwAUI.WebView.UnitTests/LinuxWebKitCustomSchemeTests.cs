using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.WebView.Linux;
using AwAUI.WebView.Linux.Interop;
using Xunit;

namespace AwAUI.WebView.UnitTests;

/// <summary>
/// The WebKitGTK custom scheme path: which schemes get registered with which security policy, and how a
/// <see cref="WebResourceResponse"/> is flattened for <c>WebKitURISchemeResponse</c>. No WebKitGTK needed.
/// </summary>
public sealed class LinuxWebKitCustomSchemeTests
{
    [Fact]
    public void Linux_backend_still_advertises_custom_schemes() =>
        Assert.True(new LinuxWebViewBackend().Capabilities.HasFlag(WebViewCapabilities.CustomSchemes));

    [Fact]
    public void Scheme_plan_matches_the_webview2_semantics_and_skips_builtins()
    {
        var plan = WebKitSchemeRegistration.Plan(
        [
            new CustomSchemeRegistration("awaview"),
            new CustomSchemeRegistration("AWAVIEW", isSecure: false),
            new CustomSchemeRegistration("https"),
            new CustomSchemeRegistration("blob"),
            new CustomSchemeRegistration("plain", isSecure: false, allowCors: false, allowFetch: false),
            new CustomSchemeRegistration("fetchonly", allowCors: false, allowFetch: true),
        ]);

        Assert.Equal(new[] { "awaview", "plain", "fetchonly" }, plan.Select(x => x.Scheme).ToArray());
        // First declaration wins (IsSecure → secure context; AllowCors/AllowFetch → CORS-enabled for module scripts and fetch).
        Assert.Equal(new WebKitSchemeRegistration("awaview", Secure: true, CorsEnabled: true), plan[0]);
        Assert.Equal(new WebKitSchemeRegistration("plain", Secure: false, CorsEnabled: false), plan[1]);
        Assert.Equal(new WebKitSchemeRegistration("fetchonly", Secure: true, CorsEnabled: true), plan[2]);
    }

    [Fact]
    public void Scheme_response_keeps_status_content_type_and_drops_unsafe_headers()
    {
        var html = WebResourceResponse.FromText("<p>x</p>", "text/html; charset=utf-8");
        html.Headers["Cache-Control"] = "no-cache";
        html.Headers["X-Bad"] = "a\r\nSet-Cookie: x=1";
        html.Headers["Content-Type"] = "text/plain";
        var ok = WebKitSchemeResponse.From(html);
        Assert.True(ok.IsSuccess);
        Assert.Equal(200, ok.StatusCode);
        Assert.Equal("OK", ok.ReasonPhrase);
        Assert.Equal("text/html; charset=utf-8", ok.ContentType);
        var header = Assert.Single(ok.Headers);
        Assert.Equal("Cache-Control", header.Key);
        Assert.Equal("<p>x</p>", Encoding.UTF8.GetString(ok.Body));

        var forbidden = WebKitSchemeResponse.FromCompletedTask(
            Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText("Forbidden", statusCode: 403)));
        Assert.False(forbidden.IsSuccess);
        Assert.Equal(403, forbidden.StatusCode);
        Assert.Equal("Forbidden", forbidden.ReasonPhrase);

        Assert.Equal(404, WebKitSchemeResponse.FromCompletedTask(Task.FromResult<WebResourceResponse?>(null)).StatusCode);
        Assert.Equal(500, WebKitSchemeResponse.FromCompletedTask(Task.FromException<WebResourceResponse?>(new IOException())).StatusCode);
    }

    [Fact]
    public void Scheme_response_reads_static_folder_files_fully()
    {
        var root = Directory.CreateTempSubdirectory("awaui-webkit-scheme-");
        try
        {
            byte[] large = new byte[200_000];
            new Random(11).NextBytes(large);
            File.WriteAllBytes(Path.Combine(root.FullName, "index.js"), large);
            var handler = new StaticFolderResourceHandler(root.FullName);
            var response = WebKitSchemeResponse.FromCompletedTask(
                handler.HandleAsync(new WebResourceRequest(new Uri("awaview://wv-test/index.js")), CancellationToken.None));
            Assert.Equal(200, response.StatusCode);
            Assert.StartsWith("text/javascript", response.ContentType);
            Assert.True(response.Body.AsSpan().SequenceEqual(large));

            byte[] data = Encoding.ASCII.GetBytes("abcdef");
            var memory = new MemoryStream(data, 0, data.Length, writable: false, publiclyVisible: true) { Position = 2 };
            var slice = WebKitSchemeResponse.ReadAll(memory);
            Assert.Same(data, slice.Array);
            Assert.Equal("cdef", Encoding.ASCII.GetString(slice));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Uri_scheme_support_is_reported_unavailable_until_webkit_is_loaded()
    {
        // On macOS/Windows nothing is dlopen'ed, so the backend must not claim it can serve schemes.
        if (!OperatingSystem.IsLinux())
        {
            Assert.False(WebKitGtkNative.SupportsUriSchemes);
            Assert.False(WebKitGtkNative.SupportsUriSchemeResponses);
            Assert.False(WebKitGtkNative.SupportsUriSchemeRequestHeaders);
            Assert.False(WebKitGtkNative.SupportsUriSchemeRequestBody);
            Assert.False(WebKitGtkNative.SupportsUriSchemeStreamingResponse);
        }
    }

    [Fact]
    public void Request_headers_collect_case_insensitively_and_merge_duplicates()
    {
        var headers = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        WebKitUriSchemeBridge.CollectRequestHeader(headers, "Range", "bytes=2-5");
        WebKitUriSchemeBridge.CollectRequestHeader(headers, "If-None-Match", "\"abc\"");
        WebKitUriSchemeBridge.CollectRequestHeader(headers, "X-Test", "one");
        WebKitUriSchemeBridge.CollectRequestHeader(headers, "x-test", "two");
        WebKitUriSchemeBridge.CollectRequestHeader(headers, "", "ignored");

        var request = new WebResourceRequest(new Uri("app://demo/probe"), "GET", headers);
        Assert.Equal(3, request.Headers.Count);
        Assert.Equal("bytes=2-5", request.Headers["range"]);
        Assert.Equal("\"abc\"", request.Headers["IF-NONE-MATCH"]);
        Assert.Equal("one, two", request.Headers["X-Test"]);

        // Passing a case-sensitive dictionary still yields case-insensitive lookup on WebResourceRequest.Headers.
        var caseSensitive = new System.Collections.Generic.Dictionary<string, string> { ["Range"] = "bytes=0-1" };
        var normalized = new WebResourceRequest(new Uri("app://demo/probe"), "GET", caseSensitive);
        Assert.Equal("bytes=0-1", normalized.Headers["range"]);
    }

    [Fact]
    public void Request_and_response_multi_value_headers_preserve_order_for_libsoup()
    {
        var reqEntries = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>();
        WebKitUriSchemeBridge.CollectRequestHeaderEntry(reqEntries, "Accept", "text/html, application/json");
        WebKitUriSchemeBridge.CollectRequestHeaderEntry(reqEntries, "X-Multi", "a, b");
        WebKitUriSchemeBridge.CollectRequestHeaderEntry(reqEntries, "x-multi", "c");
        WebKitUriSchemeBridge.CollectRequestHeaderEntry(reqEntries, "", "ignored");

        var req = new WebResourceRequest(new Uri("app://demo/probe"), "GET", reqEntries);
        Assert.Equal(new[] { "text/html, application/json" }, req.GetHeaderValues("accept"));
        Assert.Equal(new[] { "a, b", "c" }, req.GetHeaderValues("X-Multi"));

        using var resp = WebResourceResponse.FromText("ok", "text/html; charset=utf-8");
        resp.AppendHeader("Set-Cookie", "a=1; Path=/");
        resp.AppendHeader("Set-Cookie", "b=2; HttpOnly");
        resp.Headers["Cache-Control"] = "no-store";
        resp.AppendHeader("X-Inject", "bad\r\nEvil: 1");

        var filtered = WebKitSchemeResponse.FilterHeaders(resp);
        Assert.Equal(3, filtered.Count);
        Assert.Equal("Set-Cookie", filtered[0].Key);
        Assert.Equal("a=1; Path=/", filtered[0].Value);
        Assert.Equal("Set-Cookie", filtered[1].Key);
        Assert.Equal("b=2; HttpOnly", filtered[1].Value);
        Assert.Equal("Cache-Control", filtered[2].Key);
        Assert.Equal("no-store", filtered[2].Value);
    }

    [Fact]
    public void Buffered_scheme_response_enforces_FromStream_length_and_premature_eof()
    {
        var mid = new WebResourceHandlerPhase2Tests.TrackingStream(Encoding.ASCII.GetBytes("0123456789")) { Position = 3 };
        var ok = WebKitSchemeResponse.From(WebResourceResponse.FromStream(mid, 4, "text/plain"));
        Assert.Equal(200, ok.StatusCode);
        Assert.Equal("3456", Encoding.ASCII.GetString(ok.Body));
        Assert.Equal(7, mid.Position);
        Assert.Equal(1, mid.DisposeCount);

        var shortStream = new WebResourceHandlerPhase2Tests.TrackingStream(Encoding.ASCII.GetBytes("ab"));
        var fail = WebKitSchemeResponse.From(WebResourceResponse.FromStream(shortStream, 10, "text/plain"));
        Assert.Equal(500, fail.StatusCode);
        Assert.Equal(1, shortStream.DisposeCount);
    }

    [Fact]
    public void Managed_GInputStream_state_enforces_exact_length_premature_eof_cancellation_and_single_dispose()
    {
        // 1. Exact bounded streaming read from mid-stream
        var tracking = new WebResourceHandlerPhase2Tests.TrackingStream(Encoding.ASCII.GetBytes("XXabcdefYY")) { Position = 2 };
        var state = new WebKitManagedInputStreamState(WebResourceResponse.FromStream(tracking, 6));
        Assert.Equal(6, state.WebKitStreamLength);

        var dst = new byte[4];
        Assert.Equal((nint)4, state.Read(dst, nativeCancelled: false, out var err1));
        Assert.Null(err1);
        Assert.Equal("abcd", Encoding.ASCII.GetString(dst, 0, 4));

        Assert.Equal((nint)2, state.Read(dst, nativeCancelled: false, out var err2));
        Assert.Null(err2);
        Assert.Equal("ef", Encoding.ASCII.GetString(dst, 0, 2));

        Assert.Equal((nint)0, state.Read(dst, nativeCancelled: false, out var err3));
        Assert.Null(err3);
        Assert.Equal(8, tracking.Position);

        state.Close();
        state.Dispose();
        Assert.Equal(1, tracking.DisposeCount);

        // 2. Premature EOF reports error and disposes once
        var shortStream = new WebResourceHandlerPhase2Tests.TrackingStream([1, 2]);
        using (var shortState = new WebKitManagedInputStreamState(WebResourceResponse.FromStream(shortStream, 5)))
        {
            Assert.Equal((nint)2, shortState.Read(dst, nativeCancelled: false, out _));
            Assert.Equal((nint)(-1), shortState.Read(dst, nativeCancelled: false, out var eofErr));
            Assert.NotNull(eofErr);
        }
        Assert.Equal(1, shortStream.DisposeCount);

        // 3. Managed and native cancellation
        using var cts = new CancellationTokenSource();
        var cancelStream = new WebResourceHandlerPhase2Tests.TrackingStream([1, 2, 3, 4]);
        using (var cancelState = new WebKitManagedInputStreamState(WebResourceResponse.FromStream(cancelStream, 4), cts.Token))
        {
            Assert.Equal((nint)(-1), cancelState.Read(dst, nativeCancelled: true, out var nativeErr));
            Assert.NotNull(nativeErr);
            cts.Cancel();
            Assert.Equal((nint)(-1), cancelState.Read(dst, nativeCancelled: false, out var managedErr));
            Assert.NotNull(managedErr);
        }
        Assert.Equal(1, cancelStream.DisposeCount);

        // 4. Unknown non-seekable stream reports -1 length to WebKit
        var unknown = new WebResourceHandlerPhase2Tests.NonSeekableStream([7, 8]);
        using (var unknownState = new WebKitManagedInputStreamState(new WebResourceResponse(unknown)))
        {
            Assert.Equal(-1, unknownState.WebKitStreamLength);
            Assert.Equal((nint)2, unknownState.Read(dst, nativeCancelled: false, out _));
            Assert.Equal((nint)0, unknownState.Read(dst, nativeCancelled: false, out _));
        }
        Assert.Equal(1, unknown.DisposeCount);
    }

    [Fact]
    public async Task Linux_async_resolution_auto_disposes_late_response_when_cancelled()
    {
        var tcs = new TaskCompletionSource<WebResourceResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();

        var pending = WebKitUriSchemeBridge.ResolvePendingAsync(IntPtr.Zero, tcs.Task, cts.Token, useStreamingOverride: true);
        cts.Cancel();

        var lateStream = new WebResourceHandlerPhase2Tests.TrackingStream(Encoding.UTF8.GetBytes("late-linux"));
        tcs.SetResult(WebResourceResponse.FromStream(lateStream, 10));

        var finish = await pending;
        Assert.True(finish.IsCancelled);
        Assert.Null(finish.StreamingResponse);
        Assert.Null(finish.BufferedResponse);
        Assert.Equal(1, lateStream.DisposeCount);
    }

    [Fact]
    public async Task Managed_input_stream_disposes_once_after_in_flight_read_when_cancelled_without_glib_close()
    {
        using var cts = new CancellationTokenSource();
        using var readEntered = new ManualResetEventSlim(false);
        using var allowReadToExit = new ManualResetEventSlim(false);
        var slowStream = new BlockingReadStream(readEntered, allowReadToExit);
        var state = new WebKitManagedInputStreamState(WebResourceResponse.FromStream(slowStream, 1024), cts.Token);

        var readTask = Task.Run(() =>
        {
            var buf = new byte[64];
            return state.Read(buf, nativeCancelled: false, out _);
        });

        Assert.True(readEntered.Wait(TimeSpan.FromSeconds(5)));

        // Cancel on caller thread while Read is in-flight: must not block and must not dispose before Read exits.
        cts.Cancel();
        Assert.Equal(0, slowStream.DisposeCount);

        // Subsequent reads after cancel must be rejected immediately without touching the underlying stream.
        Assert.Equal((nint)(-1), state.Read(new byte[16], nativeCancelled: false, out _));

        // Let the in-flight Read finish: response must be disposed immediately (without waiting for GLib OnClose/OnDestroyState).
        allowReadToExit.Set();
        Assert.Equal((nint)8, await readTask);
        Assert.Equal(1, slowStream.DisposeCount);

        // Later native Close/Dispose must be idempotent and never double-dispose.
        state.Close();
        state.Dispose();
        Assert.Equal(1, slowStream.DisposeCount);
    }

    [Fact]
    public void Managed_input_stream_handles_pre_cancelled_token_and_swallows_dispose_exceptions()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var throwingStream = new ThrowingDisposeStream([1, 2, 3, 4, 5]);
        using var state = new WebKitManagedInputStreamState(new WebResourceResponse(throwingStream), cts.Token);
        Assert.Equal(5, state.WebKitStreamLength);
        Assert.Equal(1, throwingStream.DisposeCount);
        Assert.Equal((nint)(-1), state.Read(new byte[8], nativeCancelled: false, out _));
        state.Close();
        Assert.Equal(1, throwingStream.DisposeCount);
    }

    sealed class ThrowingDisposeStream : MemoryStream
    {
        int _disposeCount;
        public int DisposeCount => Volatile.Read(ref _disposeCount);
        public ThrowingDisposeStream(byte[] buffer) : base(buffer) { }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Interlocked.Increment(ref _disposeCount);
            base.Dispose(disposing);
            throw new IOException("dispose boom");
        }
    }

    sealed class BlockingReadStream : Stream
    {
        readonly ManualResetEventSlim _entered;
        readonly ManualResetEventSlim _release;
        int _disposeCount;
        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public BlockingReadStream(ManualResetEventSlim entered, ManualResetEventSlim release)
        {
            _entered = entered;
            _release = release;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            _entered.Set();
            _release.Wait(TimeSpan.FromSeconds(5));
            int n = Math.Min(8, count);
            for (int i = 0; i < n; i++) buffer[offset + i] = (byte)(i + 1);
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Interlocked.Increment(ref _disposeCount);
            base.Dispose(disposing);
        }
    }
}
