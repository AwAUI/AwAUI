using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Media;
using AwAUI.Media.Browser;
using AwAUI.Media.HarmonyOS;
using AwAUI.Media.HarmonyOS.Interop;
using AwAUI.Media.Linux;
using AwAUI.Media.Linux.Interop;
using AwAUI.Media.MacOS;
using AwAUI.Media.Win32;
using Xunit;

namespace AwAUI.Media.UnitTests;

[Collection("MediaRegistry")]
public sealed class CustomMediaDataSourceTests : IDisposable
{
    public CustomMediaDataSourceTests() => MediaRegistry.Reset();

    public void Dispose() => MediaRegistry.Reset();

    // ------------------------------------------------------------ 契约与工厂校验

    [Fact]
    public async Task MediaSource_FromDataSource_validates_arguments_and_forbids_disk_materialization()
    {
        Assert.Throws<ArgumentNullException>(() => MediaSource.FromDataSource(null!));

        using var emptyMime = new ProgressiveTestMediaDataSource(Array.Empty<byte>(), mimeType: "   ");
        Assert.Throws<ArgumentException>(() => MediaSource.FromDataSource(emptyMime));

        using var crlfMime = new ProgressiveTestMediaDataSource(Array.Empty<byte>(), mimeType: "video/mp4\r\nX-Injected: 1");
        Assert.Throws<ArgumentException>(() => MediaSource.FromDataSource(crlfMime));

        using var negativeLen = new ProgressiveTestMediaDataSource(Array.Empty<byte>(), declaredLength: -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaSource.FromDataSource(negativeLen));

        byte[] payload = CreateDeterministicPayload(1024);
        using var ds1 = new ProgressiveTestMediaDataSource(payload, mimeType: "video/mp4", initialAvailableBytes: payload.Length, completed: true);
        using var ds2 = new ProgressiveTestMediaDataSource(payload, mimeType: "video/mp4", initialAvailableBytes: payload.Length, completed: true);

        var src1 = MediaSource.FromDataSource(ds1, displayName: "demo", ownsDataSource: true);
        var src1Same = MediaSource.FromDataSource(ds1, displayName: "demo", ownsDataSource: false);
        var src2 = MediaSource.FromDataSource(ds2, displayName: "demo");

        Assert.Equal(MediaSourceKind.DataSource, src1.Kind);
        Assert.Same(ds1, src1.DataSource);
        Assert.True(src1.OwnsDataSource);
        Assert.Equal("video/mp4", src1.MimeType);
        Assert.Equal("demo", src1.DisplayName);
        Assert.Contains("datasource:video/mp4(demo)", src1.ToString(), StringComparison.Ordinal);

        Assert.Equal(src1, src1Same);
        Assert.Equal(src1.GetHashCode(), src1Same.GetHashCode());
        Assert.NotEqual(src1, src2);

        // 自定义数据源绝不允许走落盘路径
        Assert.Throws<InvalidOperationException>(() => src1.MaterializeToUriString(out _));

        // 便捷 Memory<byte> 扩展方法（数组支撑 + 非数组 MemoryManager 支撑）
        byte[] directBuf = new byte[64];
        int n1 = await ds1.ReadAsync(16, directBuf.AsMemory(), CancellationToken.None);
        Assert.Equal(64, n1);
        Assert.Equal(payload.AsSpan(16, 64).ToArray(), directBuf);

        using var customMem = new NonArrayMemoryManager(64);
        int n2 = await ds1.ReadAsync(128, customMem.Memory, CancellationToken.None);
        Assert.Equal(64, n2);
        Assert.Equal(payload.AsSpan(128, 64).ToArray(), customMem.Memory.ToArray());
    }

    // ------------------------------------------------------------ 渐进读取：未达 EOF 即开始消费

    [Fact]
    public async Task Progressive_source_starts_streaming_before_eof_without_creating_temp_files()
    {
        const int totalSize = 512 * 1024;
        byte[] fullData = CreateDeterministicPayload(totalSize);
        // 初始仅就绪前 16 KB，且未到达 EOF
        using var dataSource = new ProgressiveTestMediaDataSource(fullData, "video/mp4", initialAvailableBytes: 16 * 1024, completed: false);
        var mediaSource = MediaSource.FromDataSource(dataSource, "progressive.mp4");

        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-media");
        var beforeTempFiles = Directory.Exists(tempDir)
            ? new HashSet<string>(Directory.GetFiles(tempDir), StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        using var session = MediaDataSourceSession.Open(mediaSource);
        Assert.True(session.UsesLoopbackHost);
        Assert.Null(session.LocalFilePath);
        Assert.Equal("127.0.0.1", session.Uri.Host);
        Assert.EndsWith(".mp4", session.Uri.AbsolutePath, StringComparison.Ordinal);

        using var http = CreateLoopbackHttpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await http.GetAsync(session.Uri, HttpCompletionOption.ResponseHeadersRead, cts.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("video/mp4", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(totalSize, response.Content.Headers.ContentLength);
        Assert.Contains("bytes", response.Headers.AcceptRanges);

        using var responseStream = await response.Content.ReadAsStreamAsync(cts.Token);

        // 1. 生产者尚未到达 EOF 时，立即读出前 16 KB
        byte[] firstChunk = await ReadExactAsync(responseStream, 16 * 1024, cts.Token);
        Assert.Equal(fullData.AsSpan(0, 16 * 1024).ToArray(), firstChunk);
        Assert.False(dataSource.IsCompleted);

        // 2. 启动读取下一段 32 KB：此时生产者未放出，消费者等待
        var nextReadTask = ReadExactAsync(responseStream, 32 * 1024, cts.Token);
        await dataSource.WaitUntilWaitingAtOffsetAsync(16 * 1024, TimeSpan.FromSeconds(5));
        Assert.False(nextReadTask.IsCompleted);

        // 3. 生产者推进到 48 KB（仍未 EOF），消费者立即推进拿到数据
        dataSource.AdvanceAvailableBytes(48 * 1024);
        byte[] secondChunk = await nextReadTask;
        Assert.Equal(fullData.AsSpan(16 * 1024, 32 * 1024).ToArray(), secondChunk);
        Assert.False(dataSource.IsCompleted);

        // 4. 全程无临时文件落盘
        if (Directory.Exists(tempDir))
        {
            foreach (var file in Directory.GetFiles(tempDir))
            {
                Assert.Contains(file, beforeTempFiles);
            }
        }
    }

    // ------------------------------------------------------------ 有界缓冲：读前 64 KB 不触发全文件读取

    [Fact]
    public async Task Bounded_buffering_prevents_reading_entire_large_file_when_consuming_head()
    {
        const int largeSize = 16 * 1024 * 1024; // 16 MB 虚拟大文件
        using var dataSource = new LargeVirtualMediaDataSource(largeSize, "video/mp4");
        using var host = new LoopbackMediaDataSourceHost(dataSource);
        using var http = CreateLoopbackHttpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // 场景 A：Range 请求前 64 KB，精确只读 64 KB
        using (var req = new HttpRequestMessage(HttpMethod.Get, host.Uri))
        {
            req.Headers.Range = new RangeHeaderValue(0, 64 * 1024 - 1);
            using var resp = await http.SendAsync(req, cts.Token);
            Assert.Equal(HttpStatusCode.PartialContent, resp.StatusCode);
            byte[] data = await resp.Content.ReadAsByteArrayAsync(cts.Token);
            Assert.Equal(64 * 1024, data.Length);
        }
        Assert.Equal(64 * 1024, dataSource.TotalBytesRead);
        Assert.Equal(64 * 1024, dataSource.MaxEndOffsetRead);

        // 场景 B：HEAD 请求绝不触发任何 ReadAsync
        using (var headReq = new HttpRequestMessage(HttpMethod.Head, host.Uri))
        using (var headResp = await http.SendAsync(headReq, cts.Token))
        {
            Assert.Equal(HttpStatusCode.OK, headResp.StatusCode);
            Assert.Equal(largeSize, headResp.Content.Headers.ContentLength);
            Assert.Contains("bytes", headResp.Headers.AcceptRanges);
        }
        Assert.Equal(64 * 1024, dataSource.TotalBytesRead);

        // 场景 C：完整 GET 只消费前 64 KB 后关闭，读取量受套接字与 64 KB 分块背压严格限制，远小于 16 MB
        dataSource.ResetCounters();
        using (var resp = await http.GetAsync(host.Uri, HttpCompletionOption.ResponseHeadersRead, cts.Token))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            using var stream = await resp.Content.ReadAsStreamAsync(cts.Token);
            byte[] head = await ReadExactAsync(stream, 64 * 1024, cts.Token);
            Assert.Equal(64 * 1024, head.Length);
        }
        Assert.True(dataSource.MaxEndOffsetRead < 4 * 1024 * 1024,
            $"Expected bounded prefetch far below 16 MB, but read up to {dataSource.MaxEndOffsetRead} bytes.");
    }

    // ------------------------------------------------------------ Range Seek 到未缓存偏移并等待就绪

    [Fact]
    public async Task Range_seek_to_uncached_offset_waits_for_producer_and_returns_206_partial_content()
    {
        const int totalSize = 512 * 1024;
        byte[] fullData = CreateDeterministicPayload(totalSize);
        // 初始仅就绪前 8 KB，后半段 [256 KB, 264 KB) 尚未到达
        using var dataSource = new ProgressiveTestMediaDataSource(fullData, "audio/mpeg", initialAvailableBytes: 8 * 1024, completed: false);
        using var host = new LoopbackMediaDataSourceHost(dataSource);
        using var http = CreateLoopbackHttpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        const long seekStart = 256 * 1024;
        const long seekEnd = seekStart + 8 * 1024 - 1;

        var rangeTask = Task.Run(async () =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, host.Uri);
            req.Headers.Range = new RangeHeaderValue(seekStart, seekEnd);
            using var resp = await http.SendAsync(req, cts.Token);
            byte[] body = await resp.Content.ReadAsByteArrayAsync(cts.Token);
            return (resp.StatusCode, resp.Content.Headers.ContentRange, resp.Content.Headers.ContentLength, body);
        }, cts.Token);

        // 等待宿主进入数据源针对 256 KB 偏移的异步等待
        await dataSource.WaitUntilWaitingAtOffsetAsync(seekStart, TimeSpan.FromSeconds(5));
        Assert.False(rangeTask.IsCompleted);

        // 生产者补齐到 264 KB（仍未到达完整 512 KB EOF）
        dataSource.AdvanceAvailableBytes(seekEnd + 1);

        var (status, contentRange, contentLength, body) = await rangeTask;
        Assert.Equal(HttpStatusCode.PartialContent, status);
        Assert.Equal(8 * 1024, contentLength);
        Assert.NotNull(contentRange);
        Assert.Equal(seekStart, contentRange!.From);
        Assert.Equal(seekEnd, contentRange.To);
        Assert.Equal(totalSize, contentRange.Length);
        Assert.Equal(fullData.AsSpan((int)seekStart, 8 * 1024).ToArray(), body);

        // 顺带验证 AVFoundation 风格 2 字节探针、开放尾部 Range 与后缀 Range
        dataSource.Complete();

        using (var probeReq = new HttpRequestMessage(HttpMethod.Get, host.Uri))
        {
            probeReq.Headers.Range = new RangeHeaderValue(0, 1);
            using var probeResp = await http.SendAsync(probeReq, cts.Token);
            Assert.Equal(HttpStatusCode.PartialContent, probeResp.StatusCode);
            Assert.Equal(0, probeResp.Content.Headers.ContentRange?.From);
            Assert.Equal(1, probeResp.Content.Headers.ContentRange?.To);
            Assert.Equal(totalSize, probeResp.Content.Headers.ContentRange?.Length);
            Assert.Equal(fullData.AsSpan(0, 2).ToArray(), await probeResp.Content.ReadAsByteArrayAsync(cts.Token));
        }

        using (var openEndReq = new HttpRequestMessage(HttpMethod.Get, host.Uri))
        {
            openEndReq.Headers.Range = new RangeHeaderValue(totalSize - 1024, null);
            using var openEndResp = await http.SendAsync(openEndReq, cts.Token);
            Assert.Equal(HttpStatusCode.PartialContent, openEndResp.StatusCode);
            Assert.Equal(fullData.AsSpan(totalSize - 1024, 1024).ToArray(), await openEndResp.Content.ReadAsByteArrayAsync(cts.Token));
        }

        using (var suffixReq = new HttpRequestMessage(HttpMethod.Get, host.Uri))
        {
            suffixReq.Headers.Range = new RangeHeaderValue(null, 512);
            using var suffixResp = await http.SendAsync(suffixReq, cts.Token);
            Assert.Equal(HttpStatusCode.PartialContent, suffixResp.StatusCode);
            Assert.Equal(totalSize - 512, suffixResp.Content.Headers.ContentRange?.From);
            Assert.Equal(totalSize - 1, suffixResp.Content.Headers.ContentRange?.To);
            Assert.Equal(fullData.AsSpan(totalSize - 512, 512).ToArray(), await suffixResp.Content.ReadAsByteArrayAsync(cts.Token));
        }
    }

    // ------------------------------------------------------------ 未知总长度的分块流式传输

    [Fact]
    public async Task Unknown_length_non_seekable_source_streams_with_chunked_encoding()
    {
        byte[] fullData = CreateDeterministicPayload(96 * 1024);
        using var dataSource = new ProgressiveTestMediaDataSource(
            fullData,
            mimeType: "audio/ogg",
            initialAvailableBytes: 24 * 1024,
            completed: false,
            canSeek: false,
            unknownLength: true);
        using var host = new LoopbackMediaDataSourceHost(dataSource);
        using var http = CreateLoopbackHttpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        using var response = await http.GetAsync(host.Uri, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("none", response.Headers.AcceptRanges);
        Assert.True(response.Headers.TransferEncodingChunked == true);

        using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        byte[] part1 = await ReadExactAsync(stream, 24 * 1024, cts.Token);
        Assert.Equal(fullData.AsSpan(0, 24 * 1024).ToArray(), part1);

        // 释放剩余数据并标记 EOF
        dataSource.Complete();
        using var rest = new MemoryStream();
        await stream.CopyToAsync(rest, cts.Token);
        Assert.Equal(fullData.AsSpan(24 * 1024).ToArray(), rest.ToArray());
    }

    // ------------------------------------------------------------ 取消、切源、客户端断连与所有权释放

    [Fact]
    public async Task Disposing_host_immediately_cancels_pending_ReadAsync_releases_port_and_respects_ownership()
    {
        byte[] fullData = CreateDeterministicPayload(256 * 1024);
        var ownedSource = new ProgressiveTestMediaDataSource(fullData, "video/mp4", initialAvailableBytes: 0, completed: false);
        var host = new LoopbackMediaDataSourceHost(ownedSource, ownsDataSource: true);
        Uri uri = host.Uri;
        int port = host.Port;

        using var http = CreateLoopbackHttpClient();
        var requestTask = Task.Run(async () =>
        {
            using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            using var stream = await resp.Content.ReadAsStreamAsync();
            byte[] buf = new byte[4096];
            return await stream.ReadAsync(buf, 0, buf.Length);
        });

        await ownedSource.WaitUntilWaitingAtOffsetAsync(0, TimeSpan.FromSeconds(5));

        // 释放宿主：应立即触发 CancellationToken 取消并释放拥有的数据源
        host.Dispose();
        host.Dispose(); // 重复释放幂等安全

        await ownedSource.WaitForCancellationAsync(TimeSpan.FromSeconds(5));
        Assert.True(ownedSource.ReadCancelledCount >= 1);
        Assert.True(ownedSource.IsDisposed);
        Assert.True(host.IsDisposed);

        // 请求任务应迅速结束而非挂死
        var finished = await Task.WhenAny(requestTask, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(requestTask, finished);
        try { await requestTask; } catch { /* 预期断连或取消 */ }

        // 监听端口已关闭，无法继续建立连接
        using var probeClient = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => probeClient.ConnectAsync(IPAddress.Loopback, port));

        // 验证 ownsDataSource: false 时不释放外部数据源
        using var externalSource = new ProgressiveTestMediaDataSource(fullData, "video/mp4", initialAvailableBytes: 1024, completed: true);
        using (var nonOwningHost = new LoopbackMediaDataSourceHost(externalSource, ownsDataSource: false))
        {
            Assert.False(nonOwningHost.IsDisposed);
        }
        Assert.False(externalSource.IsDisposed);
    }

    [Fact]
    public async Task Client_disconnect_during_slow_ReadAsync_cancels_read_promptly()
    {
        byte[] fullData = CreateDeterministicPayload(256 * 1024);
        using var dataSource = new ProgressiveTestMediaDataSource(fullData, "video/mp4", initialAvailableBytes: 0, completed: false);
        using var host = new LoopbackMediaDataSourceHost(dataSource);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, host.Port);
        using var ns = client.GetStream();
        byte[] rawReq = System.Text.Encoding.ASCII.GetBytes(
            $"GET {host.Uri.AbsolutePath} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");
        await ns.WriteAsync(rawReq);
        await ns.FlushAsync();

        await dataSource.WaitUntilWaitingAtOffsetAsync(0, TimeSpan.FromSeconds(5));

        // 客户端主动关闭连接，服务端应检测到断连并立即取消 ReadAsync
        client.Close();
        await dataSource.WaitForCancellationAsync(TimeSpan.FromSeconds(5));
        Assert.True(dataSource.ReadCancelledCount >= 1);
    }

    // ------------------------------------------------------------ 安全校验与 HTTP 错误码

    [Fact]
    public async Task Invalid_token_returns_404_invalid_method_returns_405_and_out_of_range_returns_416()
    {
        byte[] fullData = CreateDeterministicPayload(4096);
        using var dataSource = new ProgressiveTestMediaDataSource(fullData, "audio/wav", initialAvailableBytes: fullData.Length, completed: true);
        using var host = new LoopbackMediaDataSourceHost(dataSource);
        using var http = CreateLoopbackHttpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // 非法 token / 路径 / 查询串 -> 404 且绝不调用 ReadAsync
        var badUris = new[]
        {
            new Uri($"http://127.0.0.1:{host.Port}/media/00000000000000000000000000000000.wav"),
            new Uri($"http://127.0.0.1:{host.Port}/"),
            new Uri($"http://127.0.0.1:{host.Port}{host.Uri.AbsolutePath}?extra=1"),
        };
        foreach (var badUri in badUris)
        {
            using var resp = await http.GetAsync(badUri, cts.Token);
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        }
        Assert.Equal(0, dataSource.ReadCallCount);

        // 非 GET/HEAD -> 405
        using (var postReq = new HttpRequestMessage(HttpMethod.Post, host.Uri))
        using (var postResp = await http.SendAsync(postReq, cts.Token))
        {
            Assert.Equal(HttpStatusCode.MethodNotAllowed, postResp.StatusCode);
        }

        // 越界 / 反转 / 非法 Range -> 416 Range Not Satisfiable
        string[] invalidRanges =
        {
            "bytes=4096-5000",
            "bytes=99999-",
            "bytes=500-200",
            "bytes=abc-def",
            "bytes=-0",
        };
        foreach (string rawRange in invalidRanges)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, host.Uri);
            req.Headers.TryAddWithoutValidation("Range", rawRange);
            using var resp = await http.SendAsync(req, cts.Token);
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, resp.StatusCode);
            Assert.Equal("bytes */4096", resp.Content.Headers.ContentRange?.ToString());
        }
        Assert.Equal(0, dataSource.ReadCallCount);
    }

    // ------------------------------------------------------------ 后端接入验证

    [Fact]
    public void All_native_and_headless_backends_advertise_CustomDataSource_capability()
    {
        Assert.True(new HeadlessMediaBackend().Capabilities.HasFlag(MediaCapabilities.CustomDataSource));
        Assert.True(new Win32MediaBackend().Capabilities.HasFlag(MediaCapabilities.CustomDataSource));
        Assert.True(new MacMediaBackend().Capabilities.HasFlag(MediaCapabilities.CustomDataSource));
        Assert.True(new LinuxMediaBackend().Capabilities.HasFlag(MediaCapabilities.CustomDataSource));
        Assert.True(new OhosMediaBackend().Capabilities.HasFlag(MediaCapabilities.CustomDataSource));
        Assert.False(BrowserMediaSourcePolicy.SupportedCapabilities.HasFlag(MediaCapabilities.CustomDataSource));
    }

    [Fact]
    public void HeadlessMediaBackend_opens_DataSource_transitions_to_Ready_Playing_and_manages_ownership()
    {
        var backend = new HeadlessMediaBackend { DefaultDuration = TimeSpan.FromSeconds(42) };
        var owned1 = new ProgressiveTestMediaDataSource(CreateDeterministicPayload(1024), "audio/mpeg", 1024, true);
        var unowned2 = new ProgressiveTestMediaDataSource(CreateDeterministicPayload(1024), "audio/mpeg", 1024, true);

        try
        {
            using var audio = new AudioPlayer(backend: backend);
            audio.Open(MediaSource.FromDataSource(owned1, "track1", ownsDataSource: true));
            Assert.Equal(MediaPlaybackState.Ready, audio.State);

            audio.Play();
            Assert.Equal(MediaPlaybackState.Playing, audio.State);

            // 切源应释放前一个 ownsDataSource=true 的数据源
            audio.Open(MediaSource.FromDataSource(unowned2, "track2", ownsDataSource: false));
            Assert.True(owned1.IsDisposed);
            Assert.False(unowned2.IsDisposed);
            Assert.Equal(MediaPlaybackState.Ready, audio.State);
        }
        finally
        {
            // 播放器释放后 ownsDataSource=false 的数据源仍保持未释放
            Assert.False(unowned2.IsDisposed);
            unowned2.Dispose();
        }
    }

    [Fact]
    public async Task Linux_and_HarmonyOS_backends_bridge_DataSource_over_loopback_and_cancel_on_switch()
    {
        byte[] data1 = CreateDeterministicPayload(128 * 1024);
        byte[] data2 = CreateDeterministicPayload(64 * 1024, seed: 99);
        var ds1 = new ProgressiveTestMediaDataSource(data1, "video/mp4", initialAvailableBytes: 4096, completed: false);
        var ds2 = new ProgressiveTestMediaDataSource(data2, "audio/mpeg", initialAvailableBytes: data2.Length, completed: true);

        // 1. Linux GStreamer 替身端到端验证：Open(DataSource) -> Range 读取 -> 快速切换 Open(ds2) 立即取消旧 ReadAsync
        var fakeGst = new FakeGstApi();
        var linuxBackend = new LinuxMediaBackend(fakeGst);
        var events = new RecordingEvents();
        using var linuxPlayer = await linuxBackend.CreatePlayerAsync(MediaKind.Audio, null, new MediaCreationOptions(), events, CancellationToken.None);

        linuxPlayer.Open(MediaSource.FromDataSource(ds1, "first", ownsDataSource: true));
        string uri1 = fakeGst.StringProps["uri"];
        Assert.StartsWith("http://127.0.0.1:", uri1, StringComparison.Ordinal);
        Assert.EndsWith(".mp4", uri1, StringComparison.Ordinal);

        using var http = CreateLoopbackHttpClient();
        // 先读取第一段已就绪的 4 KB
        using (var req = new HttpRequestMessage(HttpMethod.Get, uri1))
        {
            req.Headers.Range = new RangeHeaderValue(0, 4095);
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.PartialContent, resp.StatusCode);
            Assert.Equal(data1.AsSpan(0, 4096).ToArray(), await resp.Content.ReadAsByteArrayAsync());
        }

        // 发起挂起在未就绪偏移 64 KB 的请求，随后快速切换媒体源
        var pendingOldRead = Task.Run(async () =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri1);
            req.Headers.Range = new RangeHeaderValue(65536, 69631);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            using var stream = await resp.Content.ReadAsStreamAsync();
            byte[] buf = new byte[4096];
            return await stream.ReadAsync(buf, 0, buf.Length);
        });
        await ds1.WaitUntilWaitingAtOffsetAsync(65536, TimeSpan.FromSeconds(5));

        linuxPlayer.Open(MediaSource.FromDataSource(ds2, "second", ownsDataSource: true));
        await ds1.WaitForCancellationAsync(TimeSpan.FromSeconds(5));
        Assert.True(ds1.IsDisposed);

        var completedOld = await Task.WhenAny(pendingOldRead, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(pendingOldRead, completedOld);
        try { await pendingOldRead; } catch { }

        // 新源可立即正常读取
        string uri2 = fakeGst.StringProps["uri"];
        Assert.NotEqual(uri1, uri2);
        Assert.EndsWith(".mp3", uri2, StringComparison.Ordinal);
        using (var resp2 = await http.GetAsync(uri2))
        {
            Assert.Equal(HttpStatusCode.OK, resp2.StatusCode);
            Assert.Equal(data2, await resp2.Content.ReadAsByteArrayAsync());
        }

        linuxPlayer.Dispose();
        Assert.True(ds2.IsDisposed);

        // 2. HarmonyOS NDK 替身端到端验证
        var ohosData = CreateDeterministicPayload(32 * 1024, seed: 7);
        var ohosDs = new ProgressiveTestMediaDataSource(ohosData, "audio/mp4", ohosData.Length, true);
        var fakeOhosApi = new FakeOhosApi();
        var ohosBackend = new OhosMediaBackend(new FakeOhosBridge(), fakeOhosApi);
        using var ohosPlayer = await ohosBackend.CreatePlayerAsync(MediaKind.Audio, null, new MediaCreationOptions(), events, CancellationToken.None);

        ohosPlayer.Open(MediaSource.FromDataSource(ohosDs, "ohos", ownsDataSource: true));
        Assert.NotNull(fakeOhosApi.LastUrl);
        Assert.StartsWith("http://127.0.0.1:", fakeOhosApi.LastUrl!, StringComparison.Ordinal);
        Assert.EndsWith(".m4a", fakeOhosApi.LastUrl!, StringComparison.Ordinal);

        using (var resp = await http.GetAsync(fakeOhosApi.LastUrl!))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal(ohosData, await resp.Content.ReadAsByteArrayAsync());
        }
        ohosPlayer.Dispose();
        Assert.True(ohosDs.IsDisposed);
    }

    [Fact]
    public void BrowserMediaBackend_rejects_DataSource_with_structured_error_without_materializing_or_throwing()
    {
        using var ds = new ProgressiveTestMediaDataSource(CreateDeterministicPayload(1024), "video/mp4", 1024, true);
        var source = MediaSource.FromDataSource(ds, "browser-unsupported");
        var events = new RecordingEvents();
        bool resetCalled = false;
        string? openedUri = null;

        bool opened = BrowserMediaSourcePolicy.DispatchOpen(
            source,
            events,
            uri => openedUri = uri,
            () => resetCalled = true);

        Assert.False(opened);
        Assert.True(resetCalled);
        Assert.Null(openedUri);
        Assert.Equal(0, ds.ReadCallCount);
        Assert.Equal(MediaErrorCode.UnsupportedFormat, events.LastErrorCode);
        Assert.Contains("IMediaDataSource", events.LastErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rapid_source_switching_loop_has_no_deadlocks_or_leaked_sources()
    {
        var fakeGst = new FakeGstApi();
        var backend = new LinuxMediaBackend(fakeGst);
        var events = new RecordingEvents();
        var sources = new List<ProgressiveTestMediaDataSource>();

        using (var player = await backend.CreatePlayerAsync(MediaKind.Audio, null, new MediaCreationOptions(), events, CancellationToken.None))
        {
            for (int i = 0; i < 20; i++)
            {
                var ds = new ProgressiveTestMediaDataSource(CreateDeterministicPayload(4096, i), "audio/mpeg", 4096, true);
                sources.Add(ds);
                player.Open(MediaSource.FromDataSource(ds, $"rapid-{i}", ownsDataSource: true));
            }
        }

        Assert.All(sources, ds => Assert.True(ds.IsDisposed));
    }

    // ------------------------------------------------------------ 测试辅助类型

    static HttpClient CreateLoopbackHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.Zero,
        };
        return new HttpClient(handler);
    }

    static byte[] CreateDeterministicPayload(int length, int seed = 17)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i * 31 + seed) & 0xFF);
        }
        return data;
    }

    static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken ct)
    {
        byte[] result = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int n = await stream.ReadAsync(result.AsMemory(offset, count - offset), ct);
            if (n <= 0)
                throw new EndOfStreamException($"Expected {count} bytes but stream ended at {offset}.");
            offset += n;
        }
        return result;
    }

    sealed class ProgressiveTestMediaDataSource : IMediaDataSource
    {
        readonly object _gate = new();
        readonly byte[] _backing;
        readonly List<Waiter> _waiters = new();
        readonly List<OffsetObserver> _offsetObservers = new();
        readonly TaskCompletionSource<bool> _anyCancellationTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        long _availableBytes;
        bool _completed;
        int _disposed;
        int _readCallCount;
        int _readCancelledCount;

        public ProgressiveTestMediaDataSource(
            byte[] backing,
            string mimeType = "video/mp4",
            long initialAvailableBytes = 0,
            bool completed = false,
            long? declaredLength = null,
            bool canSeek = true,
            bool unknownLength = false)
        {
            _backing = backing;
            MimeType = mimeType;
            Length = unknownLength ? null : declaredLength ?? backing.Length;
            CanSeek = canSeek;
            _availableBytes = Math.Min(initialAvailableBytes, backing.Length);
            _completed = completed;
            if (completed) _availableBytes = backing.Length;
        }

        public string MimeType { get; }
        public long? Length { get; }
        public bool CanSeek { get; }
        public bool IsCompleted { get { lock (_gate) return _completed; } }
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public int ReadCallCount => Volatile.Read(ref _readCallCount);
        public int ReadCancelledCount => Volatile.Read(ref _readCancelledCount);

        public void AdvanceAvailableBytes(long newAvailableBytes)
        {
            lock (_gate)
            {
                _availableBytes = Math.Min(_backing.Length, Math.Max(_availableBytes, newAvailableBytes));
                WakeWaitersLocked();
            }
        }

        public void Complete()
        {
            lock (_gate)
            {
                _availableBytes = _backing.Length;
                _completed = true;
                WakeWaitersLocked();
            }
        }

        public async Task WaitUntilWaitingAtOffsetAsync(long offset, TimeSpan timeout)
        {
            TaskCompletionSource<bool> tcs;
            lock (_gate)
            {
                foreach (var w in _waiters)
                {
                    if (w.Offset == offset) return;
                }
                tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _offsetObservers.Add(new OffsetObserver(offset, tcs));
            }
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeout));
            if (completed != tcs.Task)
                throw new TimeoutException($"Timed out waiting for ReadAsync to block at offset {offset}.");
        }

        public async Task WaitForCancellationAsync(TimeSpan timeout)
        {
            var completed = await Task.WhenAny(_anyCancellationTcs.Task, Task.Delay(timeout));
            if (completed != _anyCancellationTcs.Task)
                throw new TimeoutException("Timed out waiting for ReadAsync cancellation.");
        }

        public async Task<int> ReadAsync(long offset, byte[] buffer, int bufferOffset, int count, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _readCallCount);
            if (count <= 0) return 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TaskCompletionSource<bool>? waitTcs = null;
                Waiter? waiter = null;

                lock (_gate)
                {
                    if (offset >= _backing.Length)
                    {
                        return 0;
                    }

                    if (offset < _availableBytes)
                    {
                        int available = (int)Math.Min(count, _availableBytes - offset);
                        Buffer.BlockCopy(_backing, (int)offset, buffer, bufferOffset, available);
                        return available;
                    }

                    if (_completed)
                    {
                        return 0;
                    }

                    waitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    waiter = new Waiter(offset, waitTcs);
                    _waiters.Add(waiter);
                    NotifyOffsetObserversLocked(offset);
                }

                using (cancellationToken.Register(() =>
                {
                    Interlocked.Increment(ref _readCancelledCount);
                    _anyCancellationTcs.TrySetResult(true);
                    waitTcs.TrySetCanceled(cancellationToken);
                }))
                {
                    try
                    {
                        await waitTcs.Task.ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _waiters.Remove(waiter);
                        }
                    }
                }
            }
        }

        void WakeWaitersLocked()
        {
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                var w = _waiters[i];
                if (_completed || _availableBytes > w.Offset)
                {
                    w.Signal.TrySetResult(true);
                    _waiters.RemoveAt(i);
                }
            }
        }

        void NotifyOffsetObserversLocked(long offset)
        {
            for (int i = _offsetObservers.Count - 1; i >= 0; i--)
            {
                if (_offsetObservers[i].Offset == offset)
                {
                    _offsetObservers[i].Signal.TrySetResult(true);
                    _offsetObservers.RemoveAt(i);
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (_gate)
            {
                foreach (var w in _waiters) w.Signal.TrySetCanceled();
                _waiters.Clear();
            }
        }

        sealed record Waiter(long Offset, TaskCompletionSource<bool> Signal);
        sealed record OffsetObserver(long Offset, TaskCompletionSource<bool> Signal);
    }

    sealed class LargeVirtualMediaDataSource : IMediaDataSource
    {
        readonly long _length;
        long _totalBytesRead;
        long _maxEndOffsetRead;

        public LargeVirtualMediaDataSource(long length, string mimeType)
        {
            _length = length;
            MimeType = mimeType;
        }

        public string MimeType { get; }
        public long? Length => _length;
        public bool CanSeek => true;
        public long TotalBytesRead => Volatile.Read(ref _totalBytesRead);
        public long MaxEndOffsetRead => Volatile.Read(ref _maxEndOffsetRead);

        public void ResetCounters()
        {
            Volatile.Write(ref _totalBytesRead, 0);
            Volatile.Write(ref _maxEndOffsetRead, 0);
        }

        public Task<int> ReadAsync(long offset, byte[] buffer, int bufferOffset, int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (offset >= _length || count <= 0) return Task.FromResult(0);
            int toRead = (int)Math.Min(count, _length - offset);
            for (int i = 0; i < toRead; i++)
            {
                buffer[bufferOffset + i] = (byte)((offset + i) & 0xFF);
            }
            Interlocked.Add(ref _totalBytesRead, toRead);
            long end = offset + toRead;
            long prev;
            while (end > (prev = Volatile.Read(ref _maxEndOffsetRead)))
            {
                if (Interlocked.CompareExchange(ref _maxEndOffsetRead, end, prev) == prev) break;
            }
            return Task.FromResult(toRead);
        }

        public void Dispose() { }
    }

    sealed class NonArrayMemoryManager : MemoryManager<byte>
    {
        readonly byte[] _inner;
        public NonArrayMemoryManager(int length) => _inner = new byte[length];
        public override Span<byte> GetSpan() => _inner;
        public override MemoryHandle Pin(int elementIndex = 0) => default;
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    sealed class RecordingEvents : IMediaPlayerEvents
    {
        public MediaErrorCode LastErrorCode { get; private set; }
        public string LastErrorMessage { get; private set; } = string.Empty;

        public void OnStateChanged(MediaPlaybackState state) { }
        public void OnPositionChanged(TimeSpan position, TimeSpan duration) { }
        public void OnDurationChanged(TimeSpan duration) { }
        public void OnBufferingChanged(bool isBuffering, double progress) { }
        public void OnVideoSizeChanged(MediaVideoSize size) { }
        public void OnTracksChanged(IReadOnlyList<MediaTrack> tracks) { }
        public void OnCompleted() { }
        public void OnError(MediaErrorCode code, string message, Exception? exception = null)
        {
            LastErrorCode = code;
            LastErrorMessage = message;
        }
    }

    sealed class FakeGstApi : GstMediaApi
    {
        public readonly Dictionary<string, string> StringProps = new();

        public override bool EnsureInitialized(out string? error) { error = null; return true; }
        public override IntPtr CreateElement(string factoryName, string? instanceName) => new(0x1001);
        public override void SetObjectStringProperty(IntPtr obj, string propertyName, string value) => StringProps[propertyName] = value;
        public override void SetObjectDoubleProperty(IntPtr obj, string propertyName, double value) { }
        public override void SetObjectBooleanProperty(IntPtr obj, string propertyName, bool value) { }
        public override void SetObjectUIntProperty(IntPtr obj, string propertyName, uint value) { }
        public override void SetObjectProperty(IntPtr obj, string propertyName, IntPtr valueObj) { }
        public override IntPtr GetObjectProperty(IntPtr obj, string propertyName) => IntPtr.Zero;
        public override int SetState(IntPtr element, int gstState) => 1;
        public override bool Seek(IntPtr element, double rate, long positionNs) => true;
        public override bool QueryPosition(IntPtr element, out long positionNs) { positionNs = 0; return true; }
        public override bool QueryDuration(IntPtr element, out long durationNs) { durationNs = 10_000_000_000L; return true; }
        public override IntPtr GetBus(IntPtr element) => new(0x2002);
        public override bool TryPopBusMessage(IntPtr bus, uint mask, out uint messageType, out int bufferingPercent) { messageType = 0; bufferingPercent = 100; return false; }
        public override void SetVideoOverlayWindowHandle(IntPtr overlay, nuint windowHandle) { }
        public override void UnrefObject(IntPtr obj) { }
    }

    sealed class FakeOhosBridge : OhosMediaHostBridge
    {
        public override void CreateVideoSurfaceSlot(string mediaTag, VideoStretch initialStretch) { }
        public override void DestroyVideoSurfaceSlot(string mediaTag) { }
    }

    sealed class FakeOhosApi : OhosAVPlayerApi
    {
        public string? LastUrl { get; private set; }

        public override IntPtr Create() => new(0x3003);
        public override void SetCallbacks(IntPtr player, Action<int, int> onInfo, Action<int, string> onError) { }
        public override void ClearCallbacks(IntPtr player) { }
        public override int SetUrlSource(IntPtr player, string url) { LastUrl = url; return OhosMediaInteropMath.AV_ERR_OK; }
        public override int SetVideoSurface(IntPtr player, IntPtr nativeWindow) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Prepare(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Play(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Pause(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Stop(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Reset(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
        public override int Seek(IntPtr player, int milliseconds, int seekMode) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SetVolume(IntPtr player, float leftVolume, float rightVolume) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SetPlaybackSpeed(IntPtr player, int speedEnum) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SetLooping(IntPtr player, bool looping) => OhosMediaInteropMath.AV_ERR_OK;
        public override int SelectTrack(IntPtr player, int trackIndex) => OhosMediaInteropMath.AV_ERR_OK;
        public override bool TryGetCurrentTime(IntPtr player, out int milliseconds) { milliseconds = 0; return true; }
        public override bool TryGetDuration(IntPtr player, out int milliseconds) { milliseconds = 10_000; return true; }
        public override bool TryGetVideoSize(IntPtr player, out int width, out int height) { width = 0; height = 0; return false; }
        public override int Release(IntPtr player) => OhosMediaInteropMath.AV_ERR_OK;
    }
}
