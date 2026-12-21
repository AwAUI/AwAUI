using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Media;

/// <summary>
/// 轻量、零外部依赖、AOT 安全的本地回环渐进式 HTTP/1.1 Range 桥接宿主（Issue #143）：
/// 仅监听 <see cref="IPAddress.Loopback"/> 随机空闲端口（端口 <c>0</c>），通过不可预测的随机路径 token
/// 暴露单个 <see cref="IMediaDataSource"/>，支持 <c>HEAD</c> / <c>GET</c>、完整响应（<c>200 OK</c>）与
/// 分段请求（<c>206 Partial Content</c> / <c>416 Range Not Satisfiable</c>）。
/// <para>
/// 数据传输采用有界池化分块（64 KB <see cref="ArrayPool{T}"/>），绝不预读整个数据源或落盘到临时文件；
/// 客户端断开或宿主 <see cref="Dispose"/> 时立即取消所有进行中的 <see cref="IMediaDataSource.ReadAsync"/>。
/// </para>
/// </summary>
public sealed class LoopbackMediaDataSourceHost : IDisposable
{
    /// <summary>每次从数据源读取并写入回环套接字的有界分块大小（64 KB）。</summary>
    public const int ChunkSize = 64 * 1024;

    const int MaxHeaderBytes = 16 * 1024;
    const int TokenByteLength = 16;

    readonly object _sync = new();
    readonly IMediaDataSource _dataSource;
    readonly bool _ownsDataSource;
    readonly string _mimeType;
    readonly byte[] _expectedPathBytes;
    readonly TcpListener _listener;
    readonly CancellationTokenSource _sessionCts = new();
    readonly CancellationToken _sessionToken;
    readonly HashSet<Socket> _activeSockets = new();

    bool _disposed;

    public LoopbackMediaDataSourceHost(IMediaDataSource dataSource, bool ownsDataSource = false)
    {
        if (dataSource is null) throw new ArgumentNullException(nameof(dataSource));
        string? mime = dataSource.MimeType;
        if (string.IsNullOrWhiteSpace(mime))
            throw new ArgumentException("MIME type cannot be empty for loopback media host.", nameof(dataSource));
        if (mime.IndexOf('\r') >= 0 || mime.IndexOf('\n') >= 0)
            throw new ArgumentException("MIME type cannot contain CR or LF characters.", nameof(dataSource));
        if (dataSource.Length is < 0)
            throw new ArgumentOutOfRangeException(nameof(dataSource), "Data source length cannot be negative.");

        _dataSource = dataSource;
        _ownsDataSource = ownsDataSource;
        _mimeType = mime.Trim();
        _sessionToken = _sessionCts.Token;

        Token = GenerateRandomToken();
        string ext = MediaSource.GuessExtensionFromMimeType(_mimeType);
        string path = "/media/" + Token + ext;
        _expectedPathBytes = Encoding.ASCII.GetBytes(path);

        _listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Uri = new Uri($"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}{path}", UriKind.Absolute);
        }
        catch
        {
            try { _listener.Stop(); } catch { }
            _sessionCts.Dispose();
            throw;
        }

        _ = Task.Run(AcceptLoopAsync);
    }

    /// <summary>供原生播放器打开的本地回环 HTTP URI（含随机 token 与容器扩展名）。</summary>
    public Uri Uri { get; }

    /// <summary>系统分配的本地回环监听端口。</summary>
    public int Port { get; }

    /// <summary>本次会话生成的随机不可预测路径 token。</summary>
    public string Token { get; }

    /// <summary>是否已释放。</summary>
    public bool IsDisposed
    {
        get { lock (_sync) return _disposed; }
    }

    async Task AcceptLoopAsync()
    {
        try
        {
            while (!_sessionToken.IsCancellationRequested)
            {
                Socket client;
                try
                {
#if NETSTANDARD2_0
                    client = await _listener.AcceptSocketAsync().ConfigureAwait(false);
#else
                    client = await _listener.AcceptSocketAsync(_sessionToken).ConfigureAwait(false);
#endif
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    if (_sessionToken.IsCancellationRequested || IsDisposed) break;
                    continue;
                }

                _ = Task.Run(() => HandleConnectionAsync(client));
            }
        }
        catch
        {
            // 后台接收循环防御，避免未观察异常崩溃进程
        }
    }

    async Task HandleConnectionAsync(Socket socket)
    {
        CancellationTokenSource? requestCts = null;
        lock (_sync)
        {
            if (_disposed)
            {
                TryCloseSocket(socket);
                return;
            }
            _activeSockets.Add(socket);
            requestCts = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token);
        }

        CancellationTokenSource? monitorCts = null;
        Task? monitorTask = null;
        try
        {
            try
            {
                socket.NoDelay = true;
                socket.SendBufferSize = ChunkSize;
            }
            catch
            {
                // 部分平台或受限环境可能限制套接字缓冲大小
            }

            var requestCt = requestCts.Token;
            using var stream = new NetworkStream(socket, ownsSocket: false);

            var request = await ReadHttpRequestAsync(stream, requestCt).ConfigureAwait(false);
            if (!request.HasRequest)
            {
                return;
            }

            if (request.HeaderTooLarge)
            {
                await WriteSimpleErrorAsync(stream, "431 Request Header Fields Too Large", null, requestCt).ConfigureAwait(false);
                return;
            }

            if (!request.IsValid)
            {
                await WriteSimpleErrorAsync(stream, "400 Bad Request", null, requestCt).ConfigureAwait(false);
                return;
            }

            bool isGet = string.Equals(request.Method, "GET", StringComparison.Ordinal);
            bool isHead = !isGet && string.Equals(request.Method, "HEAD", StringComparison.Ordinal);
            if (!isGet && !isHead)
            {
                await WriteSimpleErrorAsync(stream, "405 Method Not Allowed", "Allow: GET, HEAD\r\n", requestCt).ConfigureAwait(false);
                return;
            }

            if (!MatchesExpectedPath(request.Target!))
            {
                await WriteSimpleErrorAsync(stream, "404 Not Found", null, requestCt).ConfigureAwait(false);
                return;
            }

            long? totalLength = _dataSource.Length;
            if (totalLength is < 0)
            {
                await WriteSimpleErrorAsync(stream, "500 Internal Server Error", null, requestCt).ConfigureAwait(false);
                return;
            }

            bool canSeek = _dataSource.CanSeek;
            string acceptRangesValue = canSeek ? "bytes" : "none";

            long startOffset = 0;
            long? endOffset = totalLength.HasValue ? totalLength.Value - 1 : null;
            bool isPartial = false;

            if (canSeek && !string.IsNullOrWhiteSpace(request.RangeHeader))
            {
                var rangeResult = ParseRangeHeader(request.RangeHeader!, totalLength);
                if (rangeResult.Status == RangeParseStatus.NotSatisfiable)
                {
                    string totalPart = totalLength.HasValue
                        ? totalLength.Value.ToString(CultureInfo.InvariantCulture)
                        : "*";
                    await WriteSimpleErrorAsync(
                        stream,
                        "416 Range Not Satisfiable",
                        $"Content-Range: bytes */{totalPart}\r\n",
                        requestCt).ConfigureAwait(false);
                    return;
                }
                if (rangeResult.Status == RangeParseStatus.Satisfiable)
                {
                    isPartial = true;
                    startOffset = rangeResult.Start;
                    endOffset = rangeResult.End;
                }
            }

            if (totalLength.HasValue)
            {
                long responseLength = totalLength.Value == 0 && !isPartial
                    ? 0
                    : endOffset!.Value - startOffset + 1;

                var headerBuilder = new StringBuilder(256);
                headerBuilder.Append(isPartial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                headerBuilder.Append("Content-Type: ").Append(_mimeType).Append("\r\n");
                headerBuilder.Append("Accept-Ranges: ").Append(acceptRangesValue).Append("\r\n");
                if (isPartial)
                {
                    headerBuilder.Append("Content-Range: bytes ")
                        .Append(startOffset.ToString(CultureInfo.InvariantCulture))
                        .Append('-')
                        .Append(endOffset!.Value.ToString(CultureInfo.InvariantCulture))
                        .Append('/')
                        .Append(totalLength.Value.ToString(CultureInfo.InvariantCulture))
                        .Append("\r\n");
                }
                headerBuilder.Append("Content-Length: ")
                    .Append(responseLength.ToString(CultureInfo.InvariantCulture))
                    .Append("\r\n");
                headerBuilder.Append("Cache-Control: no-store\r\n");
                headerBuilder.Append("Connection: close\r\n\r\n");

                byte[] headerBytes = Encoding.ASCII.GetBytes(headerBuilder.ToString());
                await WriteBufferAsync(stream, headerBytes, 0, headerBytes.Length, requestCt).ConfigureAwait(false);

                if (isHead || responseLength == 0)
                {
                    return;
                }

                // 监听对端提前断连（FIN/RST），在慢速 ReadAsync 阻塞等待期间立即取消读取
                monitorCts = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
                monitorTask = MonitorClientDisconnectAsync(socket, requestCts, monitorCts.Token);

                await StreamFixedLengthAsync(stream, startOffset, responseLength, requestCt).ConfigureAwait(false);
            }
            else
            {
                long? maxBytes = isPartial && endOffset.HasValue ? endOffset.Value - startOffset + 1 : null;

                var headerBuilder = new StringBuilder(256);
                headerBuilder.Append(isPartial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                headerBuilder.Append("Content-Type: ").Append(_mimeType).Append("\r\n");
                headerBuilder.Append("Accept-Ranges: ").Append(acceptRangesValue).Append("\r\n");
                if (isPartial && endOffset.HasValue)
                {
                    headerBuilder.Append("Content-Range: bytes ")
                        .Append(startOffset.ToString(CultureInfo.InvariantCulture))
                        .Append('-')
                        .Append(endOffset.Value.ToString(CultureInfo.InvariantCulture))
                        .Append("/*\r\n");
                }
                headerBuilder.Append("Transfer-Encoding: chunked\r\n");
                headerBuilder.Append("Cache-Control: no-store\r\n");
                headerBuilder.Append("Connection: close\r\n\r\n");

                byte[] headerBytes = Encoding.ASCII.GetBytes(headerBuilder.ToString());
                await WriteBufferAsync(stream, headerBytes, 0, headerBytes.Length, requestCt).ConfigureAwait(false);

                if (isHead)
                {
                    return;
                }

                monitorCts = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
                monitorTask = MonitorClientDisconnectAsync(socket, requestCts, monitorCts.Token);

                await StreamChunkedAsync(stream, startOffset, maxBytes, requestCt).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 客户端断开、切换媒体或释放宿主时的正常取消路径
        }
        catch (IOException)
        {
            // 对端提前关闭连接
        }
        catch (SocketException)
        {
            // 对端重置连接
        }
        catch (ObjectDisposedException)
        {
            // 释放竞态防御
        }
        finally
        {
            if (monitorCts is not null)
            {
                try { monitorCts.Cancel(); } catch { }
            }

            lock (_sync)
            {
                _activeSockets.Remove(socket);
            }
            TryCloseSocket(socket);

            if (monitorTask is not null)
            {
                try { await monitorTask.ConfigureAwait(false); } catch { }
            }

            monitorCts?.Dispose();
            requestCts.Dispose();
        }
    }

    async Task StreamFixedLengthAsync(NetworkStream stream, long startOffset, long bytesToSend, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            long offset = startOffset;
            long remaining = bytesToSend;
            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min(ChunkSize, remaining);
                int read = await _dataSource.ReadAsync(offset, buffer, 0, toRead, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }
                if (read > toRead)
                {
                    read = toRead;
                }
                await WriteBufferAsync(stream, buffer, 0, read, ct).ConfigureAwait(false);
                offset += read;
                remaining -= read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    async Task StreamChunkedAsync(NetworkStream stream, long startOffset, long? maxBytes, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        byte[] crlf = new byte[] { (byte)'\r', (byte)'\n' };
        byte[] endChunk = new byte[] { (byte)'0', (byte)'\r', (byte)'\n', (byte)'\r', (byte)'\n' };
        try
        {
            long offset = startOffset;
            long? remaining = maxBytes;
            while (!remaining.HasValue || remaining.Value > 0)
            {
                ct.ThrowIfCancellationRequested();
                int toRead = remaining.HasValue ? (int)Math.Min(ChunkSize, remaining.Value) : ChunkSize;
                int read = await _dataSource.ReadAsync(offset, buffer, 0, toRead, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }
                if (read > toRead)
                {
                    read = toRead;
                }

                byte[] sizeHeader = Encoding.ASCII.GetBytes(read.ToString("X", CultureInfo.InvariantCulture) + "\r\n");
                await WriteBufferAsync(stream, sizeHeader, 0, sizeHeader.Length, ct).ConfigureAwait(false);
                await WriteBufferAsync(stream, buffer, 0, read, ct).ConfigureAwait(false);
                await WriteBufferAsync(stream, crlf, 0, crlf.Length, ct).ConfigureAwait(false);

                offset += read;
                if (remaining.HasValue)
                {
                    remaining -= read;
                }
            }

            await WriteBufferAsync(stream, endChunk, 0, endChunk.Length, ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    static async Task MonitorClientDisconnectAsync(Socket socket, CancellationTokenSource requestCts, CancellationToken ct)
    {
        byte[] probe = new byte[1];
        try
        {
            while (!ct.IsCancellationRequested)
            {
#if NETSTANDARD2_0
                var seg = new ArraySegment<byte>(probe, 0, 1);
                int n = await socket.ReceiveAsync(seg, SocketFlags.None).ConfigureAwait(false);
#else
                int n = await socket.ReceiveAsync(probe.AsMemory(), SocketFlags.None, ct).ConfigureAwait(false);
#endif
                if (n == 0)
                {
                    try { requestCts.Cancel(); } catch (ObjectDisposedException) { }
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
            try { requestCts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    static async Task<ParsedHttpRequest> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MaxHeaderBytes);
        try
        {
            int totalRead = 0;
            int headerEndIndex = -1;

            while (totalRead < MaxHeaderBytes)
            {
                int read = await ReadBufferAsync(stream, buffer, totalRead, MaxHeaderBytes - totalRead, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    if (totalRead == 0) return ParsedHttpRequest.Empty;
                    return ParsedHttpRequest.Invalid;
                }
                totalRead += read;
                headerEndIndex = FindHeaderTerminator(buffer, totalRead);
                if (headerEndIndex >= 0) break;
            }

            if (headerEndIndex < 0)
            {
                return ParsedHttpRequest.TooLarge;
            }

            string headerText = Encoding.ASCII.GetString(buffer, 0, headerEndIndex);
            int lineEnd = headerText.IndexOf("\r\n", StringComparison.Ordinal);
            string requestLine = lineEnd >= 0 ? headerText.Substring(0, lineEnd) : headerText;

            int firstSpace = requestLine.IndexOf(' ');
            if (firstSpace <= 0) return ParsedHttpRequest.Invalid;
            int secondSpace = requestLine.IndexOf(' ', firstSpace + 1);
            if (secondSpace <= firstSpace + 1 || secondSpace + 1 >= requestLine.Length) return ParsedHttpRequest.Invalid;

            string method = requestLine.Substring(0, firstSpace);
            string target = requestLine.Substring(firstSpace + 1, secondSpace - firstSpace - 1);
            string version = requestLine.Substring(secondSpace + 1);
            if (!version.StartsWith("HTTP/1.", StringComparison.Ordinal)) return ParsedHttpRequest.Invalid;

            string? rangeHeader = null;
            if (lineEnd >= 0)
            {
                int pos = lineEnd + 2;
                while (pos < headerText.Length)
                {
                    int nextEnd = headerText.IndexOf("\r\n", pos, StringComparison.Ordinal);
                    int len = (nextEnd >= 0 ? nextEnd : headerText.Length) - pos;
                    if (len > 0)
                    {
                        int colon = headerText.IndexOf(':', pos, len);
                        if (colon > pos)
                        {
                            string name = headerText.Substring(pos, colon - pos).Trim();
                            if (string.Equals(name, "Range", StringComparison.OrdinalIgnoreCase))
                            {
                                rangeHeader = headerText.Substring(colon + 1, pos + len - (colon + 1)).Trim();
                            }
                        }
                    }
                    if (nextEnd < 0) break;
                    pos = nextEnd + 2;
                }
            }

            return new ParsedHttpRequest(true, true, false, method, target, rangeHeader);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    static int FindHeaderTerminator(byte[] buffer, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == (byte)'\r'
                && buffer[i + 1] == (byte)'\n'
                && buffer[i + 2] == (byte)'\r'
                && buffer[i + 3] == (byte)'\n')
            {
                return i;
            }
        }
        return -1;
    }

    bool MatchesExpectedPath(string target)
    {
        if (string.IsNullOrEmpty(target) || target.Length != _expectedPathBytes.Length)
            return false;

        byte[] actual = Encoding.UTF8.GetBytes(target);
        if (actual.Length != _expectedPathBytes.Length)
            return false;

#if NETSTANDARD2_0
        int diff = 0;
        for (int i = 0; i < actual.Length; i++)
            diff |= actual[i] ^ _expectedPathBytes[i];
        return diff == 0;
#else
        return CryptographicOperations.FixedTimeEquals(actual, _expectedPathBytes);
#endif
    }

    static async Task WriteSimpleErrorAsync(NetworkStream stream, string statusLine, string? extraHeaders, CancellationToken ct)
    {
        string response =
            "HTTP/1.1 " + statusLine + "\r\n"
            + (extraHeaders ?? string.Empty)
            + "Content-Length: 0\r\n"
            + "Cache-Control: no-store\r\n"
            + "Connection: close\r\n\r\n";
        byte[] bytes = Encoding.ASCII.GetBytes(response);
        await WriteBufferAsync(stream, bytes, 0, bytes.Length, ct).ConfigureAwait(false);
    }

    static ValueTask<int> ReadBufferAsync(NetworkStream stream, byte[] buffer, int offset, int count, CancellationToken ct)
    {
#if NETSTANDARD2_0
        return new ValueTask<int>(stream.ReadAsync(buffer, offset, count, ct));
#else
        return stream.ReadAsync(buffer.AsMemory(offset, count), ct);
#endif
    }

    static ValueTask WriteBufferAsync(NetworkStream stream, byte[] buffer, int offset, int count, CancellationToken ct)
    {
#if NETSTANDARD2_0
        return new ValueTask(stream.WriteAsync(buffer, offset, count, ct));
#else
        return stream.WriteAsync(buffer.AsMemory(offset, count), ct);
#endif
    }

    static string GenerateRandomToken()
    {
        byte[] bytes = new byte[TokenByteLength];
#if NETSTANDARD2_0
        using (var rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(bytes);
        }
#else
        RandomNumberGenerator.Fill(bytes);
#endif
        const string Hex = "0123456789abcdef";
        char[] chars = new char[TokenByteLength * 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            chars[i * 2] = Hex[b >> 4];
            chars[i * 2 + 1] = Hex[b & 0x0F];
        }
        return new string(chars);
    }

    static void TryCloseSocket(Socket socket)
    {
        try { socket.Shutdown(SocketShutdown.Both); } catch { }
        try { socket.Close(); } catch { }
        try { socket.Dispose(); } catch { }
    }

    internal static RangeParseResult ParseRangeHeader(string headerValue, long? totalLength)
    {
        string trimmed = headerValue.Trim();
        if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return RangeParseResult.IgnoreAndSendFull;
        }

        string spec = trimmed.Substring(6).Trim();
        if (spec.Length == 0)
        {
            return RangeParseResult.NotSatisfiable;
        }

        // RFC 9110 §14.2: 多段 Range（multipart/byteranges）允许退回完整 200 响应
        if (spec.IndexOf(',') >= 0)
        {
            return RangeParseResult.IgnoreAndSendFull;
        }

        int dash = spec.IndexOf('-');
        if (dash < 0 || spec.IndexOf('-', dash + 1) >= 0)
        {
            return RangeParseResult.NotSatisfiable;
        }

        string startText = spec.Substring(0, dash).Trim();
        string endText = spec.Substring(dash + 1).Trim();

        if (startText.Length == 0 && endText.Length == 0)
        {
            return RangeParseResult.NotSatisfiable;
        }

        // 后缀范围: bytes=-suffix
        if (startText.Length == 0)
        {
            if (!totalLength.HasValue || totalLength.Value == 0)
                return RangeParseResult.NotSatisfiable;
            if (!long.TryParse(endText, NumberStyles.None, CultureInfo.InvariantCulture, out long suffix) || suffix <= 0)
                return RangeParseResult.NotSatisfiable;

            long start = suffix >= totalLength.Value ? 0 : totalLength.Value - suffix;
            return RangeParseResult.Satisfiable(start, totalLength.Value - 1);
        }

        if (!long.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out long rangeStart) || rangeStart < 0)
        {
            return RangeParseResult.NotSatisfiable;
        }

        // 开放尾部范围: bytes=start-
        if (endText.Length == 0)
        {
            if (!totalLength.HasValue)
            {
                return rangeStart == 0 ? RangeParseResult.IgnoreAndSendFull : RangeParseResult.NotSatisfiable;
            }
            if (totalLength.Value == 0 || rangeStart >= totalLength.Value)
                return RangeParseResult.NotSatisfiable;

            return RangeParseResult.Satisfiable(rangeStart, totalLength.Value - 1);
        }

        if (!long.TryParse(endText, NumberStyles.None, CultureInfo.InvariantCulture, out long rangeEnd) || rangeEnd < rangeStart)
        {
            return RangeParseResult.NotSatisfiable;
        }

        if (totalLength.HasValue)
        {
            if (totalLength.Value == 0 || rangeStart >= totalLength.Value)
                return RangeParseResult.NotSatisfiable;
            if (rangeEnd >= totalLength.Value)
                rangeEnd = totalLength.Value - 1;
        }

        return RangeParseResult.Satisfiable(rangeStart, rangeEnd);
    }

    public void Dispose()
    {
        List<Socket>? socketsToClose = null;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_activeSockets.Count > 0)
            {
                socketsToClose = new List<Socket>(_activeSockets);
                _activeSockets.Clear();
            }
        }

        try { _sessionCts.Cancel(); } catch (ObjectDisposedException) { }
        try { _listener.Stop(); } catch { }

        if (socketsToClose is not null)
        {
            for (int i = 0; i < socketsToClose.Count; i++)
            {
                TryCloseSocket(socketsToClose[i]);
            }
        }

        if (_ownsDataSource)
        {
            try { _dataSource.Dispose(); } catch { }
        }

        try { _sessionCts.Dispose(); } catch { }
    }

    internal enum RangeParseStatus
    {
        IgnoreAndSendFull,
        Satisfiable,
        NotSatisfiable,
    }

    internal readonly struct RangeParseResult
    {
        RangeParseResult(RangeParseStatus status, long start, long end)
        {
            Status = status;
            Start = start;
            End = end;
        }

        public RangeParseStatus Status { get; }
        public long Start { get; }
        public long End { get; }

        public static RangeParseResult IgnoreAndSendFull => new(RangeParseStatus.IgnoreAndSendFull, 0, 0);
        public static RangeParseResult NotSatisfiable => new(RangeParseStatus.NotSatisfiable, 0, 0);
        public static RangeParseResult Satisfiable(long start, long end) => new(RangeParseStatus.Satisfiable, start, end);
    }

    readonly struct ParsedHttpRequest
    {
        public ParsedHttpRequest(bool hasRequest, bool isValid, bool headerTooLarge, string? method, string? target, string? rangeHeader)
        {
            HasRequest = hasRequest;
            IsValid = isValid;
            HeaderTooLarge = headerTooLarge;
            Method = method;
            Target = target;
            RangeHeader = rangeHeader;
        }

        public bool HasRequest { get; }
        public bool IsValid { get; }
        public bool HeaderTooLarge { get; }
        public string? Method { get; }
        public string? Target { get; }
        public string? RangeHeader { get; }

        public static ParsedHttpRequest Empty => new(false, false, false, null, null, null);
        public static ParsedHttpRequest Invalid => new(true, false, false, null, null, null);
        public static ParsedHttpRequest TooLarge => new(true, false, true, null, null, null);
    }
}

/// <summary>
/// 单个已打开 <see cref="MediaSource"/> 的跨平台资源会话（供原生后端统一管理）：
/// <list type="bullet">
/// <item><see cref="MediaSourceKind.Uri"/> / <see cref="MediaSourceKind.File"/>：直接透传 URI 与本地文件路径，零开销；</item>
/// <item><see cref="MediaSourceKind.Stream"/>：保持现有临时文件落盘语义并在 <see cref="Dispose"/> 时自动清理；</item>
/// <item><see cref="MediaSourceKind.DataSource"/>：启动 <see cref="LoopbackMediaDataSourceHost"/> 进行无落盘渐进式 Range 桥接，
/// 在切换媒体或播放器释放时立即取消进行中的读取、关闭监听端口并按 <see cref="MediaSource.OwnsDataSource"/> 释放数据源。</item>
/// </list>
/// </summary>
public sealed class MediaDataSourceSession : IDisposable
{
    readonly string? _tempFilePath;
    readonly LoopbackMediaDataSourceHost? _loopbackHost;
    int _disposed;

    MediaDataSourceSession(Uri uri, string? localFilePath, string? tempFilePath, LoopbackMediaDataSourceHost? loopbackHost)
    {
        Uri = uri;
        LocalFilePath = localFilePath;
        _tempFilePath = tempFilePath;
        _loopbackHost = loopbackHost;
    }

    /// <summary>原生播放器可直接打开的 URI。</summary>
    public Uri Uri { get; }

    /// <summary><see cref="Uri"/> 的绝对 URI 字符串形式。</summary>
    public string UriString => Uri.AbsoluteUri;

    /// <summary>当源为本地文件或流落盘临时文件时返回本地路径；网络 URI 或自定义渐进数据源时为 <c>null</c>。</summary>
    public string? LocalFilePath { get; }

    /// <summary>是否正在使用本地回环渐进式桥接宿主。</summary>
    public bool UsesLoopbackHost => _loopbackHost is not null;

    /// <summary>会话是否已释放。</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>为任意 <see cref="MediaSource"/> 打开可释放的媒体源会话。</summary>
    public static MediaDataSourceSession Open(MediaSource source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));

        switch (source.Kind)
        {
            case MediaSourceKind.Uri:
                return new MediaDataSourceSession(source.Uri!, localFilePath: null, tempFilePath: null, loopbackHost: null);

            case MediaSourceKind.File:
                return new MediaDataSourceSession(source.Uri!, localFilePath: source.FilePath, tempFilePath: null, loopbackHost: null);

            case MediaSourceKind.Stream:
            {
                string uriString = source.MaterializeToUriString(out string? tempFilePath);
                return new MediaDataSourceSession(new Uri(uriString, UriKind.Absolute), localFilePath: tempFilePath, tempFilePath: tempFilePath, loopbackHost: null);
            }

            case MediaSourceKind.DataSource:
            {
                var host = new LoopbackMediaDataSourceHost(source.DataSource!, source.OwnsDataSource);
                return new MediaDataSourceSession(host.Uri, localFilePath: null, tempFilePath: null, loopbackHost: host);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(source), source.Kind, "Unsupported MediaSourceKind.");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_loopbackHost is not null)
        {
            _loopbackHost.Dispose();
        }

        if (!string.IsNullOrEmpty(_tempFilePath))
        {
            try
            {
                if (File.Exists(_tempFilePath)) File.Delete(_tempFilePath);
            }
            catch
            {
                // 临时文件可能被原生引擎短暂占用，释放阶段容错
            }
        }
    }
}
