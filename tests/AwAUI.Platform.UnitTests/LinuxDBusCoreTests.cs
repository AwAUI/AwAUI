using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AwAUI.Linux.Shared;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// 共享 D-Bus 栈合并 X11 / Wayland 私有实现后新增的行为：大端解码、UNIX_FDS 头、宽松访问器、
/// 地址规范化、连接失败的诊断、读取线程的异常隔离与关闭回调、远端错误与调用超时。
/// </summary>
public class LinuxDBusCoreTests
{
    [Fact]
    public void Big_endian_messages_are_decoded()
    {
        // 手工构造大端方法返回：body = "s" "hi"、uint32 7
        var header = new MemoryStream();
        void W(params byte[] b) => header.Write(b, 0, b.Length);
        void Pad8() { while (header.Length % 8 != 0) header.WriteByte(0); }

        var fields = new MemoryStream();
        // (REPLY_SERIAL, v:u 42)
        fields.Write(new byte[] { 5, 1, (byte)'u', 0, 0, 0, 0, 42 });
        // (SIGNATURE, v:g "su")
        fields.Write(new byte[] { 8, 1, (byte)'g', 0, 2, (byte)'s', (byte)'u', 0 });
        byte[] fieldBytes = fields.ToArray();

        byte[] body = { 0, 0, 0, 2, (byte)'h', (byte)'i', 0, 0, 0, 0, 0, 7 };
        W((byte)'B', 2, 0, 1);
        W(0, 0, 0, (byte)body.Length);
        W(0, 0, 0, 9);
        W(0, 0, 0, (byte)fieldBytes.Length);
        W(fieldBytes);
        Pad8();
        W(body);
        byte[] bytes = header.ToArray();

        Assert.Equal(bytes.Length, LinuxDBusWire.GetTotalLength(bytes[..16]));
        var msg = LinuxDBusWire.Decode(bytes);
        Assert.Equal(LinuxDBusMessageType.MethodReturn, msg.Type);
        Assert.Equal(9u, msg.Serial);
        Assert.Equal(42u, msg.ReplySerial);
        Assert.Equal("su", msg.BodySignature);
        Assert.Equal("hi", msg.Body[0].AsString());
        Assert.Equal(7u, msg.Body[1].AsUInt32());
    }

    [Fact]
    public void Unix_fds_header_and_wide_integers_round_trip()
    {
        var msg = LinuxDBusMessage.Signal("/a", "org.example.I", "S",
            LinuxDBusValue.Int64(long.MinValue), LinuxDBusValue.UInt64(ulong.MaxValue),
            LinuxDBusValue.Int16(short.MinValue), LinuxDBusValue.UnixFd(2));
        msg.Serial = 3;
        msg.UnixFds = 1;
        var decoded = LinuxDBusWire.Decode(LinuxDBusWire.Encode(msg));
        Assert.Equal(1u, decoded.UnixFds);
        Assert.Equal("xtnh", decoded.BodySignature);
        Assert.Equal(long.MinValue, decoded.Body[0].AsInt64());
        Assert.Equal(ulong.MaxValue, decoded.Body[1].AsUInt64());
        Assert.Equal(short.MinValue, decoded.Body[2].AsInt16());
        Assert.Equal(2u, decoded.Body[3].AsUInt32());
    }

    [Fact]
    public void Accessors_are_lenient_and_widen_integers()
    {
        Assert.Equal("", LinuxDBusValue.Int32(5).AsString());
        Assert.Equal(0, LinuxDBusValue.String("5").AsInt32());
        Assert.False(LinuxDBusValue.Int32(1).AsBoolean());
        Assert.Equal(-2, LinuxDBusValue.Int16(-2).AsInt32());
        Assert.Equal(65530, LinuxDBusValue.UInt16(65530).AsInt32());
        Assert.Equal(7L, LinuxDBusValue.Byte(7).AsInt64());
        Assert.Equal(4_000_000_000d, LinuxDBusValue.UInt32(4_000_000_000u).AsDouble());
        Assert.Equal(-3d, LinuxDBusValue.Int64(-3).AsDouble());
        Assert.Equal(1.5, LinuxDBusValue.Double(1.5).AsDouble());
        Assert.Equal("i", LinuxDBusValue.Variant(LinuxDBusValue.Int32(1)).Inner!.Signature);
        Assert.Equal("{sv}", LinuxDBusValue.EmptyArray("{sv}").ElementType);
        Assert.Null(LinuxDBusValue.Int32(1).ElementType);
    }

    [Fact]
    public void Value_construction_is_validated()
    {
        Assert.Throws<ArgumentException>(() => LinuxDBusValue.Struct());
        Assert.Throws<ArgumentException>(() => LinuxDBusValue.DictEntry(
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(1)), LinuxDBusValue.Int32(2)));
        Assert.Throws<LinuxDBusException>(() => LinuxDBusValue.EmptyArray("("));
        var writer = new LinuxDBusWriter();
        Assert.Throws<LinuxDBusException>(() => writer.WriteValue(LinuxDBusValue.ObjectPath("not/absolute")));
    }

    [Fact]
    public void Bare_a11y_addresses_are_normalized()
    {
        Assert.Equal("unix:path=/tmp/at-spi/bus", LinuxDBusAddress.Normalize("/tmp/at-spi/bus"));
        Assert.Equal("unix:abstract=/tmp/x", LinuxDBusAddress.Normalize("unix:abstract=/tmp/x"));
        Assert.Null(LinuxDBusAddress.Normalize(""));
        Assert.Null(LinuxDBusAddress.Normalize(null));
        Assert.True(LinuxDBusAddress.TryParse("unix:abstract=/tmp/x,guid=1", out var a));
        Assert.Equal("unix:abstract=/tmp/x", a!.ToString());
    }

    [Fact]
    public void Connecting_to_a_missing_socket_fails_with_a_reason()
    {
        var stream = LinuxDBusTransport.TryConnect(new LinuxDBusAddress("/nonexistent/awaui-dbus-test", isAbstract: false), out string? error);
        Assert.Null(stream);
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Null(LinuxDBusTransport.TryConnectBus("tcp:host=localhost,port=1", 100, out error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Reading_from_a_closed_stream_returns_null()
    {
        Assert.Null(LinuxDBusWire.ReadMessage(new MemoryStream()));
        var msg = LinuxDBusMessage.MethodCall("d", "/p", "i", "m", LinuxDBusValue.String("x"));
        msg.Serial = 1;
        byte[] bytes = LinuxDBusWire.Encode(msg);
        Assert.Null(LinuxDBusWire.ReadMessage(new MemoryStream(bytes, 0, bytes.Length - 1)));
    }

    [Fact]
    public void Reader_isolates_handler_failures_reports_close_and_serves_calls()
    {
        using var pair = SocketPair.Create();
        if (pair is null) return; // 临时目录路径过长时跳过

        var bus = pair.Server;
        using var client = new LinuxDBusClient(pair.Client);
        int seen = 0;
        Exception? closedWith = new InvalidOperationException("not closed");
        using var closed = new ManualResetEventSlim(false);
        client.StartReader(m =>
        {
            Interlocked.Increment(ref seen);
            throw new InvalidOperationException("handler bug");
        }, e => { closedWith = e; closed.Set(); });

        // 两个信号：第一个的处理器抛出也不能终止读取线程
        for (uint serial = 1; serial <= 2; serial++)
        {
            var signal = LinuxDBusMessage.Signal("/x", "org.example.I", "Ping");
            signal.Serial = serial;
            Write(bus, signal);
        }

        // 读取线程运行时的调用：回复经读取线程分发给等待者；错误回复由 CallChecked 抛出
        string? slowMember = null;
        var server = new Thread(() =>
        {
            var call = LinuxDBusWire.ReadMessage(bus)!;
            var error = LinuxDBusMessage.Error(call.Serial, "org.example.Error.Nope", "nope");
            error.Serial = 10;
            Write(bus, error);
            slowMember = LinuxDBusWire.ReadMessage(bus)?.Member; // 第二次调用不回复 → 超时
        }) { IsBackground = true };
        server.Start();

        var ex = Assert.Throws<LinuxDBusRemoteException>(() =>
            client.CallChecked(LinuxDBusMessage.MethodCall("org.example", "/x", "org.example.I", "Fail"), 2000));
        Assert.Equal("org.example.Error.Nope", ex.ErrorName);
        Assert.Equal("nope", ex.Message);
        Assert.Throws<LinuxDBusException>(() =>
            client.Call(LinuxDBusMessage.MethodCall("org.example", "/x", "org.example.I", "Slow"), 100));
        server.Join(2000);
        Assert.Equal("Slow", slowMember);

        SpinWait.SpinUntil(() => Volatile.Read(ref seen) >= 2, 2000);
        Assert.Equal(2, Volatile.Read(ref seen));
        Assert.False(client.IsClosed);

        pair.Server.Dispose();
        Assert.True(closed.Wait(2000));
        Assert.Null(closedWith); // 对端正常关闭不是错误
        Assert.True(client.IsClosed);
    }

    static void Write(Stream stream, LinuxDBusMessage message)
    {
        byte[] bytes = LinuxDBusWire.Encode(message);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    sealed class SocketPair : IDisposable
    {
        readonly string _directory;

        SocketPair(string directory, Stream client, Stream server)
        {
            _directory = directory;
            Client = client;
            Server = server;
        }

        public Stream Client { get; }
        public Stream Server { get; }

        public static SocketPair? Create()
        {
            string directory = Path.Combine(Path.GetTempPath(), "awaui-dbus-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory, "bus");
            if (Encoding.UTF8.GetByteCount(path) > 100) return null;
            Directory.CreateDirectory(directory);
            using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(1);
            var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(path));
            var server = listener.Accept();
            return new SocketPair(directory, new NetworkStream(client, ownsSocket: true), new NetworkStream(server, ownsSocket: true));
        }

        public void Dispose()
        {
            try { Client.Dispose(); } catch { }
            try { Server.Dispose(); } catch { }
            try { Directory.Delete(_directory, true); } catch { }
        }
    }
}
