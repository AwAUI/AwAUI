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

// Linux 共享的纯 C# D-Bus 栈（X11 / Wayland / GTK 共用）：线协议编解码、地址解析、SASL EXTERNAL 认证、
// unix 套接字传输与客户端。编解码与地址 / 认证解析不引用任何原生 API，可在任何系统上单测；
// 写入一律小端，读取同时接受小端与大端。协商过 UNIX_FD 的连接可以随消息发出文件描述符（SCM_RIGHTS），
// 但不接收对端发来的 fd（目前没有任何调用会收到 fd）。会话总线上的托盘 / 通知 / 门户 / 全局菜单与
// 无障碍总线上的 AT-SPI2 桥都建立在这一套类型之上。

/// <summary>D-Bus 消息类型。</summary>
internal enum LinuxDBusMessageType : byte
{
    MethodCall = 1,
    MethodReturn = 2,
    Error = 3,
    Signal = 4,
}

/// <summary>D-Bus 消息标志。</summary>
[Flags]
internal enum LinuxDBusMessageFlags : byte
{
    None = 0,
    NoReplyExpected = 1,
    NoAutoStart = 2,
}

/// <summary>D-Bus 消息头字段代码。</summary>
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

/// <summary>D-Bus 线协议、传输或连接错误。</summary>
internal class LinuxDBusException : Exception
{
    public LinuxDBusException(string message) : base(message) { }
}

/// <summary>SASL 认证被拒绝或回复不符合预期。</summary>
internal sealed class LinuxDBusAuthException : LinuxDBusException
{
    public LinuxDBusAuthException(string message) : base(message) { }
}

/// <summary>对端以 D-Bus 错误消息回复了方法调用。</summary>
internal sealed class LinuxDBusRemoteException : LinuxDBusException
{
    public LinuxDBusRemoteException(string errorName, string message) : base(message)
    {
        ErrorName = errorName;
    }

    /// <summary>D-Bus 错误名（如 <c>org.freedesktop.DBus.Error.UnknownMethod</c>）。</summary>
    public string ErrorName { get; }
}

/// <summary>
/// D-Bus 类型化值（零反射、NativeAOT 安全）。签名恰好是一个完整类型；变体的载荷、结构 / 字典项的字段、
/// 数组的元素都保存在这里。构造时校验签名（数组元素类型一致、字典键为基本类型、结构非空）。
/// <para>
/// 读取访问器是宽松的：整数访问器对任意整数类型按位转换，类型不符时返回默认值而不抛异常
/// （方法处理器据此对畸形参数降级，而不是让读取线程崩溃）。
/// </para>
/// </summary>
internal sealed class LinuxDBusValue
{
    static readonly LinuxDBusValue[] NoItems = System.Array.Empty<LinuxDBusValue>();

    // 整数类型（y b n q i u x t h）的原始位：有符号类型按符号扩展保存
    readonly ulong _bits;

    LinuxDBusValue(
        string signature,
        ulong bits = 0,
        double d = 0,
        string? s = null,
        byte[]? bytes = null,
        LinuxDBusValue? inner = null,
        IReadOnlyList<LinuxDBusValue>? items = null)
    {
        Signature = signature;
        _bits = bits;
        DoubleVal = d;
        StringVal = s;
        ByteArrayVal = bytes;
        Inner = inner;
        Items = items ?? NoItems;
    }

    /// <summary>恰好一个完整类型的签名。</summary>
    public string Signature { get; }

    public byte ByteVal => IsInteger ? unchecked((byte)_bits) : (byte)0;
    public bool BoolVal => Signature == "b" && _bits != 0;
    public int Int32Val => IsInteger ? unchecked((int)_bits) : 0;
    public uint UInt32Val => IsInteger ? unchecked((uint)_bits) : 0u;
    public long Int64Val => IsInteger ? unchecked((long)_bits) : 0L;
    public ulong UInt64Val => IsInteger ? _bits : 0UL;
    public double DoubleVal { get; }

    /// <summary>字符串、对象路径或类型签名的内容。</summary>
    public string? StringVal { get; }

    /// <summary><c>ay</c> 的原始字节（按字节数组构造或解码时）。</summary>
    public byte[]? ByteArrayVal { get; }

    /// <summary>变体的载荷；非变体为 null。</summary>
    public LinuxDBusValue? Inner { get; }

    /// <summary>数组元素、结构字段或字典项的键值。</summary>
    public IReadOnlyList<LinuxDBusValue> Items { get; }

    /// <summary>数组的元素类型；非数组为 null。</summary>
    public string? ElementType => Signature.Length > 1 && Signature[0] == 'a' ? Signature.Substring(1) : null;

    public bool IsVariant => Signature == "v";

    /// <summary>基本类型的装箱值（与签名对应的 CLR 类型）；变体返回载荷；容器返回 null。</summary>
    public object? Value => Signature switch
    {
        "y" => ByteVal,
        "b" => BoolVal,
        "n" => AsInt16(),
        "q" => AsUInt16(),
        "i" => Int32Val,
        "u" or "h" => UInt32Val,
        "x" => Int64Val,
        "t" => UInt64Val,
        "d" => DoubleVal,
        "s" or "o" or "g" => StringVal ?? "",
        "v" => Inner,
        _ => null,
    };

    bool IsInteger => Signature.Length == 1 && Signature[0] is 'y' or 'b' or 'n' or 'q' or 'i' or 'u' or 'x' or 't' or 'h';

    public static LinuxDBusValue Byte(byte v) => new("y", bits: v);
    public static LinuxDBusValue Boolean(bool v) => new("b", bits: v ? 1UL : 0UL);
    public static LinuxDBusValue Int16(short v) => new("n", bits: unchecked((ulong)(long)v));
    public static LinuxDBusValue UInt16(ushort v) => new("q", bits: v);
    public static LinuxDBusValue Int32(int v) => new("i", bits: unchecked((ulong)(long)v));
    public static LinuxDBusValue UInt32(uint v) => new("u", bits: v);
    public static LinuxDBusValue Int64(long v) => new("x", bits: unchecked((ulong)v));
    public static LinuxDBusValue UInt64(ulong v) => new("t", bits: v);
    public static LinuxDBusValue Double(double v) => new("d", d: v);
    public static LinuxDBusValue String(string v) => new("s", s: v ?? "");
    public static LinuxDBusValue ObjectPath(string v) => new("o", s: v ?? "/");
    public static LinuxDBusValue TypeSignature(string v) => new("g", s: v ?? "");

    /// <summary>
    /// Unix 文件描述符：线上只写入索引，指向随消息一起经 SCM_RIGHTS 发送的 fd 列表（见 <see cref="LinuxDBusClient.SendWithUnixFds"/>）。
    /// </summary>
    public static LinuxDBusValue UnixFd(uint handle) => new("h", bits: handle);

    public static LinuxDBusValue Variant(LinuxDBusValue inner)
    {
        if (inner is null) throw new ArgumentNullException(nameof(inner));
        LinuxDBusSignature.ParseSingle(inner.Signature);
        return new LinuxDBusValue("v", inner: inner);
    }

    public static LinuxDBusValue ByteArray(byte[] bytes) => new("ay", bytes: bytes ?? System.Array.Empty<byte>());

    public static LinuxDBusValue Array(string elementSig, IReadOnlyList<LinuxDBusValue> items)
    {
        if (elementSig is null) throw new ArgumentNullException(nameof(elementSig));
        LinuxDBusSignature.ParseArrayElement(elementSig);
        if (items is null || items.Count == 0) return new LinuxDBusValue("a" + elementSig, items: NoItems);
        var array = new LinuxDBusValue[items.Count];
        for (int i = 0; i < array.Length; i++)
        {
            var item = items[i] ?? throw new ArgumentException("Array item is null.", nameof(items));
            if (!string.Equals(item.Signature, elementSig, StringComparison.Ordinal))
                throw new ArgumentException($"Array item {i} has signature '{item.Signature}', expected '{elementSig}'.", nameof(items));
            array[i] = item;
        }
        return new LinuxDBusValue("a" + elementSig, items: array);
    }

    public static LinuxDBusValue EmptyArray(string elementSig) => Array(elementSig, NoItems);

    public static LinuxDBusValue Struct(params LinuxDBusValue[] fields)
    {
        if (fields is null || fields.Length == 0)
            throw new ArgumentException("A struct needs at least one field.", nameof(fields));
        var sb = new StringBuilder(fields.Length + 2);
        sb.Append('(');
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i] ?? throw new ArgumentException("Struct field is null.", nameof(fields));
            sb.Append(field.Signature);
        }
        sb.Append(')');
        return new LinuxDBusValue(sb.ToString(), items: (LinuxDBusValue[])fields.Clone());
    }

    public static LinuxDBusValue DictEntry(LinuxDBusValue key, LinuxDBusValue value)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (key.Signature.Length != 1 || !LinuxDBusSignature.IsBasic(key.Signature[0]))
            throw new ArgumentException("Dictionary keys must be basic types.", nameof(key));
        return new LinuxDBusValue("{" + key.Signature + value.Signature + "}", items: new[] { key, value });
    }

    public string AsString() => StringVal ?? "";
    public bool AsBoolean() => BoolVal;
    public byte AsByte() => ByteVal;
    public short AsInt16() => IsInteger ? unchecked((short)_bits) : (short)0;
    public ushort AsUInt16() => IsInteger ? unchecked((ushort)_bits) : (ushort)0;
    public int AsInt32() => Int32Val;
    public uint AsUInt32() => UInt32Val;
    public long AsInt64() => Int64Val;
    public ulong AsUInt64() => UInt64Val;

    /// <summary><c>d</c> 的值；整数类型按数值转换；其他类型为 0。</summary>
    public double AsDouble() => Signature switch
    {
        "d" => DoubleVal,
        "t" => UInt64Val,
        "y" or "q" or "u" or "h" => UInt32Val,
        _ => IsInteger ? Int64Val : 0.0,
    };

    public override string ToString() =>
        $"{Signature}:{Value ?? (Items.Count == 0 ? (ByteArrayVal is { } b ? b.Length + " bytes" : "<empty>") : Items.Count + " items")}";
}

/// <summary>D-Bus 类型签名解析与对齐规则。</summary>
internal static class LinuxDBusSignature
{
    /// <summary>基本类型（可作字典键）。</summary>
    public static bool IsBasic(char code) =>
        code is 'y' or 'b' or 'n' or 'q' or 'i' or 'u' or 'x' or 't' or 'd' or 's' or 'o' or 'g' or 'h';

    /// <summary>一个值类型在字节流中的对齐（1/2/4/8）。</summary>
    public static int Alignment(char typeCode) => typeCode switch
    {
        'y' or 'g' or 'v' => 1,
        'n' or 'q' => 2,
        'b' or 'i' or 'u' or 's' or 'o' or 'a' or 'h' => 4,
        'x' or 't' or 'd' or '(' or '{' => 8,
        _ => throw new LinuxDBusException($"Unknown D-Bus type code '{typeCode}'."),
    };

    /// <summary>从 <paramref name="index"/> 起解析一个完整类型，返回其签名并推进下标。</summary>
    public static string ParseType(string signature, ref int index)
    {
        if (signature is null) throw new ArgumentNullException(nameof(signature));
        if (index < 0 || index >= signature.Length)
            throw new LinuxDBusException("Unexpected end of D-Bus signature.");
        char code = signature[index++];
        switch (code)
        {
            case 'y': case 'b': case 'n': case 'q': case 'i': case 'u':
            case 'x': case 't': case 'd': case 'h': case 's': case 'o': case 'g': case 'v':
                return code.ToString();
            case 'a':
                return "a" + ParseType(signature, ref index);
            case '(':
            {
                var sb = new StringBuilder();
                sb.Append('(');
                while (true)
                {
                    if (index >= signature.Length)
                        throw new LinuxDBusException("Unterminated struct in D-Bus signature.");
                    if (signature[index] == ')')
                    {
                        index++;
                        break;
                    }
                    sb.Append(ParseType(signature, ref index));
                }
                if (sb.Length == 1) throw new LinuxDBusException("Empty struct in D-Bus signature.");
                sb.Append(')');
                return sb.ToString();
            }
            case '{':
            {
                if (index >= signature.Length) throw new LinuxDBusException("Unterminated dict entry in D-Bus signature.");
                if (!IsBasic(signature[index]))
                    throw new LinuxDBusException("D-Bus dictionary keys must be basic types.");
                string key = ParseType(signature, ref index);
                string value = ParseType(signature, ref index);
                if (index >= signature.Length || signature[index] != '}')
                    throw new LinuxDBusException("Unterminated dict entry in D-Bus signature.");
                index++;
                return "{" + key + value + "}";
            }
            default:
                throw new LinuxDBusException($"Unknown D-Bus type code '{code}'.");
        }
    }

    /// <summary>解析恰好一个完整类型；为空、带多余内容或为字典项时抛出。</summary>
    public static string ParseSingle(string signature)
    {
        if (signature is null) throw new ArgumentNullException(nameof(signature));
        if (signature.Length == 0) throw new LinuxDBusException("Empty D-Bus signature.");
        if (signature.Length > 255) throw new LinuxDBusException("D-Bus type signature exceeds 255 bytes.");
        int index = 0;
        string type = ParseType(signature, ref index);
        if (index != signature.Length)
            throw new LinuxDBusException($"Trailing data in single D-Bus type signature '{signature}'.");
        if (type[0] == '{')
            throw new LinuxDBusException("D-Bus dict entries are only valid as array elements.");
        return type;
    }

    /// <summary>解析数组的元素类型；允许字典项（它只能作为数组元素出现）。</summary>
    public static string ParseArrayElement(string elementType)
    {
        if (elementType is null) throw new ArgumentNullException(nameof(elementType));
        if (elementType.Length == 0) throw new LinuxDBusException("Empty D-Bus array element signature.");
        int index = 0;
        string type = ParseType(elementType, ref index);
        if (index != elementType.Length)
            throw new LinuxDBusException($"Trailing data in D-Bus array element signature '{elementType}'.");
        return type;
    }

    /// <summary>把顶层多值签名拆成完整类型列表（如 <c>"sia{sv}"</c>）。</summary>
    public static IReadOnlyList<string> ParseAll(string signature)
    {
        if (signature is null) throw new ArgumentNullException(nameof(signature));
        if (signature.Length > 255) throw new LinuxDBusException("D-Bus signature exceeds 255 bytes.");
        var result = new List<string>();
        int index = 0;
        while (index < signature.Length)
        {
            string type = ParseType(signature, ref index);
            if (type[0] == '{')
                throw new LinuxDBusException("D-Bus dict entries are only valid as array elements.");
            result.Add(type);
        }
        return result;
    }

    /// <summary>值序列的拼接签名（消息体 / 方法出参）。</summary>
    public static string Of(IReadOnlyList<LinuxDBusValue> values)
    {
        if (values is null || values.Count == 0) return "";
        var sb = new StringBuilder();
        for (int i = 0; i < values.Count; i++) sb.Append(values[i].Signature);
        return sb.ToString();
    }
}

/// <summary>把 D-Bus 值写入小端字节流，负责所有对齐与长度前缀。位置相对写入器起点（消息起点）。</summary>
internal sealed class LinuxDBusWriter
{
    byte[] _buffer;
    int _position;

    public LinuxDBusWriter(int capacity = 256)
    {
        _buffer = new byte[Math.Max(16, capacity)];
    }

    public int Position => _position;

    public void Align(int alignment)
    {
        while ((_position & (alignment - 1)) != 0) WriteRawByte(0);
    }

    public void WriteRawByte(byte value)
    {
        Ensure(1);
        _buffer[_position++] = value;
    }

    public void WriteRawUInt32(uint value)
    {
        Ensure(4);
        _buffer[_position++] = (byte)value;
        _buffer[_position++] = (byte)(value >> 8);
        _buffer[_position++] = (byte)(value >> 16);
        _buffer[_position++] = (byte)(value >> 24);
    }

    public void WriteByte(byte value) => WriteRawByte(value);

    public void WriteBoolean(bool value) => WriteUInt32(value ? 1u : 0u);

    public void WriteInt16(short value) => WriteUInt16(unchecked((ushort)value));

    public void WriteUInt16(ushort value)
    {
        Align(2);
        Ensure(2);
        _buffer[_position++] = (byte)value;
        _buffer[_position++] = (byte)(value >> 8);
    }

    public void WriteInt32(int value) => WriteUInt32(unchecked((uint)value));

    public void WriteUInt32(uint value)
    {
        Align(4);
        WriteRawUInt32(value);
    }

    public void WriteInt64(long value) => WriteUInt64(unchecked((ulong)value));

    public void WriteUInt64(ulong value)
    {
        Align(8);
        Ensure(8);
        for (int i = 0; i < 8; i++) _buffer[_position++] = (byte)(value >> (8 * i));
    }

    public void WriteDouble(double value) => WriteUInt64(unchecked((ulong)BitConverter.DoubleToInt64Bits(value)));

    public void WriteString(string value) => WriteStringLike(value ?? "");

    public void WriteObjectPath(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (value.Length > 0 && value[0] != '/')
            throw new LinuxDBusException($"D-Bus object paths must start with '/': '{value}'.");
        WriteStringLike(value);
    }

    public void WriteSignature(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        if (bytes.Length > 255) throw new LinuxDBusException("D-Bus signature exceeds 255 bytes.");
        LinuxDBusSignature.ParseAll(value);
        WriteRawByte((byte)bytes.Length);
        Ensure(bytes.Length + 1);
        Buffer.BlockCopy(bytes, 0, _buffer, _position, bytes.Length);
        _position += bytes.Length;
        WriteRawByte(0);
    }

    public void WriteValue(LinuxDBusValue value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (value.Signature.Length == 0) throw new LinuxDBusException("D-Bus value has an empty signature.");
        switch (value.Signature[0])
        {
            case 'y': WriteByte(value.AsByte()); break;
            case 'b': WriteBoolean(value.AsBoolean()); break;
            case 'n': WriteInt16(value.AsInt16()); break;
            case 'q': WriteUInt16(value.AsUInt16()); break;
            case 'i': WriteInt32(value.AsInt32()); break;
            case 'u': WriteUInt32(value.AsUInt32()); break;
            case 'h': WriteUInt32(value.AsUInt32()); break;
            case 'x': WriteInt64(value.AsInt64()); break;
            case 't': WriteUInt64(value.AsUInt64()); break;
            case 'd': WriteDouble(value.DoubleVal); break;
            case 's': WriteString(value.AsString()); break;
            case 'o': WriteObjectPath(value.AsString()); break;
            case 'g': WriteSignature(value.AsString()); break;
            case 'v':
            {
                var payload = value.Inner ?? throw new LinuxDBusException("Variant has no payload.");
                WriteSignature(payload.Signature);
                WriteValue(payload);
                break;
            }
            case 'a': WriteArray(value); break;
            case '(':
                Align(8);
                for (int i = 0; i < value.Items.Count; i++) WriteValue(value.Items[i]);
                break;
            case '{':
                if (value.Items.Count != 2) throw new LinuxDBusException("A dict entry needs exactly two values.");
                Align(8);
                WriteValue(value.Items[0]);
                WriteValue(value.Items[1]);
                break;
            default:
                throw new LinuxDBusException($"Cannot write D-Bus type '{value.Signature}'.");
        }
    }

    public byte[] ToArray()
    {
        var result = new byte[_position];
        Buffer.BlockCopy(_buffer, 0, result, 0, _position);
        return result;
    }

    public void PatchUInt32(int position, uint value)
    {
        if (position < 0 || position + 4 > _position)
            throw new ArgumentOutOfRangeException(nameof(position));
        _buffer[position] = (byte)value;
        _buffer[position + 1] = (byte)(value >> 8);
        _buffer[position + 2] = (byte)(value >> 16);
        _buffer[position + 3] = (byte)(value >> 24);
    }

    void WriteStringLike(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Align(4);
        WriteRawUInt32((uint)bytes.Length);
        Ensure(bytes.Length + 1);
        Buffer.BlockCopy(bytes, 0, _buffer, _position, bytes.Length);
        _position += bytes.Length;
        WriteRawByte(0);
    }

    void WriteArray(LinuxDBusValue value)
    {
        string element = value.ElementType ?? throw new LinuxDBusException("Array has no element type.");
        Align(4);
        if (element == "y" && value.ByteArrayVal is byte[] raw)
        {
            WriteRawUInt32((uint)raw.Length);
            Ensure(raw.Length);
            Buffer.BlockCopy(raw, 0, _buffer, _position, raw.Length);
            _position += raw.Length;
            return;
        }

        int lengthPosition = _position;
        WriteRawUInt32(0);
        Align(LinuxDBusSignature.Alignment(element[0]));
        int contentStart = _position;
        var items = value.Items;
        for (int i = 0; i < items.Count; i++)
        {
            if (!string.Equals(items[i].Signature, element, StringComparison.Ordinal))
                throw new LinuxDBusException($"Array item {i} has signature '{items[i].Signature}', expected '{element}'.");
            WriteValue(items[i]);
        }
        PatchUInt32(lengthPosition, unchecked((uint)(_position - contentStart)));
    }

    void Ensure(int extra)
    {
        if (_position + extra <= _buffer.Length) return;
        int size = _buffer.Length * 2;
        while (size < _position + extra) size *= 2;
        System.Array.Resize(ref _buffer, size);
    }
}

/// <summary>从字节块读取 D-Bus 值（小端或大端），所有越界都抛 <see cref="LinuxDBusException"/>。</summary>
internal sealed class LinuxDBusReader
{
    readonly byte[] _buffer;
    readonly int _start;
    readonly int _end;
    readonly bool _bigEndian;
    int _position;

    public LinuxDBusReader(byte[] buffer, int offset, int length, bool bigEndian)
    {
        if (buffer is null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || length < 0 || offset + length > buffer.Length)
            throw new ArgumentOutOfRangeException(nameof(length));
        _buffer = buffer;
        _start = offset;
        _end = offset + length;
        _bigEndian = bigEndian;
    }

    /// <summary>相对数据块起点的位置（对齐以数据块起点为基准；消息头与消息体都从 8 字节边界开始）。</summary>
    public int Position => _position;

    public int Length => _end - _start;

    public void Align(int alignment)
    {
        while ((_position & (alignment - 1)) != 0)
        {
            if (_position >= Length) throw new LinuxDBusException("Alignment padding runs past the end of the message.");
            _position++;
        }
    }

    public byte ReadRawByte()
    {
        if (_position >= Length) throw new LinuxDBusException("Unexpected end of D-Bus message.");
        return _buffer[_start + _position++];
    }

    public ushort ReadRawUInt16()
    {
        if (_position + 2 > Length) throw new LinuxDBusException("Unexpected end of D-Bus message.");
        int p = _start + _position;
        _position += 2;
        return _bigEndian ? (ushort)((_buffer[p] << 8) | _buffer[p + 1]) : (ushort)(_buffer[p] | (_buffer[p + 1] << 8));
    }

    public uint ReadRawUInt32()
    {
        if (_position + 4 > Length) throw new LinuxDBusException("Unexpected end of D-Bus message.");
        int p = _start + _position;
        _position += 4;
        return LinuxDBusWire.ReadUInt32(_buffer, p, _bigEndian);
    }

    public ulong ReadRawUInt64()
    {
        if (_position + 8 > Length) throw new LinuxDBusException("Unexpected end of D-Bus message.");
        int p = _start + _position;
        _position += 8;
        ulong value = 0;
        if (_bigEndian)
            for (int i = 0; i < 8; i++) value = (value << 8) | _buffer[p + i];
        else
            for (int i = 7; i >= 0; i--) value = (value << 8) | _buffer[p + i];
        return value;
    }

    /// <summary>读取一个完整类型（允许字典项，用于数组元素）。</summary>
    public LinuxDBusValue ReadValue(string signature)
    {
        string type = LinuxDBusSignature.ParseArrayElement(signature);
        switch (type[0])
        {
            case 'y':
                return LinuxDBusValue.Byte(ReadRawByte());
            case 'b':
            {
                Align(4);
                uint raw = ReadRawUInt32();
                if (raw > 1) throw new LinuxDBusException($"Invalid D-Bus boolean value {raw}.");
                return LinuxDBusValue.Boolean(raw != 0);
            }
            case 'n': Align(2); return LinuxDBusValue.Int16(unchecked((short)ReadRawUInt16()));
            case 'q': Align(2); return LinuxDBusValue.UInt16(ReadRawUInt16());
            case 'i': Align(4); return LinuxDBusValue.Int32(unchecked((int)ReadRawUInt32()));
            case 'u': Align(4); return LinuxDBusValue.UInt32(ReadRawUInt32());
            case 'h': Align(4); return LinuxDBusValue.UnixFd(ReadRawUInt32());
            case 'x': Align(8); return LinuxDBusValue.Int64(unchecked((long)ReadRawUInt64()));
            case 't': Align(8); return LinuxDBusValue.UInt64(ReadRawUInt64());
            case 'd': Align(8); return LinuxDBusValue.Double(BitConverter.Int64BitsToDouble(unchecked((long)ReadRawUInt64())));
            case 's': return LinuxDBusValue.String(ReadStringLike());
            case 'o': return LinuxDBusValue.ObjectPath(ReadStringLike());
            case 'g': return LinuxDBusValue.TypeSignature(ReadSignatureString());
            case 'v':
            {
                string payloadType = ReadSignatureString();
                if (payloadType.Length == 0) throw new LinuxDBusException("Variant has an empty signature.");
                return LinuxDBusValue.Variant(ReadValue(LinuxDBusSignature.ParseSingle(payloadType)));
            }
            case 'a':
                return ReadArray(type.Substring(1));
            case '(':
            {
                Align(8);
                var types = LinuxDBusSignature.ParseAll(type.Substring(1, type.Length - 2));
                var fields = new LinuxDBusValue[types.Count];
                for (int i = 0; i < fields.Length; i++) fields[i] = ReadValue(types[i]);
                return LinuxDBusValue.Struct(fields);
            }
            case '{':
            {
                Align(8);
                var types = LinuxDBusSignature.ParseAll(type.Substring(1, type.Length - 2));
                if (types.Count != 2) throw new LinuxDBusException("A dict entry needs exactly two types.");
                var key = ReadValue(types[0]);
                var value = ReadValue(types[1]);
                return LinuxDBusValue.DictEntry(key, value);
            }
            default:
                throw new LinuxDBusException($"Cannot read D-Bus type '{type}'.");
        }
    }

    /// <summary>按顶层多值签名依次读取。</summary>
    public IReadOnlyList<LinuxDBusValue> ReadAll(string signature)
    {
        var types = LinuxDBusSignature.ParseAll(signature);
        var values = new List<LinuxDBusValue>(types.Count);
        for (int i = 0; i < types.Count; i++) values.Add(ReadValue(types[i]));
        return values;
    }

    string ReadStringLike()
    {
        Align(4);
        uint length = ReadRawUInt32();
        if (length > (uint)Length || _position + (int)length + 1 > Length)
            throw new LinuxDBusException("D-Bus string runs past the end of the message.");
        string value = Encoding.UTF8.GetString(_buffer, _start + _position, (int)length);
        _position += (int)length;
        if (ReadRawByte() != 0) throw new LinuxDBusException("D-Bus string is not nul terminated.");
        return value;
    }

    string ReadSignatureString()
    {
        int length = ReadRawByte();
        if (_position + length + 1 > Length)
            throw new LinuxDBusException("D-Bus signature runs past the end of the message.");
        string value = Encoding.ASCII.GetString(_buffer, _start + _position, length);
        _position += length;
        if (ReadRawByte() != 0) throw new LinuxDBusException("D-Bus signature is not nul terminated.");
        return value;
    }

    LinuxDBusValue ReadArray(string elementType)
    {
        Align(4);
        uint length = ReadRawUInt32();
        if (length > (uint)Length) throw new LinuxDBusException("D-Bus array runs past the end of the message.");
        Align(LinuxDBusSignature.Alignment(elementType[0]));
        int end = _position + (int)length;
        if (end > Length) throw new LinuxDBusException("D-Bus array runs past the end of the message.");
        if (elementType == "y")
        {
            var raw = new byte[length];
            Buffer.BlockCopy(_buffer, _start + _position, raw, 0, (int)length);
            _position = end;
            return LinuxDBusValue.ByteArray(raw);
        }
        var items = new List<LinuxDBusValue>();
        while (_position < end) items.Add(ReadValue(elementType));
        if (_position != end) throw new LinuxDBusException("D-Bus array length does not match its elements.");
        return LinuxDBusValue.Array(elementType, items);
    }
}

/// <summary>一条完整的 D-Bus 消息。</summary>
internal sealed class LinuxDBusMessage
{
    public LinuxDBusMessageType Type { get; set; }
    public LinuxDBusMessageFlags Flags { get; set; }
    public uint Serial { get; set; }
    public string? Path { get; set; }
    public string? Interface { get; set; }
    public string? Member { get; set; }
    public string? ErrorName { get; set; }

    /// <summary>所回复调用的序列号；0 表示没有 REPLY_SERIAL 头（合法序列号从 1 开始）。</summary>
    public uint ReplySerial { get; set; }
    public string? Destination { get; set; }
    public string? Sender { get; set; }

    /// <summary>UNIX_FDS 头：随消息发送的 fd 个数（<see cref="LinuxDBusClient.SendWithUnixFds"/> 自动填写）。</summary>
    public uint UnixFds { get; set; }
    public IReadOnlyList<LinuxDBusValue> Body { get; set; } = Array.Empty<LinuxDBusValue>();

    public bool HasReplySerial => ReplySerial != 0;

    /// <summary>body 各值签名的拼接（消息头的 SIGNATURE 字段）。</summary>
    public string BodySignature => LinuxDBusSignature.Of(Body);

    public static LinuxDBusMessage MethodCall(string? dest, string path, string? iface, string member, params LinuxDBusValue[] body) =>
        new()
        {
            Type = LinuxDBusMessageType.MethodCall,
            Destination = dest,
            Path = path,
            Interface = iface,
            Member = member,
            Body = body ?? Array.Empty<LinuxDBusValue>(),
        };

    public static LinuxDBusMessage MethodReturn(uint replySerial, params LinuxDBusValue[] body) =>
        new()
        {
            Type = LinuxDBusMessageType.MethodReturn,
            ReplySerial = replySerial,
            Body = body ?? Array.Empty<LinuxDBusValue>(),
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
            Body = body ?? Array.Empty<LinuxDBusValue>(),
        };
}

/// <summary>纯 C# D-Bus 线协议：消息编码（小端）、解码（小端 / 大端）与流上的分帧读取。</summary>
internal static class LinuxDBusWire
{
    public const int FixedHeaderSize = 16;
    public const int MaxMessageSize = 128 * 1024 * 1024;

    public static byte[] Encode(LinuxDBusMessage msg)
    {
        if (msg is null) throw new ArgumentNullException(nameof(msg));
        string bodySig = msg.BodySignature;
        LinuxDBusSignature.ParseAll(bodySig);

        var writer = new LinuxDBusWriter(128);
        writer.WriteRawByte((byte)'l'); // 小端
        writer.WriteRawByte((byte)msg.Type);
        writer.WriteRawByte((byte)msg.Flags);
        writer.WriteRawByte(1); // 协议版本
        int bodyLengthPosition = writer.Position;
        writer.WriteRawUInt32(0);
        writer.WriteRawUInt32(msg.Serial);
        int fieldsLengthPosition = writer.Position;
        writer.WriteRawUInt32(0);

        int fieldsStart = writer.Position;
        if (msg.Path is not null) WriteHeaderField(writer, LinuxDBusHeaderField.Path, LinuxDBusValue.ObjectPath(msg.Path));
        if (msg.Interface is not null) WriteHeaderField(writer, LinuxDBusHeaderField.Interface, LinuxDBusValue.String(msg.Interface));
        if (msg.Member is not null) WriteHeaderField(writer, LinuxDBusHeaderField.Member, LinuxDBusValue.String(msg.Member));
        if (msg.ErrorName is not null) WriteHeaderField(writer, LinuxDBusHeaderField.ErrorName, LinuxDBusValue.String(msg.ErrorName));
        if (msg.HasReplySerial) WriteHeaderField(writer, LinuxDBusHeaderField.ReplySerial, LinuxDBusValue.UInt32(msg.ReplySerial));
        if (msg.Destination is not null) WriteHeaderField(writer, LinuxDBusHeaderField.Destination, LinuxDBusValue.String(msg.Destination));
        if (msg.Sender is not null) WriteHeaderField(writer, LinuxDBusHeaderField.Sender, LinuxDBusValue.String(msg.Sender));
        if (bodySig.Length > 0) WriteHeaderField(writer, LinuxDBusHeaderField.Signature, LinuxDBusValue.TypeSignature(bodySig));
        if (msg.UnixFds != 0) WriteHeaderField(writer, LinuxDBusHeaderField.UnixFds, LinuxDBusValue.UInt32(msg.UnixFds));
        int fieldsEnd = writer.Position;

        writer.Align(8);
        int bodyStart = writer.Position;
        for (int i = 0; i < msg.Body.Count; i++) writer.WriteValue(msg.Body[i]);
        int bodyEnd = writer.Position;

        writer.PatchUInt32(fieldsLengthPosition, unchecked((uint)(fieldsEnd - fieldsStart)));
        writer.PatchUInt32(bodyLengthPosition, unchecked((uint)(bodyEnd - bodyStart)));
        return writer.ToArray();
    }

    /// <summary>从流读取一条完整消息；连接在消息边界或中途关闭时返回 null。</summary>
    public static LinuxDBusMessage? ReadMessage(Stream stream)
    {
        var header = new byte[FixedHeaderSize];
        if (!ReadExact(stream, header, 0, FixedHeaderSize)) return null;
        int total = GetTotalLength(header);
        if (total == FixedHeaderSize) return Decode(header);
        var full = new byte[total];
        Buffer.BlockCopy(header, 0, full, 0, FixedHeaderSize);
        if (!ReadExact(stream, full, FixedHeaderSize, total - FixedHeaderSize)) return null;
        return Decode(full);
    }

    public static async ValueTask<LinuxDBusMessage> ReadMessageAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[FixedHeaderSize];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        int total = GetTotalLength(header);
        var full = new byte[total];
        Buffer.BlockCopy(header, 0, full, 0, FixedHeaderSize);
        await stream.ReadExactlyAsync(full.AsMemory(FixedHeaderSize), cancellationToken).ConfigureAwait(false);
        return Decode(full);
    }

    /// <summary>由固定头（16 字节）计算整条消息的字节数。传输层先读 16 字节，再读余下部分。</summary>
    public static int GetTotalLength(byte[] header)
    {
        if (header is null) throw new ArgumentNullException(nameof(header));
        if (header.Length < FixedHeaderSize) throw new LinuxDBusException("D-Bus header is shorter than 16 bytes.");
        bool bigEndian = ReadEndianness(header[0]);
        uint bodyLength = ReadUInt32(header, 4, bigEndian);
        uint fieldsLength = ReadUInt32(header, 12, bigEndian);
        if (bodyLength > MaxMessageSize || fieldsLength > MaxMessageSize)
            throw new LinuxDBusException("D-Bus message exceeds 128 MiB.");
        long total = Align8(FixedHeaderSize + (long)fieldsLength) + bodyLength;
        if (total > MaxMessageSize) throw new LinuxDBusException("D-Bus message exceeds 128 MiB.");
        return (int)total;
    }

    public static LinuxDBusMessage Decode(byte[] buffer) => Decode(buffer, 0, buffer?.Length ?? 0);

    public static LinuxDBusMessage Decode(byte[] data, int offset, int length)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (offset < 0 || length < FixedHeaderSize || offset + length > data.Length)
            throw new LinuxDBusException("Truncated D-Bus header.");

        bool bigEndian = ReadEndianness(data[offset]);
        byte type = data[offset + 1];
        if (type < 1 || type > 4) throw new LinuxDBusException($"Invalid D-Bus message type {type}.");
        if (data[offset + 3] != 1) throw new LinuxDBusException($"Unsupported D-Bus protocol version {data[offset + 3]}.");
        uint bodyLength = ReadUInt32(data, offset + 4, bigEndian);
        uint serial = ReadUInt32(data, offset + 8, bigEndian);
        uint fieldsLength = ReadUInt32(data, offset + 12, bigEndian);
        if (bodyLength > MaxMessageSize || fieldsLength > MaxMessageSize)
            throw new LinuxDBusException("D-Bus message exceeds 128 MiB.");

        long fieldsEnd = FixedHeaderSize + (long)fieldsLength;
        if (fieldsEnd > length) throw new LinuxDBusException("D-Bus header fields run past the end of the message.");
        int bodyStart = Align8(fieldsEnd);
        if ((long)bodyStart + bodyLength > length) throw new LinuxDBusException("D-Bus body runs past the end of the message.");

        var msg = new LinuxDBusMessage
        {
            Type = (LinuxDBusMessageType)type,
            Flags = (LinuxDBusMessageFlags)data[offset + 2],
            Serial = serial,
        };

        // 头字段数组 a(yv) 的内容从偏移 16 开始（8 字节对齐），各结构按 8 对齐
        var fields = new LinuxDBusReader(data, offset + FixedHeaderSize, (int)fieldsLength, bigEndian);
        string bodySig = "";
        while (fields.Position < fields.Length)
        {
            fields.Align(8);
            if (fields.Position >= fields.Length) break;
            byte code = fields.ReadRawByte();
            var payload = fields.ReadValue("v").Inner
                ?? throw new LinuxDBusException("D-Bus header field has no variant payload.");
            switch ((LinuxDBusHeaderField)code)
            {
                case LinuxDBusHeaderField.Path: msg.Path = payload.AsString(); break;
                case LinuxDBusHeaderField.Interface: msg.Interface = payload.AsString(); break;
                case LinuxDBusHeaderField.Member: msg.Member = payload.AsString(); break;
                case LinuxDBusHeaderField.ErrorName: msg.ErrorName = payload.AsString(); break;
                case LinuxDBusHeaderField.ReplySerial: msg.ReplySerial = payload.AsUInt32(); break;
                case LinuxDBusHeaderField.Destination: msg.Destination = payload.AsString(); break;
                case LinuxDBusHeaderField.Sender: msg.Sender = payload.AsString(); break;
                case LinuxDBusHeaderField.Signature: bodySig = payload.AsString(); break;
                case LinuxDBusHeaderField.UnixFds: msg.UnixFds = payload.AsUInt32(); break;
                // 未知头字段按规范忽略
            }
        }

        if (bodySig.Length > 0)
        {
            var body = new LinuxDBusReader(data, offset + bodyStart, (int)bodyLength, bigEndian);
            msg.Body = body.ReadAll(bodySig);
            if (body.Position != body.Length)
                throw new LinuxDBusException("D-Bus body length does not match its signature.");
        }
        else if (bodyLength != 0)
        {
            throw new LinuxDBusException("D-Bus message has a body but no signature.");
        }
        return msg;
    }

    static void WriteHeaderField(LinuxDBusWriter writer, LinuxDBusHeaderField code, LinuxDBusValue value)
    {
        writer.Align(8);
        writer.WriteRawByte((byte)code);
        writer.WriteValue(LinuxDBusValue.Variant(value));
    }

    static bool ReadEndianness(byte value) => value switch
    {
        (byte)'l' => false,
        (byte)'B' => true,
        _ => throw new LinuxDBusException($"Invalid D-Bus endianness byte 0x{value:X2}."),
    };

    internal static uint ReadUInt32(byte[] buf, int offset, bool be) => be
        ? ((uint)buf[offset] << 24) | ((uint)buf[offset + 1] << 16) | ((uint)buf[offset + 2] << 8) | buf[offset + 3]
        : buf[offset] | ((uint)buf[offset + 1] << 8) | ((uint)buf[offset + 2] << 16) | ((uint)buf[offset + 3] << 24);

    static int Align8(long value) => (int)((value + 7) & ~7L);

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

/// <summary>
/// 解析后的 D-Bus 服务器地址（只支持 unix 传输：文件系统路径或 Linux 抽象命名空间）。
/// 解析 <c>DBUS_SESSION_BUS_ADDRESS</c> / <c>AT_SPI_BUS_ADDRESS</c> 形式的多段地址：分号分隔，
/// 每段 <c>transport:key=value,...</c>，值按 <c>%xx</c> 转义。纯逻辑，单测覆盖。
/// </summary>
internal sealed class LinuxDBusAddress
{
    public LinuxDBusAddress(string path, bool isAbstract, string? guid = null)
    {
        Path = path;
        IsAbstract = isAbstract;
        Guid = guid;
    }

    /// <summary>套接字路径或抽象名（不含前导 NUL）。</summary>
    public string Path { get; }
    public bool IsAbstract { get; }

    /// <summary>服务器 GUID（地址里的 <c>guid=</c>，可选）。</summary>
    public string? Guid { get; }

    public override string ToString() => (IsAbstract ? "unix:abstract=" : "unix:path=") + Path;

    public static bool TryParse(string? address, out LinuxDBusAddress? parsed) => TryParse(address, out parsed, out _);

    /// <summary>
    /// 选择第一个可用的 unix 地址段（同一段同时有 path 与 abstract 时取 path）。
    /// 没有 unix 段、或缺少 path/abstract 时返回 false 并给出原因；绝不抛异常。
    /// </summary>
    public static bool TryParse(string? address, out LinuxDBusAddress? parsed, out string? error)
    {
        parsed = null;
        error = null;
        if (string.IsNullOrWhiteSpace(address))
        {
            error = "The D-Bus address is empty.";
            return false;
        }

        foreach (string rawEntry in address!.Split(';'))
        {
            string entry = rawEntry.Trim();
            if (entry.Length == 0) continue;
            int colon = entry.IndexOf(':');
            if (colon <= 0)
            {
                error ??= $"Invalid D-Bus address entry '{entry}'.";
                continue;
            }
            // tcp / nonce-tcp / launchd 等不支持，继续找下一段
            if (!string.Equals(entry.Substring(0, colon), "unix", StringComparison.Ordinal)) continue;

            string? path = null;
            string? abstractName = null;
            string? guid = null;
            foreach (string rawPair in entry.Substring(colon + 1).Split(','))
            {
                string pair = rawPair.Trim();
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                if (eq <= 0)
                {
                    error ??= $"Invalid D-Bus address option '{pair}'.";
                    continue;
                }
                string key = pair.Substring(0, eq);
                string value = PercentDecode(pair.Substring(eq + 1));
                if (key == "path") path = value;
                else if (key == "abstract") abstractName = value;
                else if (key == "guid") guid = value;
            }

            if (!string.IsNullOrEmpty(path))
            {
                parsed = new LinuxDBusAddress(path!, isAbstract: false, guid);
                return true;
            }
            if (!string.IsNullOrEmpty(abstractName))
            {
                parsed = new LinuxDBusAddress(abstractName!, isAbstract: true, guid);
                return true;
            }
            error ??= $"Unix D-Bus address entry '{entry}' has neither 'path' nor 'abstract'.";
        }

        error ??= "The D-Bus address has no supported unix transport.";
        return false;
    }

    /// <summary>
    /// 把裸路径（某些 <c>AT_SPI_BUS_ADDRESS</c> / <c>GetAddress</c> 返回值不带传输前缀）规范为 <c>unix:path=</c> 地址；空值返回 null。
    /// </summary>
    public static string? Normalize(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        return address!.IndexOf(':') < 0 ? "unix:path=" + address : address;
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

    /// <summary>解析地址里的 <c>%xx</c>；不合法的转义保留原样（与 libdbus 的宽松行为一致），非 ASCII 字符按 UTF-8 编码。</summary>
    public static string PercentDecode(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (value.IndexOf('%') < 0) return value;
        var bytes = new List<byte>(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '%' && i + 2 < value.Length && TryHex(value[i + 1], out int hi) && TryHex(value[i + 2], out int lo))
            {
                bytes.Add((byte)((hi << 4) | lo));
                i += 2;
            }
            else if (c < 0x80)
            {
                bytes.Add((byte)c);
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    static bool TryHex(char c, out int value)
    {
        if (c >= '0' && c <= '9') { value = c - '0'; return true; }
        if (c >= 'a' && c <= 'f') { value = c - 'a' + 10; return true; }
        if (c >= 'A' && c <= 'F') { value = c - 'A' + 10; return true; }
        value = 0;
        return false;
    }
}

/// <summary><c>OK</c> 回复及其可选服务器 GUID。</summary>
internal sealed record LinuxDBusAuthOk(string? Guid);

/// <summary><c>REJECTED</c> 回复及其可用机制列表。</summary>
internal sealed record LinuxDBusAuthRejected(string? Mechanisms);

/// <summary><c>ERROR</c> 回复及其错误说明。</summary>
internal sealed record LinuxDBusAuthError(string? Message);

/// <summary><c>DATA</c> 回复及其负载。</summary>
internal sealed record LinuxDBusAuthData(string? Payload);

/// <summary>未识别或空回复。</summary>
internal sealed record LinuxDBusAuthUnknown(string? Arguments);

/// <summary>一条 SASL 服务器回复。</summary>
internal union LinuxDBusAuthReply(LinuxDBusAuthOk, LinuxDBusAuthRejected, LinuxDBusAuthError, LinuxDBusAuthData, LinuxDBusAuthUnknown);

/// <summary>
/// D-Bus 的 SASL EXTERNAL 认证（本机 uid 由内核 socket 凭证验证）：纯字符串构造与回复解析，
/// 单测覆盖；真正的行读写由 <see cref="LinuxDBusClient.Authenticate"/> 完成。
/// </summary>
internal static class LinuxDBusAuth
{
    /// <summary>发送给服务器的首包：一个 NUL 字节 + <c>AUTH EXTERNAL &lt;hex(uid)&gt;</c>。</summary>
    public static byte[] BuildExternalInitialBytes(string uid)
    {
        if (uid is null) throw new ArgumentNullException(nameof(uid));
        byte[] command = Encoding.ASCII.GetBytes("AUTH EXTERNAL " + HexEncode(uid) + "\r\n");
        var result = new byte[command.Length + 1];
        Buffer.BlockCopy(command, 0, result, 1, command.Length);
        return result;
    }

    /// <summary><c>BEGIN</c> 指令；认证成功后服务器不再发送行。</summary>
    public static byte[] BuildBeginBytes() => Encoding.ASCII.GetBytes("BEGIN\r\n");

    /// <summary><c>NEGOTIATE_UNIX_FD</c> 指令：在 <c>OK</c> 之后、<c>BEGIN</c> 之前请求传递 Unix fd。</summary>
    public static byte[] BuildNegotiateUnixFdBytes() => Encoding.ASCII.GetBytes("NEGOTIATE_UNIX_FD\r\n");

    /// <summary>服务器是否同意传递 Unix fd（<c>AGREE_UNIX_FD</c>；拒绝时回复 <c>ERROR</c>）。</summary>
    public static bool IsAgreeUnixFd(string? line) =>
        line is not null && string.Equals(line.Trim(), "AGREE_UNIX_FD", StringComparison.Ordinal);

    /// <summary>ASCII 字符串的十六进制（EXTERNAL 机制要求 uid 的十进制字符串再十六进制编码）。</summary>
    public static string HexEncode(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        var sb = new StringBuilder(bytes.Length * 2);
        for (int i = 0; i < bytes.Length; i++)
        {
            sb.Append("0123456789abcdef"[bytes[i] >> 4]);
            sb.Append("0123456789abcdef"[bytes[i] & 0xF]);
        }
        return sb.ToString();
    }

    /// <summary>解析一行（可带 <c>\r\n</c>）SASL 回复。</summary>
    public static LinuxDBusAuthReply ParseReply(string? line)
    {
        if (line is null) return new LinuxDBusAuthUnknown(null);
        string trimmed = line.TrimEnd('\r', '\n');
        if (trimmed.Length == 0) return new LinuxDBusAuthUnknown(null);

        string? arguments = null;
        string command = trimmed;
        int space = trimmed.IndexOf(' ');
        if (space >= 0)
        {
            command = trimmed.Substring(0, space);
            arguments = trimmed.Substring(space + 1).Trim();
        }

        return command.ToUpperInvariant() switch
        {
            "OK" => new LinuxDBusAuthOk(string.IsNullOrEmpty(arguments) ? null : arguments),
            "REJECTED" => new LinuxDBusAuthRejected(arguments),
            "ERROR" => new LinuxDBusAuthError(arguments),
            "DATA" => new LinuxDBusAuthData(arguments),
            _ => new LinuxDBusAuthUnknown(arguments),
        };
    }
}

/// <summary>unix 套接字传输与总线连接（会话总线、AT-SPI2 无障碍总线）。只在 Linux 上连接；其他系统返回 null。</summary>
internal static class LinuxDBusTransport
{
    public const string DBusService = "org.freedesktop.DBus";
    public const string DBusPath = "/org/freedesktop/DBus";
    public const string A11yBusService = "org.a11y.Bus";
    public const string A11yBusPath = "/org/a11y/bus";
    public const string A11yAddressVariable = "AT_SPI_BUS_ADDRESS";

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

    public static Stream? TryConnect(LinuxDBusAddress address) => TryConnect(address, out _);

    /// <summary>连接 unix 套接字（抽象命名空间以前导 NUL 表示）；失败返回 null 并给出原因，绝不抛异常。</summary>
    public static Stream? TryConnect(LinuxDBusAddress address, out string? error)
    {
        error = null;
        if (address is null) { error = "No D-Bus address."; return null; }
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            error = "Unix D-Bus sockets are only available on Linux.";
            return null;
        }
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
        catch (Exception e)
        {
            error = $"connect('{address}') failed: {e.Message}";
            socket?.Dispose();
            return null;
        }
    }

    /// <summary>连接会话总线；<paramref name="negotiateUnixFds"/> 为 true 时请求传递 Unix fd（见 <see cref="LinuxDBusClient.UnixFdsNegotiated"/>）。</summary>
    public static LinuxDBusClient? TryConnectSessionBus(int timeoutMilliseconds = Timeout.Infinite, bool negotiateUnixFds = false)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return null;
        string uid = GetUid().ToString(CultureInfo.InvariantCulture);
        return TryConnectBus(LinuxDBusAddress.ResolveSessionBusAddress(uid), timeoutMilliseconds, out _, negotiateUnixFds);
    }

    /// <summary>
    /// 连接任意 unix 总线地址并完成 EXTERNAL 认证与 Hello；任一步失败返回 null 并给出原因，绝不抛异常。
    /// <paramref name="timeoutMilliseconds"/> 大于 0 时作为连接的读写超时保留（短连接用），否则阻塞读取。
    /// </summary>
    public static LinuxDBusClient? TryConnectBus(string? address, int timeoutMilliseconds, out string? error, bool negotiateUnixFds = false)
    {
        error = null;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) { error = "unsupported OS"; return null; }
        LinuxDBusClient? client = null;
        try
        {
            if (!LinuxDBusAddress.TryParse(address, out var parsed, out error) || parsed is null) return null;
            var stream = TryConnect(parsed, out error);
            if (stream is null) return null;

            client = new LinuxDBusClient(stream);
            if (timeoutMilliseconds > 0) stream.ReadTimeout = stream.WriteTimeout = timeoutMilliseconds;
            client.Authenticate(GetUid().ToString(CultureInfo.InvariantCulture), negotiateUnixFds: negotiateUnixFds);
            // 没有保留的读超时时，Hello 仍以默认超时为界，避免卡死在不应答的总线上
            client.Hello(timeoutMilliseconds > 0 ? 0 : LinuxDBusClient.DefaultTimeoutMs);
            var ready = client;
            client = null;
            return ready;
        }
        catch (Exception e)
        {
            error = e.GetType().Name + ": " + e.Message;
            return null;
        }
        finally
        {
            client?.Dispose();
        }
    }

    /// <summary>
    /// AT-SPI2 无障碍总线地址：优先 <c>AT_SPI_BUS_ADDRESS</c>，否则在会话总线上调用 <c>org.a11y.Bus.GetAddress</c>。
    /// 结果已规范为带传输前缀的地址；不可用时返回 null。绝不抛异常。
    /// </summary>
    public static string? ResolveA11yBusAddress(out bool fromEnvironment)
    {
        string? env = Environment.GetEnvironmentVariable(A11yAddressVariable);
        fromEnvironment = !string.IsNullOrEmpty(env);
        if (fromEnvironment) return LinuxDBusAddress.Normalize(env);
        try
        {
            using var session = TryConnectSessionBus(LinuxDBusClient.DefaultTimeoutMs);
            return session is null ? null : LinuxDBusAddress.Normalize(session.GetA11yBusAddress());
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// 纯 C# D-Bus 客户端（无 libdbus、无 NuGet）：SASL EXTERNAL 认证、序列号、同步 / 异步方法调用、
/// 方法回复与信号发送，以及一个读取线程把入站消息交给回调。传输只是一个 <see cref="Stream"/>，
/// 因此单测可以用进程内 socket 驱动一个假总线。
/// <para>
/// <see cref="StartReader"/> 之前的同步调用直接在调用线程上顺序读取（连接阶段）；之后由读取线程分发回复，
/// 调用线程等待（带超时）。读取线程上的回调应自行封送到 UI 线程；单个回调抛出的异常不会终止连接。
/// </para>
/// </summary>
internal sealed class LinuxDBusClient : IDisposable
{
    /// <summary>默认的调用 / 认证超时。</summary>
    public const int DefaultTimeoutMs = 5000;

    readonly Stream _stream;
    readonly Socket? _socket;
    readonly object _writeLock = new();
    readonly object _stateLock = new();
    readonly ConcurrentDictionary<uint, ManualResetEventSlim> _waiters = new();
    readonly ConcurrentDictionary<uint, LinuxDBusMessage> _replies = new();
    Action<LinuxDBusMessage>? _incomingHandler;
    Action<Exception?>? _closedHandler;
    Thread? _readerThread;
    int _nextSerial;
    volatile bool _closed;

    public LinuxDBusClient(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        // 只有真正的 unix 套接字才能附带 SCM_RIGHTS；单测里的内存流不协商 fd。
        if (stream is NetworkStream { Socket: { AddressFamily: AddressFamily.Unix } socket }) _socket = socket;
    }

    public bool IsClosed => _closed;

    /// <summary>认证时服务器同意了 <c>NEGOTIATE_UNIX_FD</c>，可以用 <see cref="SendWithUnixFds"/> 发送 fd。</summary>
    public bool UnixFdsNegotiated { get; private set; }

    /// <summary>Hello 之后的总线唯一名（如 <c>:1.42</c>）。</summary>
    public string? UniqueName { get; private set; }

    /// <summary>
    /// 执行 SASL EXTERNAL 握手：首包是 NUL + <c>AUTH EXTERNAL &lt;hex(uid)&gt;</c>，服务器回复 <c>OK</c> 后发送 <c>BEGIN</c>。
    /// <paramref name="negotiateUnixFds"/> 为 true 时在 <c>BEGIN</c> 之前发送 <c>NEGOTIATE_UNIX_FD</c>，结果见
    /// <see cref="UnixFdsNegotiated"/>（服务器拒绝不算认证失败）。失败抛出 <see cref="LinuxDBusAuthException"/>。
    /// </summary>
    public void Authenticate(string uidDecimal, int timeoutMs = DefaultTimeoutMs, bool negotiateUnixFds = false)
    {
        if (uidDecimal is null) throw new ArgumentNullException(nameof(uidDecimal));
        int previous = SetReadTimeout(timeoutMs);
        try
        {
            WriteRaw(LinuxDBusAuth.BuildExternalInitialBytes(uidDecimal));
            string? line = ReadAsciiLine();
            var reply = LinuxDBusAuth.ParseReply(line);
            if (reply is not LinuxDBusAuthOk)
            {
                throw new LinuxDBusAuthException(reply is LinuxDBusAuthRejected rejected
                    ? $"D-Bus EXTERNAL auth rejected (offered: {rejected.Mechanisms ?? "none"})."
                    : "D-Bus EXTERNAL auth rejected: " + (line ?? "<eof>"));
            }
            if (negotiateUnixFds && _socket is not null)
            {
                WriteRaw(LinuxDBusAuth.BuildNegotiateUnixFdBytes());
                UnixFdsNegotiated = LinuxDBusAuth.IsAgreeUnixFd(ReadAsciiLine());
            }
            WriteRaw(LinuxDBusAuth.BuildBeginBytes());
        }
        finally
        {
            SetReadTimeout(previous);
        }
    }

    /// <summary>org.freedesktop.DBus.Hello，设置并返回 <see cref="UniqueName"/>。</summary>
    public string Hello(int timeoutMs = 0)
    {
        var reply = CallChecked(LinuxDBusMessage.MethodCall(LinuxDBusTransport.DBusService, LinuxDBusTransport.DBusPath,
            LinuxDBusTransport.DBusService, "Hello"), timeoutMs);
        if (reply.Body.Count == 0 || reply.Body[0].Signature != "s")
            throw new LinuxDBusException("Hello reply did not contain a bus name.");
        UniqueName = reply.Body[0].AsString();
        return UniqueName;
    }

    /// <summary>org.freedesktop.DBus.RequestName；返回总线的结果码（1 = 成为主所有者）。</summary>
    public uint RequestName(string name, uint flags = 0u)
    {
        var reply = Call(LinuxDBusTransport.DBusService, LinuxDBusTransport.DBusPath, LinuxDBusTransport.DBusService, "RequestName",
            LinuxDBusValue.String(name), LinuxDBusValue.UInt32(flags));
        return reply.Type == LinuxDBusMessageType.MethodReturn && reply.Body.Count > 0 ? reply.Body[0].AsUInt32() : 0u;
    }

    public bool NameHasOwner(string name)
    {
        var reply = Call(LinuxDBusTransport.DBusService, LinuxDBusTransport.DBusPath, LinuxDBusTransport.DBusService, "NameHasOwner",
            LinuxDBusValue.String(name));
        return reply.Type == LinuxDBusMessageType.MethodReturn && reply.Body.Count > 0 && reply.Body[0].AsBoolean();
    }

    /// <summary>添加匹配规则（不等待回复）。</summary>
    public void AddMatch(string matchRule)
    {
        SendCallNoReply(LinuxDBusTransport.DBusService, LinuxDBusTransport.DBusPath, LinuxDBusTransport.DBusService, "AddMatch",
            LinuxDBusValue.String(matchRule));
    }

    /// <summary>向会话总线上的 <c>org.a11y.Bus</c> 查询 AT-SPI2 无障碍总线地址。</summary>
    public string GetA11yBusAddress(int timeoutMs = DefaultTimeoutMs)
    {
        var reply = CallChecked(LinuxDBusMessage.MethodCall(LinuxDBusTransport.A11yBusService, LinuxDBusTransport.A11yBusPath,
            LinuxDBusTransport.A11yBusService, "GetAddress"), timeoutMs);
        if (reply.Body.Count == 0 || reply.Body[0].Signature != "s")
            throw new LinuxDBusException("org.a11y.Bus.GetAddress did not return a string.");
        return reply.Body[0].AsString();
    }

    /// <summary>仅供独占连接顺序读取；与 StartReader 互斥，不为等待用户操作的请求常驻读线程。</summary>
    public ValueTask<LinuxDBusMessage> ReadMessageAsync(CancellationToken cancellationToken)
    {
        if (_readerThread is not null) throw new InvalidOperationException("D-Bus reader already running.");
        return LinuxDBusWire.ReadMessageAsync(_stream, cancellationToken);
    }

    /// <summary>
    /// 启动读取线程；<paramref name="onIncoming"/>（信号与入站方法调用）与 <paramref name="onClosed"/>（连接断开，参数为原因）
    /// 都在读取线程上调用。读取线程不受连接阶段的读超时影响。
    /// </summary>
    public void StartReader(Action<LinuxDBusMessage> onIncoming, Action<Exception?>? onClosed = null)
    {
        lock (_stateLock)
        {
            if (_readerThread is not null || _closed) return;
            _incomingHandler = onIncoming;
            _closedHandler = onClosed;
            SetReadTimeout(Timeout.Infinite);
            _readerThread = new Thread(ReaderLoop)
            {
                IsBackground = true,
                Name = "AwAUI.Linux.DBus.Reader",
            };
            _readerThread.Start();
        }
    }

    /// <summary>方法调用；返回 MethodReturn 或 Error 消息（不抛远端错误）。读取线程运行时最多等待 5 秒。</summary>
    public LinuxDBusMessage Call(string dest, string path, string iface, string member, params LinuxDBusValue[] body) =>
        Call(LinuxDBusMessage.MethodCall(dest, path, iface, member, body), 0);

    /// <summary>
    /// 方法调用；返回 MethodReturn 或 Error 消息。<paramref name="timeoutMs"/> 大于 0 时作为本次调用的超时；
    /// 否则同步阶段沿用连接的读超时，读取线程阶段使用 <see cref="DefaultTimeoutMs"/>。
    /// </summary>
    public LinuxDBusMessage Call(LinuxDBusMessage call, int timeoutMs)
    {
        if (call is null) throw new ArgumentNullException(nameof(call));
        if (_closed) throw new LinuxDBusException("D-Bus connection closed.");
        call.Serial = NextSerial();
        string what = $"{call.Interface}.{call.Member}";

        if (_readerThread is null)
        {
            int previous = timeoutMs > 0 ? SetReadTimeout(timeoutMs) : int.MinValue;
            try
            {
                SendEncoded(call);
                while (!_closed)
                {
                    var incoming = LinuxDBusWire.ReadMessage(_stream);
                    if (incoming is null) throw new LinuxDBusException("D-Bus connection closed.");
                    // 连接阶段收到的信号 / 其他消息直接忽略
                    if ((incoming.Type == LinuxDBusMessageType.MethodReturn || incoming.Type == LinuxDBusMessageType.Error)
                        && incoming.ReplySerial == call.Serial)
                        return incoming;
                }
                throw new LinuxDBusException("D-Bus connection closed.");
            }
            finally
            {
                if (previous != int.MinValue) SetReadTimeout(previous);
            }
        }

        using var waiter = new ManualResetEventSlim(false);
        _waiters[call.Serial] = waiter;
        try
        {
            SendEncoded(call);
            if (!waiter.Wait(timeoutMs > 0 ? timeoutMs : DefaultTimeoutMs))
                throw new LinuxDBusException($"D-Bus call '{what}' timed out.");
            if (_replies.TryRemove(call.Serial, out var reply))
                return reply;
            throw new LinuxDBusException($"D-Bus call '{what}' lost reply.");
        }
        finally
        {
            _waiters.TryRemove(call.Serial, out _);
        }
    }

    /// <summary>同 <see cref="Call(LinuxDBusMessage, int)"/>，但错误回复抛出 <see cref="LinuxDBusRemoteException"/>。</summary>
    public LinuxDBusMessage CallChecked(LinuxDBusMessage call, int timeoutMs = DefaultTimeoutMs)
    {
        var reply = Call(call, timeoutMs);
        if (reply.Type == LinuxDBusMessageType.Error)
        {
            string name = reply.ErrorName ?? "org.freedesktop.DBus.Error.Failed";
            string text = reply.Body.Count > 0 && reply.Body[0].Signature == "s" ? reply.Body[0].AsString() : name;
            throw new LinuxDBusRemoteException(name, text);
        }
        return reply;
    }

    /// <summary>发出不等待回复的方法调用（如 RegisterStatusNotifierItem、Registry.Embed）。</summary>
    public void SendCallNoReply(string dest, string path, string iface, string member, params LinuxDBusValue[] body)
    {
        var msg = LinuxDBusMessage.MethodCall(dest, path, iface, member, body);
        msg.Flags = LinuxDBusMessageFlags.NoReplyExpected;
        msg.Serial = NextSerial();
        SendEncoded(msg);
    }

    /// <summary>发送方法回复（目的地为调用方）；调用方带 NoReplyExpected 时忽略。</summary>
    public void Reply(LinuxDBusMessage call, params LinuxDBusValue[] body)
    {
        if ((call.Flags & LinuxDBusMessageFlags.NoReplyExpected) != 0) return;
        var reply = LinuxDBusMessage.MethodReturn(call.Serial, body);
        reply.Destination = call.Sender;
        reply.Serial = NextSerial();
        SendEncoded(reply);
    }

    /// <summary>发送错误回复（目的地为调用方）；调用方带 NoReplyExpected 时忽略。</summary>
    public void ReplyError(LinuxDBusMessage call, string errorName, string message)
    {
        if ((call.Flags & LinuxDBusMessageFlags.NoReplyExpected) != 0) return;
        var err = LinuxDBusMessage.Error(call.Serial, errorName, message);
        err.Destination = call.Sender;
        err.Serial = NextSerial();
        SendEncoded(err);
    }

    /// <summary>发送信号（不指定目的地；总线填充 sender）。</summary>
    public void EmitSignal(string path, string iface, string member, params LinuxDBusValue[] body) =>
        Send(LinuxDBusMessage.Signal(path, iface, member, body));

    /// <summary>发送一条消息；序列号为 0 时自动分配。写入是线程安全的；连接已关闭时静默丢弃。</summary>
    public void Send(LinuxDBusMessage msg)
    {
        if (msg.Serial == 0) msg.Serial = NextSerial();
        SendEncoded(msg);
    }

    /// <summary>
    /// 发送一条附带 Unix fd 的消息（如门户的 <c>ah</c> 参数）：消息体里的 <c>h</c> 值是 <paramref name="fds"/> 中的下标，
    /// UNIX_FDS 头由这里填写，fd 随消息的第一个字节经 SCM_RIGHTS 发出（总线在发送时复制 fd，调用方随后即可关闭）。
    /// 序列号为 0 时自动分配。连接未协商 fd 时抛出 <see cref="LinuxDBusException"/>。
    /// </summary>
    public void SendWithUnixFds(LinuxDBusMessage msg, IReadOnlyList<SafeHandle> fds)
    {
        if (msg is null) throw new ArgumentNullException(nameof(msg));
        if (fds is null) throw new ArgumentNullException(nameof(fds));
        if (fds.Count == 0)
        {
            Send(msg);
            return;
        }
        if (!UnixFdsNegotiated || _socket is null)
            throw new LinuxDBusException("Unix fd passing was not negotiated on this D-Bus connection.");
        if (fds.Count > LinuxDBusUnixFds.MaxFdsPerMessage)
            throw new LinuxDBusException($"Too many Unix fds for one D-Bus message ({fds.Count}).");
        if (_closed) throw new LinuxDBusException("D-Bus connection closed.");

        if (msg.Serial == 0) msg.Serial = NextSerial();
        msg.UnixFds = (uint)fds.Count;
        byte[] bytes = LinuxDBusWire.Encode(msg);
        var raw = new int[fds.Count];
        var added = new bool[fds.Count];
        try
        {
            for (int i = 0; i < raw.Length; i++)
            {
                fds[i].DangerousAddRef(ref added[i]);
                raw[i] = checked((int)fds[i].DangerousGetHandle());
            }
            lock (_writeLock)
            {
                if (_closed) throw new LinuxDBusException("D-Bus connection closed.");
                LinuxDBusUnixFds.Send(_socket, bytes, raw);
            }
        }
        finally
        {
            for (int i = 0; i < added.Length; i++)
                if (added[i]) fds[i].DangerousRelease();
        }
    }

    void SendEncoded(LinuxDBusMessage msg)
    {
        if (_closed) return;
        byte[] bytes = LinuxDBusWire.Encode(msg);
        WriteRaw(bytes);
    }

    void WriteRaw(byte[] bytes)
    {
        lock (_writeLock)
        {
            if (_closed) return;
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush();
        }
    }

    void ReaderLoop()
    {
        Exception? error = null;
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

                try { _incomingHandler?.Invoke(msg); }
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
            bool wasOpen = !_closed;
            _closed = true;
            if (wasOpen) { try { _stream.Dispose(); } catch { } }
            foreach (var kv in _waiters)
                kv.Value.Set();
            try { _closedHandler?.Invoke(error); } catch { }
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
        while (sb.Length < 16 * 1024)
        {
            int b = _stream.ReadByte();
            if (b < 0) return sb.Length == 0 ? null : sb.ToString();
            if (b == '\n') return sb.ToString();
            if (b != '\r') sb.Append((char)b);
        }
        throw new LinuxDBusException("D-Bus authentication reply line is too long.");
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
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ObjectDisposedException)
        {
            return Timeout.Infinite;
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_closed) return;
            _closed = true;
        }
        try { _stream.Dispose(); } catch { }
        foreach (var kv in _waiters)
            kv.Value.Set();
    }
}

/// <summary>
/// 经 <c>sendmsg</c> + <c>SCM_RIGHTS</c> 在 unix 套接字上附带 fd（.NET 没有托管 API）。控制消息的布局按 Linux 的
/// <c>cmsghdr</c>（<c>cmsg_len</c> 为 size_t，数据按 size_t 对齐；musl 在小端上的 <c>socklen_t + pad</c> 与之等价），
/// 由 <see cref="BuildRightsControl"/> 纯逻辑生成并单测。
/// </summary>
internal static unsafe class LinuxDBusUnixFds
{
    /// <summary>一条消息最多附带的 fd 数（与 libdbus 的 DBUS_MAXIMUM_MESSAGE_UNIX_FDS 同级，远小于内核 SCM_MAX_FD=253）。</summary>
    public const int MaxFdsPerMessage = 16;

    const int SOL_SOCKET = 1;
    const int SCM_RIGHTS = 1;
    const int MSG_NOSIGNAL = 0x4000;
    const int EINTR = 4;
    const int EAGAIN = 11;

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

    [DllImport("libc", EntryPoint = "sendmsg", SetLastError = true)]
    static extern nint SendMsgNative(int socket, MsgHdr* message, int flags);

    static int Align(int value, int alignment) => (value + alignment - 1) & ~(alignment - 1);

    /// <summary>
    /// 生成一个 <c>SCM_RIGHTS</c> 控制消息（CMSG_SPACE 字节）：<c>cmsg_len = CMSG_LEN(4n)</c>、<c>SOL_SOCKET</c>、
    /// <c>SCM_RIGHTS</c>，随后是小端 int 形式的 fd。<paramref name="sizeOfSizeT"/> 是目标的 size_t 宽度（4 或 8）。
    /// </summary>
    public static byte[] BuildRightsControl(ReadOnlySpan<int> fds, int sizeOfSizeT)
    {
        if (sizeOfSizeT is not (4 or 8)) throw new ArgumentOutOfRangeException(nameof(sizeOfSizeT));
        if (fds.Length == 0) throw new ArgumentException("At least one fd is required.", nameof(fds));
        int header = Align(sizeOfSizeT + 8, sizeOfSizeT);
        int length = header + fds.Length * 4;
        var buffer = new byte[header + Align(fds.Length * 4, sizeOfSizeT)];
        WriteInt32(buffer, 0, length); // cmsg_len 的高位（64 位）保持为 0
        WriteInt32(buffer, sizeOfSizeT, SOL_SOCKET);
        WriteInt32(buffer, sizeOfSizeT + 4, SCM_RIGHTS);
        for (int i = 0; i < fds.Length; i++) WriteInt32(buffer, header + i * 4, fds[i]);
        return buffer;
    }

    static void WriteInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    /// <summary>
    /// 把整条消息写入套接字，fd 附在第一次 <c>sendmsg</c> 上（dbus-broker 要求 fd 随消息的第一个字节到达）；
    /// 余下的字节用普通写入补齐。只在 Linux 上可用。
    /// </summary>
    public static void Send(Socket socket, byte[] bytes, ReadOnlySpan<int> fds)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            throw new PlatformNotSupportedException("SCM_RIGHTS fd passing is only implemented for Linux.");
        if (bytes.Length == 0) throw new ArgumentException("Cannot attach fds to an empty write.", nameof(bytes));
        byte[] control = BuildRightsControl(fds, sizeof(nuint));
        int fd = checked((int)socket.Handle);
        nint sent;
        fixed (byte* data = bytes)
        fixed (byte* cmsg = control)
        {
            var iov = new IoVec { Base = data, Length = (nuint)bytes.Length };
            var header = new MsgHdr { Iov = &iov, IovLength = 1, Control = cmsg, ControlLength = (nuint)control.Length };
            while (true)
            {
                sent = SendMsgNative(fd, &header, MSG_NOSIGNAL);
                if (sent >= 0) break;
                int errno = Marshal.GetLastPInvokeError();
                if (errno == EINTR) continue;
                // 阻塞套接字上的 EAGAIN 意味着 SO_SNDTIMEO（连接的写超时）到期
                throw new LinuxDBusException(errno == EAGAIN
                    ? "sendmsg(SCM_RIGHTS) timed out."
                    : $"sendmsg(SCM_RIGHTS) failed with errno {errno}.");
            }
        }
        // fd 已随第一段数据送达；剩余部分（大消息时的部分写入）普通写出即可
        int offset = (int)sent;
        while (offset < bytes.Length)
            offset += socket.Send(bytes, offset, bytes.Length - offset, SocketFlags.None);
    }
}
