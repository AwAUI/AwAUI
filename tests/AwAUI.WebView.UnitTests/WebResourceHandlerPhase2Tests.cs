using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using Xunit;

namespace AwAUI.WebView.UnitTests;

public sealed class WebResourceHandlerPhase2Tests
{
    [Fact]
    public void Request_GetHeaderValues_preserves_order_and_does_not_split_commas()
    {
        var entries = new List<KeyValuePair<string, string>>
        {
            new("Accept", "text/html, application/xhtml+xml;q=0.9"),
            new("X-Tag", "first, with, commas"),
            new("x-tag", "second"),
            new("X-TAG", "third"),
            new("", "ignored"),
        };

        var request = new WebResourceRequest(new Uri("app://demo/api"), "POST", entries, isMainFrame: false);

        Assert.Equal(new[] { "text/html, application/xhtml+xml;q=0.9" }, request.GetHeaderValues("accept"));
        Assert.Equal(new[] { "first, with, commas", "second", "third" }, request.GetHeaderValues("X-Tag"));
        Assert.Equal(new[] { "first, with, commas", "second", "third" }, request.GetHeaderValues("x-TAG"));
        Assert.Empty(request.GetHeaderValues("X-Missing"));
        Assert.Empty(request.GetHeaderValues(""));
        Assert.Empty(request.GetHeaderValues(null!));

        // Backward-compatible dictionary view folds duplicates with ", ".
        Assert.Equal("text/html, application/xhtml+xml;q=0.9", request.Headers["ACCEPT"]);
        Assert.Equal("first, with, commas, second, third", request.Headers["x-tag"]);
    }

    [Fact]
    public void WriteDispatchCall_matches_BuildDispatchCall_for_edge_cases_and_is_zero_allocation()
    {
        string[] cases =
        [
            "",
            "plain-ascii-32-bytes-0123456789!",
            "{\"ok\":1,\"text\":\"a\\\"b\\\\c</script>\"}",
            "中文与🚀emoji\r\nline2\u2028sep\u2029end\0nul\u0001ctrl",
            new string('x', 4096) + "\"\n\0" + new string('y', 128),
        ];

        foreach (string msg in cases)
        {
            string expected = WebViewBridgeProtocol.BuildDispatchCall(msg);
            int len = WebViewBridgeProtocol.GetDispatchCallLength(msg);
            Assert.Equal(expected.Length, len);

            char[] buf = new char[len + 1];
            Assert.False(WebViewBridgeProtocol.TryWriteDispatchCall(msg, buf.AsSpan(0, Math.Max(0, len - 1)), out int required));
            Assert.Equal(len, required);
            Assert.True(WebViewBridgeProtocol.TryWriteDispatchCall(msg, buf, out int tryWritten));
            Assert.Equal(len, tryWritten);
            Assert.Equal(expected, new string(buf, 0, tryWritten));

            int fastWritten = WebViewBridgeProtocol.WriteDispatchCall(msg, required, buf);
            Assert.Equal(len, fastWritten);
            Assert.Equal(expected, new string(buf, 0, fastWritten));
        }

        // Warmup then measure managed heap allocations for both small (stack) and 4 KiB (ArrayPool) messages.
        string smallMsg = "00000001{\"ok\":1}{\"ok\":1}{\"ok\":1}";
        string largeMsg = new string('a', 4096);
        Span<char> stackBuf = stackalloc char[512];

        for (int i = 0; i < 16; i++)
        {
            Assert.True(WebViewBridgeProtocol.TryWriteDispatchCall(smallMsg, stackBuf.Slice(0, 511), out _));
            Assert.False(WebViewBridgeProtocol.TryWriteDispatchCall(largeMsg, stackBuf.Slice(0, 511), out int bigLen));
            char[] rented = System.Buffers.ArrayPool<char>.Shared.Rent(bigLen + 1);
            _ = WebViewBridgeProtocol.WriteDispatchCall(largeMsg, bigLen, rented);
            System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 256; i++)
        {
            Assert.True(WebViewBridgeProtocol.TryWriteDispatchCall(smallMsg, stackBuf.Slice(0, 511), out int n));
            stackBuf[n] = '\0';
        }
        for (int i = 0; i < 64; i++)
        {
            Assert.False(WebViewBridgeProtocol.TryWriteDispatchCall(largeMsg, stackBuf.Slice(0, 511), out int bigLen));
            char[] rented = System.Buffers.ArrayPool<char>.Shared.Rent(bigLen + 1);
            int n = WebViewBridgeProtocol.WriteDispatchCall(largeMsg, bigLen, rented);
            rented[n] = '\0';
            System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Request_legacy_dictionary_constructor_keeps_backward_compatibility_and_no_comma_split()
    {
        var dict = new Dictionary<string, string>
        {
            ["Accept"] = "application/json, text/plain",
            ["Range"] = "bytes=0-15",
        };
        var request = new WebResourceRequest(new Uri("app://demo/data"), "GET", dict, isMainFrame: true);

        Assert.Equal("GET", request.Method);
        Assert.True(request.IsMainFrame);
        Assert.Null(request.Content);
        Assert.Null(request.ContentLength);
        Assert.Equal("application/json, text/plain", request.Headers["accept"]);
        Assert.Equal(new[] { "application/json, text/plain" }, request.GetHeaderValues("ACCEPT"));
        Assert.Equal(new[] { "bytes=0-15" }, request.GetHeaderValues("range"));
    }

    [Fact]
    public void Request_body_distinguishes_null_empty_json_binary_with_nul_and_unknown_length()
    {
        var uri = new Uri("app://demo/upload");

        // 1. Unavailable body (null)
        var unavailable = new WebResourceRequest(uri, "POST", (IEnumerable<KeyValuePair<string, string>>?)null, false, content: null, contentLength: null);
        Assert.Null(unavailable.Content);
        Assert.Null(unavailable.ContentLength);

        // 2. Known empty body (Stream.Null)
        var empty = new WebResourceRequest(uri, "POST", null, false, content: Stream.Null, contentLength: 0);
        Assert.Same(Stream.Null, empty.Content);
        Assert.Equal(0, empty.ContentLength);

        // 3. JSON body
        byte[] jsonBytes = Encoding.UTF8.GetBytes("{\"hello\":\"世界\",\"n\":42}");
        using var jsonStream = new MemoryStream(jsonBytes, writable: false);
        var jsonReq = new WebResourceRequest(uri, "POST", null, false, content: jsonStream, contentLength: jsonBytes.Length);
        Assert.Equal(jsonBytes.Length, jsonReq.ContentLength);
        using (var reader = new StreamReader(jsonReq.Content!, Encoding.UTF8, leaveOpen: true))
            Assert.Equal("{\"hello\":\"世界\",\"n\":42}", reader.ReadToEnd());

        // 4. Binary body with embedded zero bytes
        byte[] binary = [0x00, 0x01, 0x00, 0xFF, 0x7F, 0x00, 0x42, 0x00];
        using var binStream = new MemoryStream(binary, writable: false);
        var binReq = new WebResourceRequest(uri, "PUT", null, false, content: binStream, contentLength: binary.Length);
        Assert.Equal(binary.Length, binReq.ContentLength);
        var readBack = new byte[binary.Length];
        Assert.Equal(binary.Length, binReq.Content!.Read(readBack, 0, readBack.Length));
        Assert.Equal(binary, readBack);

        // 5. Unknown length stream
        using var unknownLenStream = new NonSeekableStream(binary);
        var unknownReq = new WebResourceRequest(uri, "POST", null, false, content: unknownLenStream, contentLength: null);
        Assert.Same(unknownLenStream, unknownReq.Content);
        Assert.Null(unknownReq.ContentLength);

        // 6. Negative length rejected
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WebResourceRequest(uri, "POST", null, false, content: Stream.Null, contentLength: -1));
    }

    [Fact]
    public void Response_AppendHeader_preserves_multi_value_headers_and_indexer_replaces()
    {
        using var response = WebResourceResponse.FromText("ok");
        response.AppendHeader("Set-Cookie", "sid=abc; Path=/; HttpOnly");
        response.AppendHeader("set-cookie", "theme=dark; Path=/");
        response.Headers["Cache-Control"] = "no-store";

        Assert.Equal(new[] { "sid=abc; Path=/; HttpOnly", "theme=dark; Path=/" }, response.GetHeaderValues("SET-COOKIE"));
        Assert.Equal("sid=abc; Path=/; HttpOnly, theme=dark; Path=/", response.Headers["Set-Cookie"]);
        Assert.Equal(2, response.Headers.Count);
        Assert.Equal(3, response.GetAllHeaderEntries().Count);

        // Indexer assignment replaces all previous values for that header name (case-insensitive).
        response.Headers["SET-COOKIE"] = "only=one";
        Assert.Equal(new[] { "only=one" }, response.GetHeaderValues("Set-Cookie"));
        Assert.Equal("only=one", response.Headers["set-cookie"]);
        Assert.Equal(2, response.GetAllHeaderEntries().Count);

        // Appending after indexer preserves both in order.
        response.AppendHeader("Set-Cookie", "second=two");
        Assert.Equal(new[] { "only=one", "second=two" }, response.GetHeaderValues("Set-Cookie"));

        // Removing deletes all values for that header name.
        Assert.True(response.Headers.Remove("set-cookie"));
        Assert.False(response.Headers.ContainsKey("Set-Cookie"));
        Assert.Empty(response.GetHeaderValues("Set-Cookie"));
        Assert.Single(response.GetAllHeaderEntries());

        // Dictionary Add still rejects duplicate keys case-insensitively.
        Assert.Throws<ArgumentException>(() => response.Headers.Add("cache-control", "max-age=60"));
        Assert.Throws<ArgumentException>(() => response.AppendHeader("  ", "val"));
    }

    [Fact]
    public void Response_FromStream_validates_arguments_and_sets_ContentLength()
    {
        Assert.Throws<ArgumentNullException>(() => WebResourceResponse.FromStream(null!, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => WebResourceResponse.FromStream(Stream.Null, -1));
        using var writeOnly = new WriteOnlyStream();
        Assert.Throws<ArgumentException>(() => WebResourceResponse.FromStream(writeOnly, 10));

        using var tracking = new TrackingStream(Encoding.ASCII.GetBytes("hello world"));
        using var response = WebResourceResponse.FromStream(tracking, 5, "text/plain", 206, "Partial Content");
        Assert.Equal(5, response.ContentLength);
        Assert.Equal(206, response.StatusCode);
        Assert.Equal("Partial Content", response.ReasonPhrase);
        Assert.Equal("text/plain", response.ContentType);

        // FromBytes / FromText also report exact ContentLength.
        using var fromBytes = WebResourceResponse.FromBytes([1, 2, 3, 4]);
        Assert.Equal(4, fromBytes.ContentLength);
        using var legacy = new WebResourceResponse(Stream.Null);
        Assert.Null(legacy.ContentLength);
    }

    [Fact]
    public async Task BoundedResponseStream_reads_exact_length_from_current_position_and_disposes_once()
    {
        byte[] payload = Encoding.ASCII.GetBytes("0123456789ABCDEF");
        var tracking = new TrackingStream(payload) { Position = 4 };
        var response = WebResourceResponse.FromStream(tracking, 6, "application/octet-stream");

        using (var bounded = new BoundedResponseStream(response, 6))
        {
            var buf = new byte[4];
            Assert.Equal(4, await bounded.ReadAsync(buf.AsMemory(0, 4)));
            Assert.Equal("4567", Encoding.ASCII.GetString(buf));

            Assert.Equal(2, bounded.Read(buf, 0, 4));
            Assert.Equal("89", Encoding.ASCII.GetString(buf, 0, 2));

            // Subsequent reads return 0 without touching the underlying stream beyond byte 10.
            Assert.Equal(0, bounded.Read(buf, 0, 4));
            Assert.Equal(0, await bounded.ReadAsync(buf.AsMemory(0, 4)));
            Assert.Equal(10, tracking.Position);
            Assert.Equal(6, tracking.TotalBytesRead);
        }

        // Calling Dispose multiple times on response still disposes underlying stream exactly once.
        response.Dispose();
        response.Dispose();
        Assert.Equal(1, tracking.DisposeCount);
    }

    [Fact]
    public async Task BoundedResponseStream_and_helper_treat_premature_eof_as_failure_and_dispose_once()
    {
        // Sync + async premature EOF via BoundedResponseStream
        var shortSync = new TrackingStream([1, 2, 3]);
        var respSync = WebResourceResponse.FromStream(shortSync, 5);
        using (var bounded = new BoundedResponseStream(respSync, 5))
        {
            var buf = new byte[10];
            Assert.Equal(3, bounded.Read(buf, 0, buf.Length));
            Assert.Throws<EndOfStreamException>(() => bounded.Read(buf, 0, buf.Length));
        }
        Assert.Equal(1, shortSync.DisposeCount);

        var shortAsync = new TrackingStream([1, 2, 3]);
        var respAsync = WebResourceResponse.FromStream(shortAsync, 5);
        using (var bounded = new BoundedResponseStream(respAsync, 5))
        {
            var buf = new byte[10];
            Assert.Equal(3, await bounded.ReadAsync(buf.AsMemory()));
            await Assert.ThrowsAsync<EndOfStreamException>(async () =>
            {
                int n = await bounded.ReadAsync(buf.AsMemory());
                Assert.Equal(0, n);
            });
        }
        Assert.Equal(1, shortAsync.DisposeCount);

        // Zero-length stream does not invoke underlying Read at all.
        var zeroStream = new TrackingStream([9, 9, 9]);
        var zeroResp = WebResourceResponse.FromStream(zeroStream, 0);
        using (var bounded = new BoundedResponseStream(zeroResp, 0))
        {
            Assert.Equal(0, bounded.Read(new byte[4], 0, 4));
            Assert.Equal(0, zeroStream.ReadCallCount);
        }
        Assert.Equal(1, zeroStream.DisposeCount);

        // WebResourceContentHelper.ReadBody enforces exact slice and premature EOF.
        var midStream = new TrackingStream(Encoding.ASCII.GetBytes("XXhelloYY")) { Position = 2 };
        using (var midResp = WebResourceResponse.FromStream(midStream, 5))
        {
            var segment = WebResourceContentHelper.ReadBody(midResp);
            Assert.Equal("hello", Encoding.ASCII.GetString(segment));
            Assert.Equal(7, midStream.Position);
        }
        Assert.Equal(1, midStream.DisposeCount);

        var truncatedStream = new TrackingStream(Encoding.ASCII.GetBytes("abc"));
        using (var truncResp = WebResourceResponse.FromStream(truncatedStream, 10))
        {
            Assert.Throws<EndOfStreamException>(() => WebResourceContentHelper.ReadBody(truncResp));
        }
        Assert.Equal(1, truncatedStream.DisposeCount);
    }

    [Fact]
    public async Task Headless_advertises_phase2_capabilities_and_disposes_late_response_after_cancellation()
    {
        var backend = new HeadlessWebViewBackend();
        Assert.True(backend.Capabilities.HasFlag(WebViewCapabilities.CustomSchemeRequestHeaders));
        Assert.True(backend.Capabilities.HasFlag(WebViewCapabilities.CustomSchemeRequestBody));
        Assert.True(backend.Capabilities.HasFlag(WebViewCapabilities.CustomSchemeStreamingResponse));

        var platform = new HeadlessPlatform();
        var options = new WindowOptions { Size = new Size(320, 240) };
        var window = (HeadlessWindow)platform.CreateWindow(options);
        window.NativeViewHostManager.Enabled = true;
        using var host = new UIHost(window, new SoftwareRenderBackend(), new DefaultTextEngine(new FontCollection()),
            platform.Dispatcher, platform.HeadlessSettings, options);
        var controller = new WebViewController();
        var tcs = new TaskCompletionSource<WebResourceResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observedToken = default;
        var handler = new DelegateHandler((req, ct) =>
        {
            observedToken = ct;
            return tcs.Task;
        });
        controller.RegisterResourceHandler("app", handler);

        window.Show();
        host.Mount(new WebView { Controller = controller, Backend = backend });
        host.RunFrame();
        platform.RunFrame();
        var instance = Assert.Single(backend.Instances);

        // 1. Per-request cancellation: handler ignores ct and returns a late response -> auto-disposed once.
        using var reqCts = new CancellationTokenSource();
        var reqTask = instance.SimulateResourceRequestAsync(new WebResourceRequest(new Uri("app://demo/slow")), reqCts.Token);
        Assert.False(observedToken.IsCancellationRequested);
        reqCts.Cancel();
        Assert.True(observedToken.IsCancellationRequested);

        var lateStream = new TrackingStream(Encoding.UTF8.GetBytes("late"));
        tcs.SetResult(WebResourceResponse.FromStream(lateStream, 4));
        var result = await reqTask;
        Assert.Null(result);
        Assert.Equal(1, lateStream.DisposeCount);

        // 2. WebView disposal cancels in-flight request and auto-disposes late response.
        var tcs2 = new TaskCompletionSource<WebResourceResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken disposeObservedToken = default;
        controller.RegisterResourceHandler("app", new DelegateHandler((req, ct) =>
        {
            disposeObservedToken = ct;
            return tcs2.Task;
        }));
        var reqTask2 = instance.SimulateResourceRequestAsync(new WebResourceRequest(new Uri("app://demo/on-dispose")));
        Assert.False(disposeObservedToken.IsCancellationRequested);

        controller.Dispose();
        Assert.True(disposeObservedToken.IsCancellationRequested);

        var lateStream2 = new TrackingStream(Encoding.UTF8.GetBytes("after-dispose"));
        tcs2.SetResult(WebResourceResponse.FromStream(lateStream2, 13));
        var result2 = await reqTask2;
        Assert.Null(result2);
        Assert.Equal(1, lateStream2.DisposeCount);
    }

    sealed class DelegateHandler : WebResourceHandler
    {
        readonly Func<WebResourceRequest, CancellationToken, Task<WebResourceResponse?>> _fn;
        public DelegateHandler(Func<WebResourceRequest, CancellationToken, Task<WebResourceResponse?>> fn) => _fn = fn;
        public override Task<WebResourceResponse?> HandleAsync(WebResourceRequest request, CancellationToken ct) => _fn(request, ct);
    }

    internal sealed class TrackingStream : Stream
    {
        readonly byte[] _data;
        int _pos;
        public int DisposeCount { get; private set; }
        public int ReadCallCount { get; private set; }
        public long TotalBytesRead { get; private set; }

        public TrackingStream(byte[] data) => _data = data;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position
        {
            get => _pos;
            set => _pos = (int)value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCallCount++;
            int avail = Math.Max(0, _data.Length - _pos);
            int n = Math.Min(avail, count);
            if (n > 0)
            {
                Buffer.BlockCopy(_data, _pos, buffer, offset, n);
                _pos += n;
                TotalBytesRead += n;
            }
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin)
        {
            long next = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _pos + offset,
                SeekOrigin.End => _data.Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            _pos = (int)next;
            return _pos;
        }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeCount++;
            base.Dispose(disposing);
        }
    }

    internal sealed class NonSeekableStream : Stream
    {
        readonly byte[] _data;
        int _pos;
        public int DisposeCount { get; private set; }

        public NonSeekableStream(byte[] data) => _data = data;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int avail = Math.Max(0, _data.Length - _pos);
            int n = Math.Min(avail, count);
            if (n > 0)
            {
                Buffer.BlockCopy(_data, _pos, buffer, offset, n);
                _pos += n;
            }
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeCount++;
            base.Dispose(disposing);
        }
    }

    sealed class WriteOnlyStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) { }
    }
}
