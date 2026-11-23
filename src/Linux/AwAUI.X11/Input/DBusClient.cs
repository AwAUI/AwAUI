using System;
using System.IO;
using System.Text;
using System.Threading;

namespace AwAUI.X11;

/// <summary>SASL 认证被拒绝或不符合预期。</summary>
internal sealed class DBusAuthException : Exception
{
    public DBusAuthException(string message) : base(message) { }
}

/// <summary>
/// 纯 C# D-Bus 客户端（无 libdbus、无 NuGet）。负责序列号、SASL EXTERNAL 认证、同步方法调用、
/// 事件 / 方法回复的发送，以及一个读取线程把入站消息交给回调。传输只是一个 <see cref="Stream"/>，
/// 因此单测可以用进程内 socket 驱动一个假总线。
/// <para>
/// 同步 <see cref="Call(DBusMessage, int)"/> 只能在 <see cref="StartReader"/> 之前使用（连接阶段）；
/// 进入服务阶段后所有读取都在读取线程上。
/// </para>
/// </summary>
internal sealed class DBusClient : IDisposable
{
    readonly Stream _stream;
    readonly object _writeLock = new object();
    readonly object _stateLock = new object();
    uint _serial;
    Thread? _reader;
    volatile bool _closed;
    Action<DBusMessage>? _onMessage;
    Action<Exception?>? _onClosed;

    public DBusClient(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    /// <summary>Hello 之后的总线唯一名（如 <c>:1.42</c>）。</summary>
    public string? UniqueName { get; private set; }

    public bool IsClosed => _closed;

    /// <summary>
    /// 执行 SASL EXTERNAL 握手。首包是 NUL + <c>AUTH EXTERNAL &lt;hex(uid)&gt;</c>；服务器回复
    /// <c>OK</c> 后发送 <c>BEGIN</c>。失败抛出 <see cref="DBusAuthException"/>。
    /// </summary>
    public void Authenticate(string uid, int timeoutMs = 5000)
    {
        if (uid is null) throw new ArgumentNullException(nameof(uid));
        SetReadTimeout(timeoutMs);
        WriteRaw(DBusAuth.BuildExternalInitialBytes(uid));
        string? line = ReadLine();
        var reply = DBusAuth.ParseReply(line);
        if (reply.Kind != DBusAuthReplyKind.Ok)
        {
            throw new DBusAuthException(reply.Kind == DBusAuthReplyKind.Rejected
                ? $"D-Bus EXTERNAL authentication was rejected (offered: {reply.Mechanisms ?? "none"})."
                : $"Unexpected D-Bus authentication reply: {line ?? "<closed>"}.");
        }
        WriteRaw(DBusAuth.BuildBeginBytes());
    }

    /// <summary>发送一条消息；序列号为 0 时自动分配。写入是线程安全的。</summary>
    public void Send(DBusMessage message)
    {
        if (message is null) throw new ArgumentNullException(nameof(message));
        byte[] bytes;
        lock (_writeLock)
        {
            if (_closed) throw new ObjectDisposedException(nameof(DBusClient));
            if (message.Serial == 0) message.Serial = NextSerial();
            bytes = DBusMessageCodec.Encode(message);
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush();
        }
    }

    /// <summary>同步调用并等待匹配的回复；错误回复抛出 <see cref="DBusRemoteException"/>。仅连接阶段可用。</summary>
    public DBusMessage Call(DBusMessage call, int timeoutMs = 5000)
    {
        if (call is null) throw new ArgumentNullException(nameof(call));
        lock (_stateLock)
        {
            if (_reader is not null)
                throw new InvalidOperationException("Synchronous D-Bus calls must happen before the reader thread starts.");
        }
        int previous = SetReadTimeout(timeoutMs);
        try
        {
            Send(call);
            uint serial = call.Serial;
            while (true)
            {
                var message = DBusMessageStream.Read(_stream);
                if (message.HasReplySerial && message.ReplySerial == serial)
                {
                    if (message.Type == DBusMessageType.Error)
                        throw new DBusRemoteException(message.ErrorName ?? "org.freedesktop.DBus.Error.Failed",
                            message.Body.Count > 0 && message.Body[0].Signature == "s"
                                ? message.Body[0].AsString()
                                : (message.ErrorName ?? "D-Bus call failed"));
                    return message;
                }
                // 连接阶段收到的信号 / 其他调用直接忽略
            }
        }
        finally
        {
            SetReadTimeout(previous);
        }
    }

    public DBusMessage Call(string destination, string path, string iface, string member,
        int timeoutMs = 5000, params DBusValue[] body) =>
        Call(DBusMessage.MethodCall(destination, path, iface, member, body), timeoutMs);

    /// <summary>org.freedesktop.DBus.Hello，设置并返回 <see cref="UniqueName"/>。</summary>
    public string Hello(int timeoutMs = 5000)
    {
        var reply = Call(DBusMessage.MethodCall(X11AccessibilityInterfaces.DBusService, X11AccessibilityInterfaces.DBusPath,
            X11AccessibilityInterfaces.DBusService, "Hello"), timeoutMs);
        if (reply.Body.Count == 0 || reply.Body[0].Signature != "s")
            throw new DBusProtocolException("Hello reply did not contain a bus name.");
        UniqueName = reply.Body[0].AsString();
        return UniqueName;
    }

    /// <summary>向会话总线上的 org.a11y.Bus 查询无障碍总线地址。</summary>
    public string GetA11yBusAddress(int timeoutMs = 5000)
    {
        var reply = Call(DBusMessage.MethodCall(X11AccessibilityInterfaces.A11yBusService, X11AccessibilityInterfaces.A11yBusPath,
            X11AccessibilityInterfaces.A11yBusService, "GetAddress"), timeoutMs);
        if (reply.Body.Count == 0 || reply.Body[0].Signature != "s")
            throw new DBusProtocolException("org.a11y.Bus.GetAddress did not return a string.");
        return reply.Body[0].AsString();
    }

    /// <summary>添加匹配规则（org.freedesktop.DBus.AddMatch）。</summary>
    public void AddMatch(string rule, int timeoutMs = 5000)
    {
        if (rule is null) throw new ArgumentNullException(nameof(rule));
        Call(DBusMessage.MethodCall(X11AccessibilityInterfaces.DBusService, X11AccessibilityInterfaces.DBusPath,
            X11AccessibilityInterfaces.DBusService, "AddMatch", DBusValue.String(rule)), timeoutMs);
    }

    /// <summary>发送方法回复；调用方带 NoReplyExpected 时忽略。</summary>
    public void Reply(DBusMessage call, params DBusValue[] body)
    {
        if (call is null) throw new ArgumentNullException(nameof(call));
        if ((call.Flags & DBusMessageFlags.NoReplyExpected) != 0) return;
        Send(DBusMessage.MethodReturn(call.Serial, body));
    }

    /// <summary>发送错误回复；调用方带 NoReplyExpected 时忽略。</summary>
    public void ReplyError(DBusMessage call, string errorName, string text)
    {
        if (call is null) throw new ArgumentNullException(nameof(call));
        if ((call.Flags & DBusMessageFlags.NoReplyExpected) != 0) return;
        Send(DBusMessage.Error(call.Serial, errorName, text));
    }

    /// <summary>发送信号（不指定目的地；总线填充 sender）。</summary>
    public void EmitSignal(string path, string iface, string member, params DBusValue[] body) =>
        Send(DBusMessage.Signal(path, iface, member, body));

    /// <summary>发出不等待回复的方法调用（例如 Registry.Embed）。</summary>
    public void SendCallNoReply(string destination, string path, string iface, string member,
        params DBusValue[] body)
    {
        var message = DBusMessage.MethodCall(destination, path, iface, member, body);
        message.Flags |= DBusMessageFlags.NoReplyExpected;
        Send(message);
    }

    /// <summary>启动读取线程；<paramref name="onMessage"/> 在读取线程上调用，应自行封送到 UI 线程。</summary>
    public void StartReader(Action<DBusMessage> onMessage, Action<Exception?>? onClosed = null)
    {
        if (onMessage is null) throw new ArgumentNullException(nameof(onMessage));
        lock (_stateLock)
        {
            if (_reader is not null) throw new InvalidOperationException("The D-Bus reader thread is already running.");
            if (_closed) throw new ObjectDisposedException(nameof(DBusClient));
            _onMessage = onMessage;
            _onClosed = onClosed;
            SetReadTimeout(Timeout.Infinite);
            _reader = new Thread(ReaderLoop)
            {
                IsBackground = true,
                Name = "AwAUI D-Bus reader",
            };
            _reader.Start();
        }
    }

    public void Dispose()
    {
        Thread? reader;
        lock (_stateLock)
        {
            if (_closed) return;
            _closed = true;
            reader = _reader;
            _reader = null;
        }
        try { _stream.Dispose(); } catch { }
        if (reader is not null && reader != Thread.CurrentThread)
        {
            try { reader.Join(500); } catch { }
        }
    }

    void ReaderLoop()
    {
        Exception? error = null;
        try
        {
            while (!_closed)
            {
                var message = DBusMessageStream.Read(_stream);
                var callback = _onMessage;
                if (callback is null) continue;
                try { callback(message); }
                catch
                {
                    // 单个消息的处理错误不能终止整条连接
                }
            }
        }
        catch (Exception e)
        {
            if (!_closed) error = e;
        }
        finally
        {
            bool notify = !_closed;
            _closed = true;
            if (notify)
            {
                try { _stream.Dispose(); } catch { }
            }
            var closed = _onClosed;
            if (closed is not null)
            {
                try { closed(error); } catch { }
            }
        }
    }

    uint NextSerial()
    {
        uint serial = unchecked(++_serial);
        if (serial == 0) serial = unchecked(++_serial);
        return serial;
    }

    void WriteRaw(byte[] bytes)
    {
        lock (_writeLock)
        {
            if (_closed) throw new ObjectDisposedException(nameof(DBusClient));
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush();
        }
    }

    string? ReadLine()
    {
        var builder = new StringBuilder(64);
        while (builder.Length < 16 * 1024)
        {
            int value = _stream.ReadByte();
            if (value < 0) return builder.Length == 0 ? null : builder.ToString();
            if (value == '\n') return builder.ToString();
            builder.Append((char)value);
        }
        throw new DBusProtocolException("D-Bus authentication reply line is too long.");
    }

    int SetReadTimeout(int milliseconds)
    {
        try
        {
            if (!_stream.CanTimeout) return Timeout.Infinite;
            int previous = _stream.ReadTimeout;
            _stream.ReadTimeout = milliseconds;
            return previous;
        }
        catch (InvalidOperationException)
        {
            return Timeout.Infinite;
        }
    }
}
