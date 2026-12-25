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
}
