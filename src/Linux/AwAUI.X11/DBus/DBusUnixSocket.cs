using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AwAUI.X11;

/// <summary>
/// Linux Unix 域套接字传输（路径与抽象命名空间）。直接用 libc 的 socket/connect/read/write，
/// 因此 netstandard2.0 上也不需要 <c>UnixDomainSocketEndPoint</c>。只在 Linux 上工作；
/// 其他系统 <see cref="TryConnect"/> 返回 null（桥随之关闭）。
/// </summary>
internal static unsafe class DBusUnixSocket
{
    const int AF_UNIX = 1;
    const int SOCK_STREAM = 1;
    const int SOCK_CLOEXEC = 0x80000;
    const int EINTR = 4;
    const int EAGAIN = 11;
    const int SHUT_RDWR = 2;

    [DllImport("libc", EntryPoint = "socket", ExactSpelling = true, SetLastError = true)]
    static extern int Socket(int domain, int type, int protocol);

    [DllImport("libc", EntryPoint = "connect", ExactSpelling = true, SetLastError = true)]
    static extern int Connect(int socket, byte* address, uint addressLength);

    [DllImport("libc", EntryPoint = "close", ExactSpelling = true)]
    static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "shutdown", ExactSpelling = true)]
    static extern int Shutdown(int socket, int how);

    [DllImport("libc", EntryPoint = "getuid", ExactSpelling = true)]
    static extern uint GetUidNative();

    /// <summary>当前进程的 uid（SASL EXTERNAL 用）。</summary>
    public static uint GetUid() => GetUidNative();

    /// <summary>连接 D-Bus 服务器的 unix 套接字；失败返回 null，绝不抛异常。</summary>
    public static Stream? TryConnect(DBusAddress address, out string? error)
    {
        error = null;
        if (address is null) { error = "No D-Bus address."; return null; }
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            error = "Unix D-Bus sockets are only available on Linux.";
            return null;
        }

        int fd = -1;
        try
        {
            fd = Socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
            if (fd < 0) fd = Socket(AF_UNIX, SOCK_STREAM, 0);
            if (fd < 0)
            {
                error = $"socket(AF_UNIX) failed (errno {Marshal.GetLastWin32Error()}).";
                return null;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(address.Value);
            if (bytes.Length == 0)
            {
                error = "The D-Bus socket address is empty.";
                Close(fd);
                return null;
            }

            // sockaddr_un：sa_family_t（2 字节）+ char sun_path[108]
            var sockaddr = new byte[2 + 108];
            // sa_family_t 使用本机字节序
            if (BitConverter.IsLittleEndian)
            {
                sockaddr[0] = (byte)(AF_UNIX & 0xFF);
                sockaddr[1] = (byte)((AF_UNIX >> 8) & 0xFF);
            }
            else
            {
                sockaddr[0] = (byte)((AF_UNIX >> 8) & 0xFF);
                sockaddr[1] = (byte)(AF_UNIX & 0xFF);
            }
            uint length;
            if (address.Kind == DBusAddressKind.UnixAbstract)
            {
                // Linux 抽象命名空间：sun_path[0] = NUL，后面紧跟名字，长度不含结尾 NUL
                if (bytes.Length > 107) { error = "D-Bus abstract socket name is too long."; Close(fd); return null; }
                Array.Copy(bytes, 0, sockaddr, 3, bytes.Length);
                length = (uint)(2 + 1 + bytes.Length);
            }
            else
            {
                if (bytes.Length > 107) { error = "D-Bus socket path is too long."; Close(fd); return null; }
                Array.Copy(bytes, 0, sockaddr, 2, bytes.Length);
                length = (uint)(2 + bytes.Length + 1);
            }

            int result;
            fixed (byte* pointer = sockaddr)
            {
                result = Connect(fd, pointer, length);
            }
            if (result != 0)
            {
                error = $"connect('{address.Value}') failed (errno {Marshal.GetLastWin32Error()}).";
                Close(fd);
                return null;
            }
            var stream = new UnixSocketStream(fd);
            fd = -1;
            return stream;
        }
        catch (Exception e)
        {
            error = e.Message;
            if (fd >= 0) Close(fd);
            return null;
        }
    }

    internal static int ShutdownAndClose(int fd)
    {
        if (fd < 0) return 0;
        Shutdown(fd, SHUT_RDWR);
        return Close(fd);
    }

    internal static bool IsInterrupted(int errno) => errno == EINTR || errno == EAGAIN;
}

/// <summary>把一个阻塞的 Unix socket fd 包装成 <see cref="Stream"/>，支持读超时（poll）。</summary>
internal sealed unsafe class UnixSocketStream : Stream
{
    [StructLayout(LayoutKind.Sequential)]
    struct PollFd
    {
        public int fd;
        public short events;
        public short revents;
    }

    const short POLLIN = 0x1;
    const short POLLOUT = 0x4;
    const short POLLERR = 0x8;
    const short POLLHUP = 0x10;
    const short POLLNVAL = 0x20;

    [DllImport("libc", EntryPoint = "read", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr ReadNative(int fd, byte* buffer, UIntPtr count);

    [DllImport("libc", EntryPoint = "write", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr WriteNative(int fd, byte* buffer, UIntPtr count);

    [DllImport("libc", EntryPoint = "poll", ExactSpelling = true, SetLastError = true)]
    static extern int PollNative(PollFd* fds, ulong count, int timeout);

    int _fd;
    int _readTimeout = -1;
    bool _disposed;

    internal UnixSocketStream(int fd)
    {
        _fd = fd;
    }

    public override bool CanRead => !_disposed;

    public override bool CanSeek => false;

    public override bool CanWrite => !_disposed;

    public override bool CanTimeout => true;

    public override int ReadTimeout
    {
        get => _readTimeout;
        set
        {
            if (value < -1) throw new ArgumentOutOfRangeException(nameof(value));
            _readTimeout = value;
        }
    }

    public override int WriteTimeout
    {
        get => -1;
        set { }
    }

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (buffer is null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (count == 0) return 0;
        int fd = _fd;
        if (_disposed || fd < 0) throw new ObjectDisposedException(nameof(UnixSocketStream));
        if (_readTimeout >= 0 && !WaitFor(fd, POLLIN, _readTimeout)) throw new TimeoutException("D-Bus read timed out.");

        while (true)
        {
            IntPtr read;
            fixed (byte* pointer = buffer)
            {
                read = ReadNative(fd, pointer + offset, (UIntPtr)(uint)count);
            }
            long length = read.ToInt64();
            if (length > 0) return (int)length;
            if (length == 0) return 0; // EOF
            int errno = Marshal.GetLastWin32Error();
            if (DBusUnixSocket.IsInterrupted(errno)) continue;
            if (_disposed) return 0;
            throw new IOException($"D-Bus read failed (errno {errno}).");
        }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (buffer is null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        int fd = _fd;
        if (_disposed || fd < 0) throw new ObjectDisposedException(nameof(UnixSocketStream));
        int written = 0;
        while (written < count)
        {
            if (!WaitFor(fd, POLLOUT, -1)) continue;
            IntPtr result;
            fixed (byte* pointer = buffer)
            {
                result = WriteNative(fd, pointer + offset + written, (UIntPtr)(uint)(count - written));
            }
            long length = result.ToInt64();
            if (length > 0) { written += (int)length; continue; }
            int errno = Marshal.GetLastWin32Error();
            if (errno == 4) continue;                    // EINTR
            if (errno == 11) { WaitFor(fd, POLLOUT, -1); continue; } // EAGAIN：等可写
            if (_disposed) throw new ObjectDisposedException(nameof(UnixSocketStream));
            throw new IOException($"D-Bus write failed (errno {errno}).");
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (_disposed) return;
        _disposed = true;
        int fd = _fd;
        _fd = -1;
        if (fd >= 0) DBusUnixSocket.ShutdownAndClose(fd);
        base.Dispose(disposing);
    }

    static bool WaitFor(int fd, short events, int timeout)
    {
        while (true)
        {
            var poll = new PollFd { fd = fd, events = events };
            int result = PollNative(&poll, 1, timeout);
            if (result > 0)
            {
                if ((poll.revents & (POLLERR | POLLHUP | POLLNVAL)) != 0 && (poll.revents & events) == 0)
                    throw new IOException("The D-Bus socket is no longer usable.");
                return (poll.revents & events) != 0;
            }
            if (result == 0) return false;
            int errno = Marshal.GetLastWin32Error();
            if (errno == 4) continue; // EINTR
            throw new IOException($"poll failed (errno {errno}).");
        }
    }
}
