using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Diagnostics.Client;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;
using AwAUI.Diagnostics.Network;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Diagnostics.Transport;

namespace AwAUI.Diagnostics.UnitTests;

/// <summary>
/// DevTools 协议、传输、网络拦截与 JSON 层优化的回归测试。
/// </summary>
public class DevToolsOptimizationTests
{
    [Fact]
    public async Task WebSocketDevToolsServer_supports_multiple_concurrent_clients_and_isolates_sessions()
    {
        using var agent = new DevToolsAgent(new DevToolsAgentOptions { PairingToken = "secret-token" });
        using var server = new WebSocketDevToolsServer(agent, new WebSocketServerOptions
        {
            Address = IPAddress.Loopback,
            Port = 0,
            Path = "/devtools",
        }, maxConnections: 2);
        server.Start();
        var uri = new Uri($"ws://127.0.0.1:{server.LocalEndPoint!.Port}/devtools");

        using var t1 = await WebSocketClientTransport.ConnectAsync(uri);
        using var t2 = await WebSocketClientTransport.ConnectAsync(uri);
        using var c1 = new DevToolsClient(t1);
        using var c2 = new DevToolsClient(t2);

        // 客户端 1 完成配对并调用 App.getInfo；客户端 2 未配对，仍然独立返回 Unauthorized
        var hello1 = await c1.CallAsync("App.hello", new JsonObject
        {
            ["client"] = "client-1",
            ["protocolVersion"] = "1.0",
            ["token"] = "secret-token",
        });
        Assert.NotNull(hello1);

        var ex = await Assert.ThrowsAsync<DevToolsProtocolException>(() => c2.CallAsync("App.getInfo"));
        Assert.Equal(DevToolsErrorCodes.Unauthorized, ex.Code);

        // 客户端 2 配对后也能并行调用，不互相 503 阻塞
        await c2.CallAsync("App.hello", new JsonObject
        {
            ["client"] = "client-2",
            ["protocolVersion"] = "1.0",
            ["token"] = "secret-token",
        });
        var info1 = await c1.CallAsync("App.getInfo");
        var info2 = await c2.CallAsync("App.getInfo");
        Assert.NotNull(info1);
        Assert.NotNull(info2);
        Assert.Equal(2, server.ConnectionCount);

        // 超过 maxConnections(2) 时第 3 个客户端被 503 拒绝
        await Assert.ThrowsAnyAsync<Exception>(() => WebSocketClientTransport.ConnectAsync(uri));
    }

    sealed class BlobTestDomain : DevToolsDomain
    {
        public BlobTestDomain() : base("BlobTest") { }

        protected override void RegisterMethods(DevToolsMethodTable methods)
        {
            methods.Add("getPng", ctx =>
            {
                byte[] bytes = { 137, 80, 78, 71, 13, 10, 26, 10, 42 };
                string id = ctx.AttachBlob(bytes, "image/png");
                return new JsonObject { ["blobId"] = id };
            });
            methods.AddAsync("hang", async _ =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30));
                return new JsonObject();
            });
        }
    }

    [Fact]
    public async Task DevToolsClient_receives_blobs_and_cancels_pending_CallAsync()
    {
        using var agent = new DevToolsAgent();
        agent.RegisterDomain(new BlobTestDomain());
        var (server, clientSide) = InProcTransport.CreatePair();
        var session = agent.Attach(server);
        using var client = new DevToolsClient(clientSide);

        var resp = await client.CallResponseAsync("BlobTest.getPng");
        Assert.False(resp.IsError);
        Assert.Single(resp.Blobs);
        Assert.Equal("image/png", resp.Blobs[0].MimeType);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 42 }, resp.Blobs[0].Data.ToArray());

        // 取消挂起的 CallAsync 后，应立即从 _pending 中移除
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CallAsync("BlobTest.hang", cancellationToken: cts.Token));
        Assert.Equal(0, client.PendingCount);

        agent.Detach(session);
        server.Dispose();
        clientSide.Dispose();
    }

    [Fact]
    public void InProcTransport_fires_Disconnected_at_most_once_when_both_ends_disposed()
    {
        var (a, b) = InProcTransport.CreatePair();
        int countA = 0, countB = 0;
        a.Disconnected += () => countA++;
        b.Disconnected += () => countB++;

        a.Dispose();
        b.Dispose();
        a.Dispose();
        b.Dispose();

        Assert.Equal(1, countA);
        Assert.Equal(1, countB);
    }

    sealed class ChunkedMockHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // 非 seekable 流且不设置 Content-Length，模拟 chunked 大响应
            var stream = new NonSeekableStream(payload);
            var content = new StreamContent(stream);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            return Task.FromResult(response);
        }

        sealed class NonSeekableStream(byte[] data) : Stream
        {
            int _pos;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = Math.Min(count, Math.Min(4096, data.Length - _pos));
                if (n <= 0) return 0;
                Buffer.BlockCopy(data, _pos, buffer, offset, n);
                _pos += n;
                return n;
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    [Fact]
    public async Task DevToolsHttpHandler_preserves_large_unknown_length_response_and_allows_body_read_when_paused()
    {
        // 生成 64 KiB 数据，远大于 4 * maxBodyBytes (4 * 4 KiB = 16 KiB)
        byte[] payload = new byte[64 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i & 0xFF);

        using var agent = new DevToolsAgent();
        var (server, clientSide) = InProcTransport.CreatePair();
        var session = agent.Attach(server);
        using var client = new DevToolsClient(clientSide);

        await client.CallAsync("Network.enable");
        await client.CallAsync("Network.setCaptureOptions", new JsonObject { ["maxBodyBytes"] = 4096, ["captureBodies"] = true });

        using var http = DevToolsHttpHandler.CreateClient(new ChunkedMockHandler(payload));
        using var resp = await http.GetAsync("http://localhost/chunked-large");
        byte[] received = await resp.Content.ReadAsByteArrayAsync();

        // 业务方必须完整无损收到全部 64 KiB（不能被 LoadIntoBufferAsync 截断或损坏）
        Assert.Equal(payload.Length, received.Length);
        Assert.Equal(payload, received);

        var reqs = (JsonObject)await client.CallAsync("Network.getRequests");
        var arr = (JsonArray)reqs["requests"]!;
        JsonObject? entry = null;
        foreach (var item in arr)
        {
            if (item is JsonObject obj && obj.GetStringOrDefault("url")?.Contains("/chunked-large", StringComparison.Ordinal) == true)
            {
                entry = obj;
                break;
            }
        }
        Assert.NotNull(entry);
        string requestId = entry!["requestId"]!.GetString();
        Assert.Equal(payload.Length, entry["encodedDataLength"]!.GetInt64());

        // 禁用 Network（暂停抓包）后仍可读取已捕获请求的 body
        await client.CallAsync("Network.disable");
        var bodyResp = (JsonObject)await client.CallAsync("Network.getResponseBody", new JsonObject { ["requestId"] = requestId });
        Assert.True(bodyResp["available"]!.GetBoolean());
        Assert.True(bodyResp["truncated"]!.GetBoolean());
        byte[] captured = Convert.FromBase64String(bodyResp["body"]!.GetString());
        Assert.Equal(4096, captured.Length);
        Assert.Equal(payload.AsSpan(0, 4096).ToArray(), captured);

        agent.Detach(session);
        server.Dispose();
        clientSide.Dispose();
    }

    sealed class DummyPerfInspector : PerfInspector
    {
        public override PerfFrameSample? CaptureFrame() => null;
    }

    [Fact]
    public async Task PerfDevToolsDomain_clears_recent_history_when_last_session_disables()
    {
        using var agent = new DevToolsAgent();
        var target = new DevToolsTarget("t1", "Window", new(100, 100), 1) { Perf = new DummyPerfInspector() };
        agent.AddTarget(target);
        var (server, clientSide) = InProcTransport.CreatePair();
        var session = agent.Attach(server);
        using var client = new DevToolsClient(clientSide);

        await client.CallAsync("Perf.enable");
        agent.Perf.NotifyFrame(target, new PerfFrameSample { FrameId = 1, Timestamp = 1000, TotalMs = 8 });
        agent.Perf.NotifyFrame(target, new PerfFrameSample { FrameId = 2, Timestamp = 1016, TotalMs = 9 });
        var metricsBefore = (JsonObject)await client.CallAsync("Perf.getMetrics");
        Assert.Equal(2, metricsBefore["totalFrames"]!.GetInt64());

        // 停用后再启用：历史应已被 OnDisabled 清理
        await client.CallAsync("Perf.disable");
        await client.CallAsync("Perf.enable");
        var metricsAfter = (JsonObject)await client.CallAsync("Perf.getMetrics");
        Assert.Equal(0, metricsAfter["totalFrames"]!.GetInt64());
        Assert.Empty((JsonArray)metricsAfter["recentFrames"]!);

        agent.Detach(session);
        server.Dispose();
        clientSide.Dispose();
    }

    [Theory]
    [InlineData("0", true, 0L)]
    [InlineData("-0", true, 0L)]
    [InlineData("42", true, 42L)]
    [InlineData("-9223372036854775808", true, long.MinValue)]
    [InlineData("9223372036854775807", true, long.MaxValue)]
    [InlineData("1.5e3", true, 1500L)]
    [InlineData("2.000", true, 2L)]
    [InlineData("1.5", false, 0L)]
    [InlineData("9223372036854775808", false, 0L)]
    public void JsonNumber_TryParseIntegral_handles_fast_path_and_exponents(string raw, bool expectedOk, long expectedVal)
    {
        bool ok = JsonNumber.TryParseIntegral(raw, out long actual);
        Assert.Equal(expectedOk, ok);
        if (expectedOk) Assert.Equal(expectedVal, actual);
    }
}
