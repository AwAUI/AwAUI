using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using AwAUI.WebView.MacOS;
using AwAUI.WebView.MacOS.Interop;
using Xunit;
using static AwAUI.WebView.MacOS.Interop.WebKitObjC;

namespace AwAUI.WebView.UnitTests;

public sealed unsafe class MacWebViewCustomSchemeTests
{
    [Fact]
    public void Mac_backend_advertises_phase2_capabilities()
    {
        var caps = new MacWebViewBackend().Capabilities;
        Assert.True(caps.HasFlag(WebViewCapabilities.CustomSchemes));
        Assert.True(caps.HasFlag(WebViewCapabilities.CustomSchemeRequestHeaders));
        Assert.True(caps.HasFlag(WebViewCapabilities.CustomSchemeRequestBody));
        Assert.True(caps.HasFlag(WebViewCapabilities.CustomSchemeStreamingResponse));
    }

    [Fact]
    public void Mac_response_header_builder_folds_multi_value_headers_and_filters_unsafe_entries()
    {
        using var resp = WebResourceResponse.FromText("hello", "text/html; charset=utf-8");
        resp.AppendHeader("Set-Cookie", "a=1; Path=/");
        resp.AppendHeader("Set-Cookie", "b=2; HttpOnly");
        resp.Headers["Cache-Control"] = "no-cache";
        resp.AppendHeader("X-Bad", "v\r\nInjected: 1");

        var built = MacWebViewInstance.BuildSchemeResponseHeaders(resp.ContentType, resp.ContentLength, resp.GetAllHeaderEntries());
        Assert.Equal("text/html; charset=utf-8", built["Content-Type"]);
        Assert.Equal("5", built["Content-Length"]);
        Assert.Equal("a=1; Path=/, b=2; HttpOnly", built["Set-Cookie"]);
        Assert.Equal("no-cache", built["Cache-Control"]);
        Assert.False(built.ContainsKey("X-Bad"));
    }

    [Fact]
    public void Mac_NSURLRequest_reads_headers_HTTPBody_HTTPBodyStream_and_empty_body()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Assert.True(EnsureWebKitLoaded());

        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr nsUrl = ToNSUrl(new Uri("app://demo/upload"));

            // 1. JSON HTTPBody + comma-containing header
            byte[] jsonBytes = Encoding.UTF8.GetBytes("{\"msg\":\"你好\",\"ok\":true}");
            IntPtr jsonReq = Send(Class("NSMutableURLRequest"), Sel("requestWithURL:"), nsUrl);
            SendVoid(jsonReq, Sel("setHTTPMethod:"), ToNSString("POST"));
            SendVoid(jsonReq, Sel("setValue:forHTTPHeaderField:"), ToNSString("text/html, application/json"), ToNSString("Accept"));
            fixed (byte* pJson = jsonBytes)
            {
                IntPtr nsData = SendBytes(Class("NSData"), Sel("dataWithBytes:length:"), pJson, (nuint)jsonBytes.Length);
                SendVoid(jsonReq, Sel("setHTTPBody:"), nsData);
            }

            var headers = MacWebViewInstance.ReadRequestHeaders(jsonReq);
            Assert.NotNull(headers);
            Assert.True(MacWebViewInstance.TryExtractRequestBodySync(jsonReq, headers, out var content, out var contentLength, out var bodyStream));
            Assert.Equal(IntPtr.Zero, bodyStream);
            Assert.NotNull(content);
            Assert.Equal(jsonBytes.Length, contentLength);
            var reqObj = new WebResourceRequest(new Uri("app://demo/upload"), "POST", headers, false, content, contentLength);
            Assert.Equal(new[] { "text/html, application/json" }, reqObj.GetHeaderValues("accept"));
            using (var ms = new MemoryStream())
            {
                reqObj.Content!.CopyTo(ms);
                Assert.Equal(jsonBytes, ms.ToArray());
            }

            // 2. Binary HTTPBody containing embedded zero bytes
            byte[] binaryBytes = [0x00, 0x01, 0x00, 0xFE, 0x00, 0x7F, 0x00];
            IntPtr binReq = Send(Class("NSMutableURLRequest"), Sel("requestWithURL:"), nsUrl);
            fixed (byte* pBin = binaryBytes)
            {
                IntPtr nsData = SendBytes(Class("NSData"), Sel("dataWithBytes:length:"), pBin, (nuint)binaryBytes.Length);
                SendVoid(binReq, Sel("setHTTPBody:"), nsData);
            }
            Assert.True(MacWebViewInstance.TryExtractRequestBodySync(binReq, null, out var binContent, out var binLen, out var binStream));
            Assert.Equal(IntPtr.Zero, binStream);
            Assert.Equal(binaryBytes.Length, binLen);
            using (var ms = new MemoryStream())
            {
                binContent!.CopyTo(ms);
                Assert.Equal(binaryBytes, ms.ToArray());
            }

            // 3. HTTPBodyStream (NSInputStream) with binary zero bytes
            IntPtr streamReq = Send(Class("NSMutableURLRequest"), Sel("requestWithURL:"), nsUrl);
            fixed (byte* pBin = binaryBytes)
            {
                IntPtr nsData = SendBytes(Class("NSData"), Sel("dataWithBytes:length:"), pBin, (nuint)binaryBytes.Length);
                IntPtr nsInput = Send(Class("NSInputStream"), Sel("inputStreamWithData:"), nsData);
                SendVoid(streamReq, Sel("setHTTPBodyStream:"), nsInput);
            }
            Assert.False(MacWebViewInstance.TryExtractRequestBodySync(streamReq, null, out _, out _, out IntPtr retainedStream));
            Assert.NotEqual(IntPtr.Zero, retainedStream);
            var (streamBody, streamLen) = MacWebViewInstance.ReadRetainedNSInputStream(retainedStream, CancellationToken.None);
            Assert.NotNull(streamBody);
            Assert.Equal(binaryBytes.Length, streamLen);
            using (var ms = new MemoryStream())
            {
                streamBody!.CopyTo(ms);
                Assert.Equal(binaryBytes, ms.ToArray());
            }

            // 4. Empty GET request -> Stream.Null, 0
            IntPtr getReq = Send(Class("NSMutableURLRequest"), Sel("requestWithURL:"), nsUrl);
            Assert.True(MacWebViewInstance.TryExtractRequestBodySync(getReq, null, out var emptyBody, out var emptyLen, out var emptyStream));
            Assert.Equal(IntPtr.Zero, emptyStream);
            Assert.Same(Stream.Null, emptyBody);
            Assert.Equal(0, emptyLen);

            // 5. Nil body with positive Content-Length header -> unavailable (null, null)
            var missingBodyHeaders = new List<KeyValuePair<string, string>> { new("Content-Length", "128") };
            Assert.True(MacWebViewInstance.TryExtractRequestBodySync(getReq, missingBodyHeaders, out var missingBody, out var missingLen, out var missingStream));
            Assert.Equal(IntPtr.Zero, missingStream);
            Assert.Null(missingBody);
            Assert.Null(missingLen);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }
}
