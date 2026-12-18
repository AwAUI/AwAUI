using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Linux.Shared;

internal enum LinuxDBusMessageType : byte
{
    MethodCall = 1,
    MethodReturn = 2,
    Error = 3,
    Signal = 4,
}

[Flags]
internal enum LinuxDBusMessageFlags : byte
{
    None = 0,
    NoReplyExpected = 1,
    NoAutoStart = 2,
}

internal enum LinuxDBusHeaderField : byte
{
    Path = 1,
    Interface = 2,
    Member = 3,
    ErrorName = 4,
    ReplySerial = 5,
    Destination = 6,
    Sender = 7,
    Signature = 8,
    UnixFds = 9,
}

internal sealed class LinuxDBusException : Exception
{
    public LinuxDBusException(string message) : base(message) { }
}

/// <summary>D-Bus 类型化值（零反射、NativeAOT 安全）。</summary>
internal sealed class LinuxDBusValue
{
    public string Signature { get; }
    public byte ByteVal { get; }
    public bool BoolVal { get; }
    public int Int32Val { get; }
    public uint UInt32Val { get; }
    public double DoubleVal { get; }
    public string? StringVal { get; }
    public byte[]? ByteArrayVal { get; }
    public LinuxDBusValue? Inner { get; }
    public IReadOnlyList<LinuxDBusValue> Items { get; }

    LinuxDBusValue(
        string signature,
        byte b = 0,
        bool bo = false,
        int i32 = 0,
        uint u32 = 0,
        double d = 0,
        string? s = null,
        byte[]? bytes = null,
        LinuxDBusValue? inner = null,
        IReadOnlyList<LinuxDBusValue>? items = null)
    {
        Signature = signature;
        ByteVal = b;
        BoolVal = bo;
        Int32Val = i32;
        UInt32Val = u32;
        DoubleVal = d;
        StringVal = s;
        ByteArrayVal = bytes;
        Inner = inner;
        Items = items ?? System.Array.Empty<LinuxDBusValue>();
    }

    public static LinuxDBusValue Byte(byte v) => new("y", b: v);
    public static LinuxDBusValue Boolean(bool v) => new("b", bo: v);
    public static LinuxDBusValue Int32(int v) => new("i", i32: v);
    public static LinuxDBusValue UInt32(uint v) => new("u", u32: v);
    public static LinuxDBusValue Double(double v) => new("d", d: v);
    public static LinuxDBusValue String(string v) => new("s", s: v ?? "");
    public static LinuxDBusValue ObjectPath(string v) => new("o", s: v ?? "/");
    public static LinuxDBusValue TypeSignature(string v) => new("g", s: v ?? "");
    public static LinuxDBusValue Variant(LinuxDBusValue inner) => new("v", inner: inner);
    public static LinuxDBusValue ByteArray(byte[] bytes) => new("ay", bytes: bytes ?? System.Array.Empty<byte>());

    public static LinuxDBusValue Array(string elementSig, IReadOnlyList<LinuxDBusValue> items) =>
        new("a" + elementSig, items: items);

    public static LinuxDBusValue EmptyArray(string elementSig) =>
        new("a" + elementSig, items: System.Array.Empty<LinuxDBusValue>());

    public static LinuxDBusValue Struct(params LinuxDBusValue[] fields)
    {
        var sb = new StringBuilder("(");
        for (int i = 0; i < fields.Length; i++) sb.Append(fields[i].Signature);
        sb.Append(')');
        return new LinuxDBusValue(sb.ToString(), items: fields);
    }

    public static LinuxDBusValue DictEntry(LinuxDBusValue key, LinuxDBusValue value) =>
        new("{" + key.Signature + value.Signature + "}", items: new[] { key, value });

    public string AsString() => StringVal ?? "";
    public int AsInt32() => Int32Val;
    public uint AsUInt32() => UInt32Val;
    public bool AsBoolean() => BoolVal;
}

internal sealed class LinuxDBusMessage
{
    public LinuxDBusMessageType Type { get; set; }
    public LinuxDBusMessageFlags Flags { get; set; }
    public uint Serial { get; set; }
    public string? Path { get; set; }
    public string? Interface { get; set; }
    public string? Member { get; set; }
    public string? ErrorName { get; set; }
    public uint ReplySerial { get; set; }
    public string? Destination { get; set; }
    public string? Sender { get; set; }
    public IReadOnlyList<LinuxDBusValue> Body { get; set; } = Array.Empty<LinuxDBusValue>();

    public static LinuxDBusMessage MethodCall(string dest, string path, string iface, string member, params LinuxDBusValue[] body) =>
        new()
        {
            Type = LinuxDBusMessageType.MethodCall,
            Destination = dest,
            Path = path,
            Interface = iface,
            Member = member,
            Body = body,
        };

    public static LinuxDBusMessage MethodReturn(uint replySerial, params LinuxDBusValue[] body) =>
        new()
        {
            Type = LinuxDBusMessageType.MethodReturn,
            ReplySerial = replySerial,
            Body = body,
        };

    public static LinuxDBusMessage Error(uint replySerial, string errorName, string message) =>
        new()
        {
            Type = LinuxDBusMessageType.Error,
            ReplySerial = replySerial,
            ErrorName = errorName,
            Body = string.IsNullOrEmpty(message) ? Array.Empty<LinuxDBusValue>() : new[] { LinuxDBusValue.String(message) },
        };

    public static LinuxDBusMessage Signal(string path, string iface, string member, params LinuxDBusValue[] body) =>
        new()
        {
            Type = LinuxDBusMessageType.Signal,
            Path = path,
            Interface = iface,
            Member = member,
            Body = body,
        };
}

/// <summary>纯 C# D-Bus 线协议编解码器（支持小端与大端解码，小端编码）。</summary>
internal static class LinuxDBusWire
{
    public static byte[] Encode(LinuxDBusMessage msg)
    {
        var bodyBuf = new List<byte>(64);
        var sigBuilder = new StringBuilder();
        for (int i = 0; i < msg.Body.Count; i++)
        {
            sigBuilder.Append(msg.Body[i].Signature);
            WriteValue(bodyBuf, msg.Body[i]);
        }
        string bodySig = sigBuilder.ToString();

        var header = new List<byte>(128);
        header.Add((byte)'l'); // little-endian
        header.Add((byte)msg.Type);
        header.Add((byte)msg.Flags);
        header.Add(1); // protocol version
        WriteUInt32(header, (uint)bodyBuf.Count);
        WriteUInt32(header, msg.Serial);

        // Header fields array a(yv)
        var fieldsBuf = new List<byte>(96);
        if (msg.Path is not null) WriteHeaderField(fieldsBuf, LinuxDBusHeaderField.Path, LinuxDBusValue.ObjectPath(msg.Path));
        if (msg.Interface is not null) WriteHeaderField(fieldsBuf, LinuxDBusHeaderField.Interface, LinuxDBusValue.String(msg.Interface));
        if (msg.Member is not null) WriteHeaderField(fieldsBuf, LinuxDBusHeaderField.Member, LinuxDBusValue.String(msg.Member));
        if (msg.ErrorName is not null) WriteHeaderField(fieldsBuf, LinuxDBusHeaderField.ErrorName, LinuxDBusValue.String(msg.ErrorName));
        if (msg.ReplySerial != 0) WriteHeaderField(fieldsBuf, LinuxDBusHeaderField.ReplySerial, LinuxDBusValue.UInt32(msg.ReplySerial));
        if (msg.Destination is not null) WriteHeaderField(fieldsBuf, LinuxDBusHeaderField.Destination, LinuxDBusValue.String(msg.Destination));
        if (msg.Sender is not null) WriteHeaderField(fieldsBuf, LinuxDBusHeaderField.Sender, LinuxDBusValue.String(msg.Sender));
        if (bodySig.Length > 0) WriteHeaderField(fieldsBuf, LinuxDBusHeaderField.Signature, LinuxDBusValue.TypeSignature(bodySig));

        WriteUInt32(header, (uint)fieldsBuf.Count);
        header.AddRange(fieldsBuf);
        Pad(header, 8);
        header.AddRange(bodyBuf);
        return header.ToArray();
    }

    public static LinuxDBusMessage? ReadMessage(Stream stream)
    {
        var fixedHeader = new byte[16];
        if (!ReadExact(stream, fixedHeader, 0, 16)) return null;

        byte[] full = AllocateMessage(fixedHeader);
        if (full.Length > 16 && !ReadExact(stream, full, 16, full.Length - 16)) return null;
        return Decode(full);
    }

    public static async ValueTask<LinuxDBusMessage> ReadMessageAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[16];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        byte[] full = AllocateMessage(header);
        await stream.ReadExactlyAsync(full.AsMemory(16), cancellationToken).ConfigureAwait(false);
        return Decode(full);
    }

    static byte[] AllocateMessage(byte[] header)
    {
        bool bigEndian = header[0] == (byte)'B';
        if (!bigEndian && header[0] != (byte)'l')
            throw new LinuxDBusException($"Invalid D-Bus endianness byte 0x{header[0]:X2}.");

        uint bodyLen = ReadUInt32(header, 4, bigEndian);
        uint fieldsLen = ReadUInt32(header, 12, bigEndian);
        long length = 16 + ((fieldsLen + 7L) & ~7L) + bodyLen;
        if (length > 128 * 1024 * 1024) throw new LinuxDBusException("D-Bus message exceeds 128 MiB.");
        var full = new byte[(int)length];
        Buffer.BlockCopy(header, 0, full, 0, 16);
        return full;
    }

    public static LinuxDBusMessage Decode(byte[] buffer)
    {
        if (buffer.Length < 16) throw new LinuxDBusException("Truncated D-Bus header.");
        bool be = buffer[0] == (byte)'B';
        var msg = new LinuxDBusMessage
        {
            Type = (LinuxDBusMessageType)buffer[1],
            Flags = (LinuxDBusMessageFlags)buffer[2],
            Serial = ReadUInt32(buffer, 8, be),
        };
        uint bodyLen = ReadUInt32(buffer, 4, be);
        uint fieldsLen = ReadUInt32(buffer, 12, be);

        int pos = 16;
        int fieldsEnd = 16 + (int)fieldsLen;
        string bodySig = "";
        while (pos < fieldsEnd)
        {
            pos = AlignPos(pos, 8);
            if (pos >= fieldsEnd) break;
            var code = (LinuxDBusHeaderField)buffer[pos++];
            var variant = ReadValue(buffer, ref pos, "v", be);
            var inner = variant.Inner;
            if (inner is null) continue;
            switch (code)
            {
                case LinuxDBusHeaderField.Path: msg.Path = inner.AsString(); break;
                case LinuxDBusHeaderField.Interface: msg.Interface = inner.AsString(); break;
                case LinuxDBusHeaderField.Member: msg.Member = inner.AsString(); break;
                case LinuxDBusHeaderField.ErrorName: msg.ErrorName = inner.AsString(); break;
                case LinuxDBusHeaderField.ReplySerial: msg.ReplySerial = inner.AsUInt32(); break;
                case LinuxDBusHeaderField.Destination: msg.Destination = inner.AsString(); break;
                case LinuxDBusHeaderField.Sender: msg.Sender = inner.AsString(); break;
                case LinuxDBusHeaderField.Signature: bodySig = inner.AsString(); break;
            }
        }

        pos = AlignPos(fieldsEnd, 8);
        if (bodyLen > 0 && bodySig.Length > 0)
        {
            var body = new List<LinuxDBusValue>();
            int sigIdx = 0;
            while (sigIdx < bodySig.Length)
            {
                string single = NextSingleType(bodySig, ref sigIdx);
                body.Add(ReadValue(buffer, ref pos, single, be));
            }
            msg.Body = body;
        }
        return msg;
    }

    static void WriteHeaderField(List<byte> buf, LinuxDBusHeaderField code, LinuxDBusValue value)
    {
        Pad(buf, 8);
        buf.Add((byte)code);
        WriteValue(buf, LinuxDBusValue.Variant(value));
    }

    static void WriteValue(List<byte> buf, LinuxDBusValue val)
    {
        string sig = val.Signature;
        if (sig.Length == 0) return;

        switch (sig[0])
        {
            case 'y':
                buf.Add(val.ByteVal);
                return;
            case 'b':
                Pad(buf, 4);
                WriteUInt32(buf, val.BoolVal ? 1u : 0u);
                return;
            case 'i':
                Pad(buf, 4);
                WriteUInt32(buf, unchecked((uint)val.Int32Val));
                return;
            case 'u':
                Pad(buf, 4);
                WriteUInt32(buf, val.UInt32Val);
                return;
            case 'd':
                Pad(buf, 8);
                ulong bits = (ulong)BitConverter.DoubleToInt64Bits(val.DoubleVal);
                for (int i = 0; i < 8; i++) buf.Add((byte)((bits >> (i * 8)) & 0xFF));
                return;
            case 's':
            case 'o':
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(val.StringVal ?? "");
                Pad(buf, 4);
                WriteUInt32(buf, (uint)utf8.Length);
                buf.AddRange(utf8);
                buf.Add(0);
                return;
            }
            case 'g':
            {
                byte[] ascii = Encoding.UTF8.GetBytes(val.StringVal ?? "");
                buf.Add((byte)ascii.Length);
                buf.AddRange(ascii);
                buf.Add(0);
                return;
            }
            case 'v':
            {
                var inner = val.Inner ?? LinuxDBusValue.String("");
                byte[] sigBytes = Encoding.UTF8.GetBytes(inner.Signature);
                buf.Add((byte)sigBytes.Length);
                buf.AddRange(sigBytes);
                buf.Add(0);
                WriteValue(buf, inner);
                return;
            }
            case 'a':
            {
                string elemSig = sig.Substring(1);
                Pad(buf, 4);
                if (elemSig == "y" && val.ByteArrayVal is not null)
                {
                    WriteUInt32(buf, (uint)val.ByteArrayVal.Length);
                    buf.AddRange(val.ByteArrayVal);
                    return;
                }

                int lenPos = buf.Count;
                WriteUInt32(buf, 0);
                int elemAlign = AlignmentOf(elemSig);
                Pad(buf, elemAlign);
                int contentStart = buf.Count;
                for (int i = 0; i < val.Items.Count; i++)
                    WriteValue(buf, val.Items[i]);
                uint byteLen = (uint)(buf.Count - contentStart);
                buf[lenPos] = (byte)(byteLen & 0xFF);
                buf[lenPos + 1] = (byte)((byteLen >> 8) & 0xFF);
                buf[lenPos + 2] = (byte)((byteLen >> 16) & 0xFF);
                buf[lenPos + 3] = (byte)((byteLen >> 24) & 0xFF);
                return;
            }
            case '(':
            case '{':
                Pad(buf, 8);
                for (int i = 0; i < val.Items.Count; i++)
                    WriteValue(buf, val.Items[i]);
                return;
        }
    }

    static LinuxDBusValue ReadValue(byte[] buf, ref int pos, string sig, bool be)
    {
        switch (sig[0])
        {
            case 'y':
                return LinuxDBusValue.Byte(buf[pos++]);
            case 'b':
                pos = AlignPos(pos, 4);
                uint bv = ReadUInt32(buf, pos, be);
                pos += 4;
                return LinuxDBusValue.Boolean(bv != 0);
            case 'i':
                pos = AlignPos(pos, 4);
                int iv = unchecked((int)ReadUInt32(buf, pos, be));
                pos += 4;
                return LinuxDBusValue.Int32(iv);
            case 'u':
                pos = AlignPos(pos, 4);
                uint uv = ReadUInt32(buf, pos, be);
                pos += 4;
                return LinuxDBusValue.UInt32(uv);
            case 'n':
            case 'q':
                pos = AlignPos(pos, 2);
                int sv = be ? (buf[pos] << 8) | buf[pos + 1] : buf[pos] | (buf[pos + 1] << 8);
                pos += 2;
                return LinuxDBusValue.Int32(sv);
            case 'x':
            case 't':
                pos = AlignPos(pos, 8);
                pos += 8;
                return LinuxDBusValue.UInt32(0);
            case 'd':
            {
                pos = AlignPos(pos, 8);
                ulong bits = 0;
                if (be)
                    for (int i = 0; i < 8; i++) bits = (bits << 8) | buf[pos + i];
                else
                    for (int i = 7; i >= 0; i--) bits = (bits << 8) | buf[pos + i];
                pos += 8;
                return LinuxDBusValue.Double(BitConverter.Int64BitsToDouble((long)bits));
            }
            case 's':
            case 'o':
            {
                pos = AlignPos(pos, 4);
                int len = (int)ReadUInt32(buf, pos, be);
                pos += 4;
                string s = Encoding.UTF8.GetString(buf, pos, len);
                pos += len + 1;
                return sig[0] == 'o' ? LinuxDBusValue.ObjectPath(s) : LinuxDBusValue.String(s);
            }
            case 'g':
            {
                int len = buf[pos++];
                string s = Encoding.UTF8.GetString(buf, pos, len);
                pos += len + 1;
                return LinuxDBusValue.TypeSignature(s);
            }
            case 'v':
            {
                int sigLen = buf[pos++];
                string innerSig = Encoding.UTF8.GetString(buf, pos, sigLen);
                pos += sigLen + 1;
                var inner = ReadValue(buf, ref pos, innerSig, be);
                return LinuxDBusValue.Variant(inner);
            }
            case 'a':
            {
                string elemSig = sig.Substring(1);
                pos = AlignPos(pos, 4);
                int byteLen = (int)ReadUInt32(buf, pos, be);
                pos += 4;
                pos = AlignPos(pos, AlignmentOf(elemSig));
                int end = pos + byteLen;
                if (elemSig == "y")
                {
                    var raw = new byte[byteLen];
                    Buffer.BlockCopy(buf, pos, raw, 0, byteLen);
                    pos = end;
                    return LinuxDBusValue.ByteArray(raw);
                }
                var items = new List<LinuxDBusValue>();
                while (pos < end)
                    items.Add(ReadValue(buf, ref pos, elemSig, be));
                return LinuxDBusValue.Array(elemSig, items);
            }
            case '(':
            case '{':
            {
                pos = AlignPos(pos, 8);
                string inner = sig.Substring(1, sig.Length - 2);
                var fields = new List<LinuxDBusValue>();
                int idx = 0;
                while (idx < inner.Length)
                {
                    string fieldSig = NextSingleType(inner, ref idx);
                    fields.Add(ReadValue(buf, ref pos, fieldSig, be));
                }
                return sig[0] == '{'
                    ? LinuxDBusValue.DictEntry(fields[0], fields[1])
                    : LinuxDBusValue.Struct(fields.ToArray());
            }
            default:
                throw new LinuxDBusException($"Unsupported D-Bus signature '{sig}'.");
        }
    }

    internal static string NextSingleType(string sig, ref int index)
    {
        int start = index;
        char c = sig[index++];
        if (c == 'a')
        {
            NextSingleType(sig, ref index);
            return sig.Substring(start, index - start);
        }
        if (c == '(' || c == '{')
        {
            char close = c == '(' ? ')' : '}';
            int depth = 1;
            while (index < sig.Length && depth > 0)
            {
                char ch = sig[index++];
                if (ch == c) depth++;
                else if (ch == close) depth--;
            }
            return sig.Substring(start, index - start);
        }
        return c.ToString();
    }

    static int AlignmentOf(string sig) => sig.Length == 0 ? 1 : sig[0] switch
    {
        'y' or 'g' or 'v' => 1,
        'n' or 'q' => 2,
        'b' or 'i' or 'u' or 's' or 'o' or 'a' => 4,
        'x' or 't' or 'd' or '(' or '{' => 8,
        _ => 1,
    };

    static void Pad(List<byte> buf, int align)
    {
        int rem = buf.Count % align;
        if (rem != 0)
        {
            int pad = align - rem;
            for (int i = 0; i < pad; i++) buf.Add(0);
        }
    }

    static int AlignPos(int pos, int align)
    {
        int rem = pos % align;
        return rem == 0 ? pos : pos + (align - rem);
    }

    static void WriteUInt32(List<byte> buf, uint v)
    {
        buf.Add((byte)(v & 0xFF));
        buf.Add((byte)((v >> 8) & 0xFF));
        buf.Add((byte)((v >> 16) & 0xFF));
        buf.Add((byte)((v >> 24) & 0xFF));
    }

    static uint ReadUInt32(byte[] buf, int offset, bool be) => be
        ? ((uint)buf[offset] << 24) | ((uint)buf[offset + 1] << 16) | ((uint)buf[offset + 2] << 8) | buf[offset + 3]
        : buf[offset] | ((uint)buf[offset + 1] << 8) | ((uint)buf[offset + 2] << 16) | ((uint)buf[offset + 3] << 24);

    static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
    {
        int readTotal = 0;
        while (readTotal < count)
        {
            int n = stream.Read(buffer, offset + readTotal, count - readTotal);
            if (n <= 0) return false;
            readTotal += n;
        }
        return true;
    }
}

internal sealed class LinuxDBusAddress
{
    public LinuxDBusAddress(string path, bool isAbstract)
    {
        Path = path;
        IsAbstract = isAbstract;
    }

    public string Path { get; }
    public bool IsAbstract { get; }

    public static bool TryParse(string? address, out LinuxDBusAddress? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(address)) return false;

        foreach (string rawEntry in address!.Split(';'))
        {
            string entry = rawEntry.Trim();
            if (!entry.StartsWith("unix:", StringComparison.Ordinal)) continue;
            string rest = entry.Substring(5);
            foreach (string kv in rest.Split(','))
            {
                int eq = kv.IndexOf('=');
                if (eq <= 0) continue;
                string key = kv.Substring(0, eq).Trim();
                string val = Unescape(kv.Substring(eq + 1).Trim());
                if (key == "path" && val.Length > 0)
                {
                    parsed = new LinuxDBusAddress(val, isAbstract: false);
                    return true;
                }
                if (key == "abstract" && val.Length > 0)
                {
                    parsed = new LinuxDBusAddress(val, isAbstract: true);
                    return true;
                }
            }
        }
        return false;
    }

    public static string? ResolveSessionBusAddress(string uid)
    {
        string? env = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        if (!string.IsNullOrWhiteSpace(env)) return env;

        string? runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(runtimeDir))
        {
            string busPath = System.IO.Path.Combine(runtimeDir!, "bus");
            if (File.Exists(busPath)) return "unix:path=" + busPath;
        }

        string fallback = "/run/user/" + uid + "/bus";
        return File.Exists(fallback) ? "unix:path=" + fallback : null;
    }

    static string Unescape(string s)
    {
        if (s.IndexOf('%') < 0) return s;
        var bytes = new List<byte>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '%' && i + 2 < s.Length &&
                byte.TryParse(s.Substring(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.Add((byte)s[i]);
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}

internal static class LinuxDBusTransport
{
    [DllImport("libc", EntryPoint = "geteuid")]
    static extern uint GetEuidNative();

    public static uint GetUid()
    {
        try
        {
            return RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? GetEuidNative() : 1000u;
        }
        catch
        {
            return 1000u;
        }
    }

    public static Stream? TryConnect(LinuxDBusAddress address)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return null;
        Socket? socket = null;
        try
        {
            socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            string endpointPath = address.IsAbstract ? "\0" + address.Path : address.Path;
            socket.Connect(new UnixDomainSocketEndPoint(endpointPath));
            var stream = new NetworkStream(socket, ownsSocket: true);
            socket = null;
            return stream;
        }
        catch
        {
            socket?.Dispose();
            return null;
        }
    }

    public static LinuxDBusClient? TryConnectSessionBus(int timeoutMilliseconds = Timeout.Infinite)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return null;
        LinuxDBusClient? client = null;
        try
        {
            string uid = GetUid().ToString(CultureInfo.InvariantCulture);
            string? addr = LinuxDBusAddress.ResolveSessionBusAddress(uid);
            if (!LinuxDBusAddress.TryParse(addr, out var parsed) || parsed is null) return null;
            var stream = TryConnect(parsed);
            if (stream is null) return null;

            client = new LinuxDBusClient(stream);
            if (timeoutMilliseconds > 0) stream.ReadTimeout = stream.WriteTimeout = timeoutMilliseconds;
            client.Authenticate(uid);
            client.Hello();
            var ready = client;
            client = null;
            return ready;
        }
        catch
        {
            client?.Dispose();
            return null;
        }
    }
}

/// <summary>纯 C# 会话总线 D-Bus 客户端（支持同步/异步调用、方法服务与信号订阅）。</summary>
internal sealed class LinuxDBusClient : IDisposable
{
    readonly Stream _stream;
    readonly object _writeLock = new();
    readonly ConcurrentDictionary<uint, ManualResetEventSlim> _waiters = new();
    readonly ConcurrentDictionary<uint, LinuxDBusMessage> _replies = new();
    Action<LinuxDBusMessage>? _incomingHandler;
    Thread? _readerThread;
    int _nextSerial;
    volatile bool _closed;

    public LinuxDBusClient(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    public bool IsClosed => _closed;
    public string? UniqueName { get; private set; }

    public void Authenticate(string uidDecimal)
    {
        var hexUid = new StringBuilder(uidDecimal.Length * 2);
        for (int i = 0; i < uidDecimal.Length; i++)
            hexUid.Append(((byte)uidDecimal[i]).ToString("x2", CultureInfo.InvariantCulture));

        byte[] auth = Encoding.ASCII.GetBytes("\0AUTH EXTERNAL " + hexUid + "\r\n");
        _stream.Write(auth, 0, auth.Length);
        _stream.Flush();

        string? line = ReadAsciiLine();
        if (line is null || !line.StartsWith("OK ", StringComparison.Ordinal))
            throw new LinuxDBusException("D-Bus EXTERNAL auth rejected: " + (line ?? "<eof>"));

        byte[] begin = Encoding.ASCII.GetBytes("BEGIN\r\n");
        _stream.Write(begin, 0, begin.Length);
        _stream.Flush();
    }

    public string Hello()
    {
        var reply = Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "Hello");
        UniqueName = reply.Body.Count > 0 ? reply.Body[0].AsString() : "";
        return UniqueName;
    }

    public void RequestName(string name)
    {
        _ = Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName",
            LinuxDBusValue.String(name), LinuxDBusValue.UInt32(0u));
    }

    public bool NameHasOwner(string name)
    {
        var reply = Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner",
            LinuxDBusValue.String(name));
        return reply.Type == LinuxDBusMessageType.MethodReturn && reply.Body.Count > 0 && reply.Body[0].AsBoolean();
    }

    public void AddMatch(string matchRule)
    {
        SendCallNoReply("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "AddMatch",
            LinuxDBusValue.String(matchRule));
    }

    /// <summary>仅供独占连接顺序读取；与 StartReader 互斥，不为等待用户操作的请求常驻读线程。</summary>
    public ValueTask<LinuxDBusMessage> ReadMessageAsync(CancellationToken cancellationToken)
    {
        if (_readerThread is not null) throw new InvalidOperationException("D-Bus reader already running.");
        return LinuxDBusWire.ReadMessageAsync(_stream, cancellationToken);
    }

    public void StartReader(Action<LinuxDBusMessage> onIncoming)
    {
        if (_readerThread is not null) return;
        _incomingHandler = onIncoming;
        _readerThread = new Thread(ReaderLoop)
        {
            IsBackground = true,
            Name = "AwAUI.Linux.DBus.Reader",
        };
        _readerThread.Start();
    }

    public LinuxDBusMessage Call(string dest, string path, string iface, string member, params LinuxDBusValue[] body)
    {
        var msg = LinuxDBusMessage.MethodCall(dest, path, iface, member, body);
        msg.Serial = NextSerial();

        if (_readerThread is null)
        {
            SendEncoded(msg);
            while (!_closed)
            {
                var incoming = LinuxDBusWire.ReadMessage(_stream);
                if (incoming is null) throw new LinuxDBusException("D-Bus connection closed.");
                if ((incoming.Type == LinuxDBusMessageType.MethodReturn || incoming.Type == LinuxDBusMessageType.Error)
                    && incoming.ReplySerial == msg.Serial)
                    return incoming;
            }
            throw new LinuxDBusException("D-Bus connection closed.");
        }

        using var waiter = new ManualResetEventSlim(false);
        _waiters[msg.Serial] = waiter;
        try
        {
            SendEncoded(msg);
            if (!waiter.Wait(TimeSpan.FromSeconds(5)))
                throw new LinuxDBusException($"D-Bus call '{iface}.{member}' timed out.");
            if (_replies.TryRemove(msg.Serial, out var reply))
                return reply;
            throw new LinuxDBusException($"D-Bus call '{iface}.{member}' lost reply.");
        }
        finally
        {
            _waiters.TryRemove(msg.Serial, out _);
        }
    }

    public void SendCallNoReply(string dest, string path, string iface, string member, params LinuxDBusValue[] body)
    {
        var msg = LinuxDBusMessage.MethodCall(dest, path, iface, member, body);
        msg.Flags = LinuxDBusMessageFlags.NoReplyExpected;
        msg.Serial = NextSerial();
        SendEncoded(msg);
    }

    public void Reply(LinuxDBusMessage call, params LinuxDBusValue[] body)
    {
        if ((call.Flags & LinuxDBusMessageFlags.NoReplyExpected) != 0) return;
        var reply = LinuxDBusMessage.MethodReturn(call.Serial, body);
        reply.Destination = call.Sender;
        reply.Serial = NextSerial();
        SendEncoded(reply);
    }

    public void ReplyError(LinuxDBusMessage call, string errorName, string message)
    {
        if ((call.Flags & LinuxDBusMessageFlags.NoReplyExpected) != 0) return;
        var err = LinuxDBusMessage.Error(call.Serial, errorName, message);
        err.Destination = call.Sender;
        err.Serial = NextSerial();
        SendEncoded(err);
    }

    public void Send(LinuxDBusMessage msg)
    {
        if (msg.Serial == 0) msg.Serial = NextSerial();
        SendEncoded(msg);
    }

    void SendEncoded(LinuxDBusMessage msg)
    {
        if (_closed) return;
        byte[] bytes = LinuxDBusWire.Encode(msg);
        lock (_writeLock)
        {
            if (_closed) return;
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush();
        }
    }

    void ReaderLoop()
    {
        try
        {
            while (!_closed)
            {
                var msg = LinuxDBusWire.ReadMessage(_stream);
                if (msg is null) break;

                if ((msg.Type == LinuxDBusMessageType.MethodReturn || msg.Type == LinuxDBusMessageType.Error)
                    && _waiters.TryGetValue(msg.ReplySerial, out var waiter))
                {
                    _replies[msg.ReplySerial] = msg;
                    waiter.Set();
                    continue;
                }

                _incomingHandler?.Invoke(msg);
            }
        }
        catch
        {
        }
        finally
        {
            _closed = true;
            foreach (var kv in _waiters)
                kv.Value.Set();
        }
    }

    uint NextSerial()
    {
        uint s = unchecked((uint)Interlocked.Increment(ref _nextSerial));
        return s == 0 ? unchecked((uint)Interlocked.Increment(ref _nextSerial)) : s;
    }

    string? ReadAsciiLine()
    {
        var sb = new StringBuilder(64);
        while (true)
        {
            int b = _stream.ReadByte();
            if (b < 0) return sb.Length == 0 ? null : sb.ToString();
            if (b == '\n') break;
            if (b != '\r') sb.Append((char)b);
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        try { _stream.Dispose(); } catch { }
        foreach (var kv in _waiters)
            kv.Value.Set();
    }
}
