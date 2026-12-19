using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AwAUI.Linux.Shared;
using Microsoft.Win32.SafeHandles;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// Unix fd 传递：SASL 的 NEGOTIATE_UNIX_FD 协商、UNIX_FDS 头与 <c>h</c> 下标的编码、SCM_RIGHTS 控制消息布局。
/// 真正的 sendmsg 只在 Linux 上执行（套接字对 + recvmsg 读回 fd）。
/// </summary>
public unsafe class DBusUnixFdTests
{
    [Fact]
    public void Negotiation_command_and_agreement_are_parsed()
    {
        Assert.Equal("NEGOTIATE_UNIX_FD\r\n", Encoding.ASCII.GetString(LinuxDBusAuth.BuildNegotiateUnixFdBytes()));
        Assert.True(LinuxDBusAuth.IsAgreeUnixFd("AGREE_UNIX_FD"));
        Assert.True(LinuxDBusAuth.IsAgreeUnixFd("AGREE_UNIX_FD\r"));
        Assert.False(LinuxDBusAuth.IsAgreeUnixFd("ERROR \"fd passing not supported\""));
        Assert.False(LinuxDBusAuth.IsAgreeUnixFd(null));
        Assert.False(LinuxDBusAuth.IsAgreeUnixFd("agree_unix_fd"));
    }

    [Fact]
    public void Unix_fds_header_and_h_indexes_survive_encoding()
    {
        var call = LinuxDBusMessage.MethodCall("org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop",
            "org.freedesktop.portal.Email", "ComposeEmail", LinuxDBusValue.String(""),
            LinuxDBusValue.Array("{sv}", [LinuxDBusValue.DictEntry(LinuxDBusValue.String("attachment_fds"),
                LinuxDBusValue.Variant(LinuxDBusValue.Array("h", [LinuxDBusValue.UnixFd(0), LinuxDBusValue.UnixFd(1)])))]));
        call.Serial = 7;
        call.UnixFds = 2;
        byte[] bytes = LinuxDBusWire.Encode(call);

        // 头字段数组里有 UNIX_FDS（代码 9）= 变体 'u' 2
        byte[] field = [9, 1, (byte)'u', 0, 2, 0, 0, 0];
        Assert.True(IndexOf(bytes, field) > 0, "UNIX_FDS header field not found.");

        var decoded = LinuxDBusWire.Decode(bytes);
        Assert.Equal(2u, decoded.UnixFds);
        Assert.Equal("sa{sv}", decoded.BodySignature);
        var fds = decoded.Body[1].Items[0].Items[1].Inner!;
        Assert.Equal("ah", fds.Signature);
        Assert.Equal([0u, 1u], fds.Items.Select(v => v.AsUInt32()).ToArray());
        Assert.All(fds.Items, v => Assert.Equal("h", v.Signature));
    }

    [Fact]
    public void Messages_without_fds_carry_no_unix_fds_header()
    {
        var call = LinuxDBusMessage.MethodCall("a.b", "/a", "a.b", "M", LinuxDBusValue.String("x"));
        call.Serial = 1;
        byte[] bytes = LinuxDBusWire.Encode(call);
        Assert.Equal(-1, IndexOf(bytes, [9, 1, (byte)'u', 0]));
        Assert.Equal(0u, LinuxDBusWire.Decode(bytes).UnixFds);
    }

    [Theory]
    [InlineData(8, new[] { 5 }, 24, 20)]
    [InlineData(8, new[] { 5, 6, 7 }, 32, 28)]
    [InlineData(4, new[] { 5 }, 16, 16)]
    [InlineData(4, new[] { 5, 6, 7 }, 24, 24)]
    public void Rights_control_message_follows_the_linux_cmsghdr_layout(int sizeOfSizeT, int[] fds, int space, int length)
    {
        byte[] control = LinuxDBusUnixFds.BuildRightsControl(fds, sizeOfSizeT);
        Assert.Equal(space, control.Length); // CMSG_SPACE(4n)
        Assert.Equal(length, BitConverter.ToInt32(control, 0)); // cmsg_len = CMSG_LEN(4n)
        if (sizeOfSizeT == 8) Assert.Equal(0, BitConverter.ToInt32(control, 4));
        Assert.Equal(1, BitConverter.ToInt32(control, sizeOfSizeT)); // SOL_SOCKET
        Assert.Equal(1, BitConverter.ToInt32(control, sizeOfSizeT + 4)); // SCM_RIGHTS
        int header = sizeOfSizeT == 8 ? 16 : 12;
        for (int i = 0; i < fds.Length; i++) Assert.Equal(fds[i], BitConverter.ToInt32(control, header + i * 4));
    }

    [Fact]
    public void Rights_control_message_rejects_invalid_input()
    {
        Assert.Throws<ArgumentException>(() => LinuxDBusUnixFds.BuildRightsControl([], 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => LinuxDBusUnixFds.BuildRightsControl([1], 2));
    }

    [Fact]
    public void Sending_fds_requires_a_negotiated_socket()
    {
        using var stream = new MemoryStream();
        using var client = new LinuxDBusClient(stream);
        Assert.False(client.UnixFdsNegotiated);
        using var handle = new SafeFileHandle(IntPtr.Zero, ownsHandle: false);
        var message = LinuxDBusMessage.MethodCall("a.b", "/a", "a.b", "M", LinuxDBusValue.UnixFd(0));
        Assert.Throws<LinuxDBusException>(() => client.SendWithUnixFds(message, [handle]));

        // 没有 fd 时等同于普通发送
        client.SendWithUnixFds(LinuxDBusMessage.MethodCall("a.b", "/a", "a.b", "M"), []);
        Assert.True(stream.Length > 0);
    }

    [Theory]
    [InlineData("AGREE_UNIX_FD", true)]
    [InlineData("ERROR \"not supported\"", false)]
    public void Negotiation_happens_between_ok_and_begin(string answer, bool agreed)
    {
        RunFakeBus(stream =>
        {
            Assert.Equal(0, stream.ReadByte());
            Assert.StartsWith("AUTH EXTERNAL", ReadLine(stream));
            WriteAscii(stream, "OK 0123456789abcdef\r\n");
            Assert.Equal("NEGOTIATE_UNIX_FD", ReadLine(stream));
            WriteAscii(stream, answer + "\r\n");
            Assert.Equal("BEGIN", ReadLine(stream));
        }, client =>
        {
            client.Authenticate("1000", negotiateUnixFds: true);
            Assert.Equal(agreed, client.UnixFdsNegotiated);
        });
    }

    [Fact]
    public void Negotiation_is_not_requested_by_default()
    {
        RunFakeBus(stream =>
        {
            Assert.Equal(0, stream.ReadByte());
            ReadLine(stream);
            WriteAscii(stream, "OK 0123456789abcdef\r\n");
            Assert.Equal("BEGIN", ReadLine(stream));
        }, client =>
        {
            client.Authenticate("1000");
            Assert.False(client.UnixFdsNegotiated);
        });
    }

    /// <summary>真实的 SCM_RIGHTS：fd 随消息第一个字节到达，接收端能读出被分享文件的内容。</summary>
    [Fact]
    public void Linux_sendmsg_attaches_the_fds_to_the_message()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return;
        string file = Path.GetTempFileName();
        File.WriteAllText(file, "shared via fd");
        int[] pair = new int[2];
        Assert.Equal(0, socketpair(1 /* AF_UNIX */, 1 /* SOCK_STREAM */, 0, pair));
        try
        {
            using var sender = new Socket(new SafeSocketHandle((IntPtr)pair[0], ownsHandle: true));
            using var handle = File.OpenHandle(file);
            var call = LinuxDBusMessage.MethodCall("a.b", "/a", "a.b", "M", LinuxDBusValue.UnixFd(0));
            call.Serial = 3;
            call.UnixFds = 1;
            byte[] bytes = LinuxDBusWire.Encode(call);
            LinuxDBusUnixFds.Send(sender, bytes, [(int)handle.DangerousGetHandle()]);

            var buffer = new byte[bytes.Length];
            byte[] control = new byte[64];
            nint received;
            fixed (byte* data = buffer)
            fixed (byte* cmsg = control)
            {
                var iov = new IoVec { Base = data, Length = (nuint)buffer.Length };
                var header = new MsgHdr { Iov = &iov, IovLength = 1, Control = cmsg, ControlLength = (nuint)control.Length };
                received = recvmsg(pair[1], &header, 0);
            }
            Assert.Equal(bytes.Length, (int)received);
            Assert.Equal(bytes, buffer);
            Assert.Equal(1, BitConverter.ToInt32(control, sizeof(nuint))); // SOL_SOCKET
            Assert.Equal(1, BitConverter.ToInt32(control, sizeof(nuint) + 4)); // SCM_RIGHTS
            int fd = BitConverter.ToInt32(control, sizeof(nuint) == 8 ? 16 : 12);
            using var receivedHandle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
            using var reader = new FileStream(receivedHandle, FileAccess.Read);
            reader.Seek(0, SeekOrigin.Begin);
            Assert.Equal("shared via fd", new StreamReader(reader).ReadToEnd());
        }
        finally
        {
            close(pair[1]);
            File.Delete(file);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IoVec
    {
        public void* Base;
        public nuint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MsgHdr
    {
        public void* Name;
        public uint NameLength;
        public IoVec* Iov;
        public nuint IovLength;
        public void* Control;
        public nuint ControlLength;
        public int Flags;
    }

    [DllImport("libc", SetLastError = true)]
    static extern int socketpair(int domain, int type, int protocol, int[] fds);

    [DllImport("libc", SetLastError = true)]
    static extern nint recvmsg(int socket, MsgHdr* message, int flags);

    [DllImport("libc")]
    static extern int close(int fd);

    static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
        return -1;
    }

    static void RunFakeBus(Action<NetworkStream> server, Action<LinuxDBusClient> client)
    {
        string directory = Path.Combine(Path.GetTempPath(), "awaui-fd-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "bus");
        Exception? serverError = null;
        using var clientDone = new ManualResetEventSlim(false);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        var thread = new Thread(() =>
        {
            try
            {
                using var accepted = listener.Accept();
                using var stream = new NetworkStream(accepted, ownsSocket: false);
                server(stream);
                // 客户端认证结束后才关闭：macOS 上对端已关闭的套接字设置超时会报 EINVAL
                clientDone.Wait(5000);
            }
            catch (Exception e) { serverError = e; }
        }) { IsBackground = true };
        thread.Start();
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(path));
            using var stream = new NetworkStream(socket, ownsSocket: false);
            using var dbus = new LinuxDBusClient(stream);
            try { client(dbus); }
            finally { clientDone.Set(); }
            Assert.True(thread.Join(5000), "The fake bus did not finish.");
            Assert.Null(serverError);
        }
        finally
        {
            listener.Dispose();
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    static string ReadLine(Stream stream)
    {
        var sb = new StringBuilder();
        while (true)
        {
            int b = stream.ReadByte();
            if (b < 0 || b == '\n') return sb.ToString();
            if (b != '\r') sb.Append((char)b);
        }
    }

    static void WriteAscii(Stream stream, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }
}
