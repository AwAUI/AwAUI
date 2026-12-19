using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Platform;

/// <summary>副实例启动时通过 IPC 转发给主实例的激活负载（design/59，D94）。</summary>
public sealed class SingleInstanceActivation
{
    public SingleInstanceActivation(IReadOnlyList<string> arguments, DateTimeOffset timestamp)
    {
        Arguments = arguments ?? Array.Empty<string>();
        Timestamp = timestamp;
    }

    /// <summary>副实例启动时收到的命令行参数（不含程序名）。</summary>
    public IReadOnlyList<string> Arguments { get; }

    /// <summary>主实例收到转发消息的 UTC 时间戳。</summary>
    public DateTimeOffset Timestamp { get; }
}

/// <summary>
/// 跨平台单实例互斥与副实例参数转发器（design/59，D94）：
/// Windows 采用命名 <see cref="Mutex"/> + <see cref="NamedPipeServerStream"/>；
/// macOS / Linux 采用独占文件锁（<see cref="FileShare.None"/>）+ Unix Domain Socket。
/// 全程基于 .NET BCL、零第三方依赖、零反射且 NativeAOT 安全。
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    const int MaxForwardedArguments = 256;
    const int MaxArgumentBytes = 64 * 1024;

    readonly string _channelKey;
    readonly Mutex? _mutex;
    readonly FileStream? _lockFile;
    readonly string? _socketPath;
    readonly CancellationTokenSource? _cts;
    readonly Socket? _unixListener;
    bool _disposed;

    SingleInstanceGuard(
        string channelKey,
        bool isPrimary,
        bool forwardedToPrimary,
        Mutex? mutex,
        FileStream? lockFile,
        string? socketPath,
        CancellationTokenSource? cts,
        Socket? unixListener)
    {
        _channelKey = channelKey;
        IsPrimaryInstance = isPrimary;
        ForwardedToPrimary = forwardedToPrimary;
        _mutex = mutex;
        _lockFile = lockFile;
        _socketPath = socketPath;
        _cts = cts;
        _unixListener = unixListener;
    }

    /// <summary>当前进程是否为主实例（成功持有独占锁并已启动 IPC 监听）。</summary>
    public bool IsPrimaryInstance { get; }

    /// <summary>当当前进程为副实例时，是否已将参数成功转发给主实例。</summary>
    public bool ForwardedToPrimary { get; }

    /// <summary>主实例收到副实例转发的启动参数时触发（可能在后台 IPC 线程触发，UI 操作请切回主线程）。</summary>
    public event Action<SingleInstanceActivation>? SecondaryInstanceActivated;

    /// <summary>
    /// 尝试获取指定 <paramref name="appId"/> 的单实例锁。
    /// 若已有主实例运行，且 <paramref name="forwardArguments"/> 为 true，则将 <paramref name="arguments"/> 同步转发给主实例后返回
    /// <see cref="IsPrimaryInstance"/> = false 的守卫对象。
    /// </summary>
    public static SingleInstanceGuard TryAcquire(
        string appId,
        IReadOnlyList<string>? arguments = null,
        Action<SingleInstanceActivation>? onSecondaryInstance = null,
        bool forwardArguments = true,
        TimeSpan? forwardTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(appId))
            throw new ArgumentException("AppId must not be null or whitespace.", nameof(appId));

        string key = ComputeChannelKey(appId.Trim());
        TimeSpan timeout = forwardTimeout ?? TimeSpan.FromSeconds(2);

        if (OperatingSystem.IsWindows())
            return AcquireWindows(key, arguments, onSecondaryInstance, forwardArguments, timeout);

        return AcquireUnix(key, arguments, onSecondaryInstance, forwardArguments, timeout);
    }

    internal static string ComputeChannelKey(string appId)
    {
        Span<byte> hash = stackalloc byte[32];
        byte[] input = Encoding.UTF8.GetBytes(appId);
        SHA256.HashData(input, hash);
        return Convert.ToHexString(hash[..12]).ToLowerInvariant();
    }

    static SingleInstanceGuard AcquireWindows(
        string key,
        IReadOnlyList<string>? arguments,
        Action<SingleInstanceActivation>? onSecondaryInstance,
        bool forwardArguments,
        TimeSpan timeout)
    {
        var mutex = new Mutex(initiallyOwned: true, name: $"Local\\AwAUI.SingleInstance.{key}", out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            bool forwarded = forwardArguments && TrySendWindowsPipe(key, arguments ?? Array.Empty<string>(), timeout);
            return new SingleInstanceGuard(key, isPrimary: false, forwardedToPrimary: forwarded,
                mutex: null, lockFile: null, socketPath: null, cts: null, unixListener: null);
        }

        var cts = new CancellationTokenSource();
        var guard = new SingleInstanceGuard(key, isPrimary: true, forwardedToPrimary: false,
            mutex: mutex, lockFile: null, socketPath: null, cts: cts, unixListener: null);
        if (onSecondaryInstance is not null) guard.SecondaryInstanceActivated += onSecondaryInstance;
        // 第一个管道实例在返回前同步创建：放进 Task.Run 时，线程池繁忙会让管道晚于 TryAcquire 返回才出现，
        // 紧接着启动的第二实例在转发超时内连不上，参数就丢了（Unix 端的 Listen 本来就是同步的）
        NamedPipeServerStream? first = null;
        try { first = CreateWindowsPipeServer(key); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        _ = Task.Run(() => guard.ListenWindowsPipeAsync(first, cts.Token));
        return guard;
    }

    static SingleInstanceGuard AcquireUnix(
        string key,
        IReadOnlyList<string>? arguments,
        Action<SingleInstanceActivation>? onSecondaryInstance,
        bool forwardArguments,
        TimeSpan timeout)
    {
        string tempDir = Path.GetTempPath();
        string lockPath = Path.Combine(tempDir, $"awaui-si-{key}.lock");
        string socketPath = Path.Combine(tempDir, $"awaui-si-{key}.sock");

        FileStream? lockStream = null;
        try
        {
            lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            bool forwarded = forwardArguments && TrySendUnixSocket(socketPath, arguments ?? Array.Empty<string>(), timeout);
            return new SingleInstanceGuard(key, isPrimary: false, forwardedToPrimary: forwarded,
                mutex: null, lockFile: null, socketPath: null, cts: null, unixListener: null);
        }

        try
        {
            if (File.Exists(socketPath)) File.Delete(socketPath);
        }
        catch { }

        Socket? listener = null;
        try
        {
            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            listener.Listen(8);
        }
        catch
        {
            listener?.Dispose();
            listener = null;
        }

        var cts = new CancellationTokenSource();
        var guard = new SingleInstanceGuard(key, isPrimary: true, forwardedToPrimary: false,
            mutex: null, lockFile: lockStream, socketPath: socketPath, cts: cts, unixListener: listener);
        if (onSecondaryInstance is not null) guard.SecondaryInstanceActivated += onSecondaryInstance;
        if (listener is not null)
            _ = Task.Run(() => guard.ListenUnixSocketAsync(listener, cts.Token));
        return guard;
    }

    static bool TrySendWindowsPipe(string key, IReadOnlyList<string> args, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", $"AwAUI.SingleInstance.{key}", PipeDirection.Out);
            client.Connect((int)Math.Clamp(timeout.TotalMilliseconds, 100, 10000));
            WriteArguments(client, args);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    static bool TrySendUnixSocket(string socketPath, IReadOnlyList<string> args, TimeSpan timeout)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.SendTimeout = (int)Math.Clamp(timeout.TotalMilliseconds, 100, 10000);
            socket.Connect(new UnixDomainSocketEndPoint(socketPath));
            using var stream = new NetworkStream(socket, ownsSocket: false);
            WriteArguments(stream, args);
            stream.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    static NamedPipeServerStream CreateWindowsPipeServer(string key) =>
        new($"AwAUI.SingleInstance.{key}", PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    async Task ListenWindowsPipeAsync(NamedPipeServerStream? first, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var created = first ?? CreateWindowsPipeServer(_channelKey);
                first = null;
                using var server = created;
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var args = ReadArguments(server);
                RaiseSecondaryActivated(args);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
                try { await Task.Delay(50, ct).ConfigureAwait(false); } catch { break; }
            }
        }
        first?.Dispose();   // 循环开始前就被取消时，同步创建的第一个实例还没被接管
    }

    async Task ListenUnixSocketAsync(Socket listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptAsync(ct).ConfigureAwait(false);
                using var stream = new NetworkStream(client, ownsSocket: false);
                var args = ReadArguments(stream);
                RaiseSecondaryActivated(args);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
                try { await Task.Delay(50, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    void RaiseSecondaryActivated(string[] args)
    {
        var handler = SecondaryInstanceActivated;
        if (handler is null) return;
        try
        {
            handler(new SingleInstanceActivation(args, DateTimeOffset.UtcNow));
        }
        catch { }
    }

    internal static void WriteArguments(Stream stream, IReadOnlyList<string> args)
    {
        int count = Math.Min(args.Count, MaxForwardedArguments);
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, count);
        stream.Write(lenBuf);

        for (int i = 0; i < count; i++)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(args[i] ?? string.Empty);
            int clamped = Math.Min(bytes.Length, MaxArgumentBytes);
            BinaryPrimitives.WriteInt32LittleEndian(lenBuf, clamped);
            stream.Write(lenBuf);
            if (clamped > 0) stream.Write(bytes, 0, clamped);
        }
    }

    internal static string[] ReadArguments(Stream stream)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        if (!ReadExact(stream, lenBuf)) return Array.Empty<string>();
        int count = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (count <= 0 || count > MaxForwardedArguments) return Array.Empty<string>();

        var result = new string[count];
        for (int i = 0; i < count; i++)
        {
            if (!ReadExact(stream, lenBuf)) return result[..i];
            int byteLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
            if (byteLen < 0 || byteLen > MaxArgumentBytes) return result[..i];
            if (byteLen == 0)
            {
                result[i] = string.Empty;
                continue;
            }
            byte[] buf = new byte[byteLen];
            if (!ReadExact(stream, buf)) return result[..i];
            result[i] = Encoding.UTF8.GetString(buf);
        }
        return result;
    }

    static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        int readTotal = 0;
        while (readTotal < buffer.Length)
        {
            int n = stream.Read(buffer[readTotal..]);
            if (n <= 0) return false;
            readTotal += n;
        }
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { }
        try { _unixListener?.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }
        if (_socketPath is not null)
        {
            try { if (File.Exists(_socketPath)) File.Delete(_socketPath); } catch { }
        }
        if (_mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _mutex.Dispose();
        }
        _lockFile?.Dispose();
    }
}
