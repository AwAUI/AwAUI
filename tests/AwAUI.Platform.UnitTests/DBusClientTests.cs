using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AwAUI.Linux.Shared;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// 客户端 ↔ 进程内假总线：Unix 域套接字（macOS 上可用）上的 SASL EXTERNAL 握手、
/// Hello、GetAddress、同步回复、入站信号分发与出站信号。
/// </summary>
public class DBusClientTests
{
    [Fact]
    public void Client_talks_to_a_fake_bus_over_a_unix_socket()
    {
        string directory = Path.Combine(Path.GetTempPath(), "awaui-dbus-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "bus");
        if (Encoding.UTF8.GetByteCount(path) > 100)
        {
            Directory.Delete(directory, true);
            return; // 临时目录路径过长时跳过（不应发生在常规环境）
        }

        Exception? serverError = null;
        string? receivedMember = null;
        string? receivedSignalBody = null;
        using var serverReady = new ManualResetEventSlim(false);
        using var clientSignal = new ManualResetEventSlim(false);
        using var serverGotSignal = new ManualResetEventSlim(false);
        LinuxDBusMessage? pushed = null;
        LinuxDBusMessage? lastMessage = null;
        int messageCount = 0;

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);

        var serverThread = new Thread(() =>
        {
            try
            {
                using var accepted = listener.Accept();
                using var stream = new NetworkStream(accepted, ownsSocket: false);

                // SASL：NUL + AUTH EXTERNAL hex(uid)
                var firstLine = new StringBuilder();
                int nul = stream.ReadByte();
                if (nul != 0) throw new InvalidOperationException("Missing SASL NUL preamble.");
                while (true)
                {
                    int b = stream.ReadByte();
                    if (b < 0) throw new EndOfStreamException();
                    if (b == '\n') break;
                    firstLine.Append((char)b);
                }
                if (!firstLine.ToString().StartsWith("AUTH EXTERNAL 31303030", StringComparison.Ordinal))
                    throw new InvalidOperationException("Unexpected AUTH line: " + firstLine);

                WriteAscii(stream, "OK 0123456789abcdef\r\n");
                var begin = ReadLine(stream);
                if (begin != "BEGIN") throw new InvalidOperationException("Unexpected auth command: " + begin);

                var hello = LinuxDBusWire.ReadMessage(stream)!;
                if (hello.Member != "Hello") throw new InvalidOperationException("Expected Hello.");
                var helloReply = LinuxDBusMessage.MethodReturn(hello.Serial, LinuxDBusValue.String(":1.42"));
                helloReply.Serial = 1;
                WriteMessage(stream, helloReply);

                var getAddress = LinuxDBusWire.ReadMessage(stream)!;
                if (getAddress.Member != "GetAddress") throw new InvalidOperationException("Expected GetAddress.");
                var addressReply = LinuxDBusMessage.MethodReturn(getAddress.Serial,
                    LinuxDBusValue.String("unix:path=/tmp/fake-at-spi-bus,guid=deadbeef"));
                addressReply.Serial = 2;
                WriteMessage(stream, addressReply);

                var addMatch = LinuxDBusWire.ReadMessage(stream)!;
                if (addMatch.Member != "AddMatch") throw new InvalidOperationException("Expected AddMatch.");
                var matchReply = LinuxDBusMessage.MethodReturn(addMatch.Serial);
                matchReply.Serial = 4;
                WriteMessage(stream, matchReply);
                serverReady.Set();

                var signal = LinuxDBusMessage.Signal("/org/a11y/atspi/accessible/n1",
                    "org.a11y.atspi.Event.Object", "StateChanged",
                    LinuxDBusValue.String("focused"), LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(0),
                    LinuxDBusValue.Variant(LinuxDBusValue.Int32(1)), LinuxDBusValue.EmptyArray("{sv}"));
                signal.Serial = 3;
                WriteMessage(stream, signal);

                var emitted = LinuxDBusWire.ReadMessage(stream)!;
                receivedMember = emitted.Member;
                if (emitted.Body.Count > 0) receivedSignalBody = emitted.Body[0].AsString();
                serverGotSignal.Set();
                Thread.Sleep(50);
            }
            catch (Exception e)
            {
                serverError = e;
                serverReady.Set();
            }
        }) { IsBackground = true, Name = "AwAUI fake D-Bus bus" };
        serverThread.Start();

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(path));
            using var stream = new NetworkStream(socket, ownsSocket: false);
            using var client = new LinuxDBusClient(stream);

            client.Authenticate("1000");
            Assert.Equal(":1.42", client.Hello());
            Assert.Equal("unix:path=/tmp/fake-at-spi-bus,guid=deadbeef", client.GetA11yBusAddress());
            client.AddMatch("type='signal',interface='org.a11y.atspi.Event.Object'");

            client.StartReader(message =>
            {
                lastMessage = message;
                Interlocked.Increment(ref messageCount);
                if (message.Type == LinuxDBusMessageType.Signal && message.Member == "StateChanged")
                {
                    pushed = message;
                    clientSignal.Set();
                }
            });

            Assert.True(serverReady.Wait(5000));
            bool gotSignal = clientSignal.Wait(5000);
            Assert.True(gotSignal,
                $"The client did not dispatch the inbound signal (messages={messageCount}, " +
                $"last={(lastMessage is null ? "null" : lastMessage.Type + "/" + lastMessage.Member)}, closed={client.IsClosed}).");
            Assert.Null(serverError);
            Assert.NotNull(pushed);
            Assert.Equal("focused", pushed!.Body[0].AsString());
            Assert.Equal(0, pushed.Body[1].AsInt32());
            Assert.Equal(1, pushed.Body[3].Inner!.AsInt32());

            client.EmitSignal("/org/a11y/atspi/accessible/n1", "org.a11y.atspi.Event.Object", "PropertyChange",
                LinuxDBusValue.String("accessible-name"), LinuxDBusValue.Int32(0),
                LinuxDBusValue.Variant(LinuxDBusValue.String("Hello")), LinuxDBusValue.EmptyArray("{sv}"));

            Assert.True(serverGotSignal.Wait(5000), "The fake bus did not receive the outbound signal.");
            Assert.Equal("PropertyChange", receivedMember);
            Assert.Equal("accessible-name", receivedSignalBody);
        }
        finally
        {
            listener.Dispose();
            serverThread.Join(2000);
            try { File.Delete(path); } catch { }
            try { Directory.Delete(directory, true); } catch { }
        }

        Assert.Null(serverError);
    }

    [Fact]
    public void Rejected_authentication_throws_without_hanging()
    {
        string directory = Path.Combine(Path.GetTempPath(), "awaui-dbus-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "bus");
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        var thread = new Thread(() =>
        {
            try
            {
                using var accepted = listener.Accept();
                using var stream = new NetworkStream(accepted, ownsSocket: false);
                if (stream.ReadByte() != 0) return;
                ReadLine(stream);
                WriteAscii(stream, "REJECTED EXTERNAL\r\n");
                Thread.Sleep(100);
            }
            catch { }
        }) { IsBackground = true };
        thread.Start();
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(path));
            using var stream = new NetworkStream(socket, ownsSocket: false);
            using var client = new LinuxDBusClient(stream);
            Assert.Throws<LinuxDBusAuthException>(() => client.Authenticate("1000"));
        }
        finally
        {
            listener.Dispose();
            thread.Join(1000);
            try { File.Delete(path); } catch { }
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    static void WriteAscii(Stream stream, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    static void WriteMessage(Stream stream, LinuxDBusMessage message)
    {
        byte[] bytes = LinuxDBusWire.Encode(message);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    static string ReadLine(Stream stream)
    {
        var builder = new StringBuilder();
        while (true)
        {
            int b = stream.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            if (b == '\n') return builder.ToString().TrimEnd('\r');
            builder.Append((char)b);
        }
    }
}
