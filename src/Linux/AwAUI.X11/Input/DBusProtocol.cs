using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AwAUI.X11;

// 纯逻辑：D-Bus 线协议的编解码（design/10「Linux AT-SPI2」）。不引用任何原生 API，
// 因此能在任何系统上编译与单测。只支持对齐规则、基本类型、数组、结构、字典项与变体；
// 写入一律小端，读取同时接受小端与大端。

/// <summary>D-Bus 消息类型。</summary>
internal enum DBusMessageType : byte
{
    MethodCall = 1,
    MethodReturn = 2,
    Error = 3,
    Signal = 4,
}

/// <summary>D-Bus 消息标志。</summary>
[Flags]
internal enum DBusMessageFlags : byte
{
    None = 0,
    NoReplyExpected = 1,
    NoAutoStart = 2,
    AllowInteractiveAuthorization = 4,
}

/// <summary>消息头的字段编号。</summary>
internal enum DBusHeaderField : byte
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

/// <summary>协议数据不合法（长度越界、签名错误、对齐错误、未知类型码等）。</summary>
internal sealed class DBusProtocolException : Exception
{
    public DBusProtocolException(string message) : base(message) { }
}

/// <summary>远端返回的 D-Bus 错误回复。</summary>
internal sealed class DBusRemoteException : Exception
{
    public DBusRemoteException(string errorName, string message) : base(message)
    {
        ErrorName = errorName;
    }

    public string ErrorName { get; }
}

/// <summary>
/// 一个 D-Bus 值。签名是恰好一个完整类型（不含顶层多值拼接），
/// 变体的载荷、结构 / 字典项的子值、数组的元素都保存在这里。
/// </summary>
internal sealed class DBusValue
{
    static readonly DBusValue[] NoItems = new DBusValue[0];

    readonly DBusValue[] _items;

    DBusValue(string signature, object? value, DBusValue[]? items, string? elementType)
    {
        Signature = signature;
        Value = value;
        _items = items ?? NoItems;
        ElementType = elementType;
    }

    /// <summary>恰好一个完整类型的签名。</summary>
    public string Signature { get; }

    /// <summary>基本类型的装箱值；变体保存 <see cref="DBusValue"/> 载荷。</summary>
    public object? Value { get; }

    /// <summary>数组的元素类型（仅数组非空）。</summary>
    public string? ElementType { get; }

    /// <summary>数组元素、结构字段或字典项的键值。</summary>
    public IReadOnlyList<DBusValue> Items => _items;

    /// <summary>变体的载荷；非变体为 null。</summary>
    public DBusValue? VariantValue => Signature == "v" ? Value as DBusValue : null;

    public bool IsVariant => Signature == "v";

    public static DBusValue Byte(byte value) => new DBusValue("y", value, null, null);

    public static DBusValue Boolean(bool value) => new DBusValue("b", value, null, null);

    public static DBusValue Int16(short value) => new DBusValue("n", value, null, null);

    public static DBusValue UInt16(ushort value) => new DBusValue("q", value, null, null);

    public static DBusValue Int32(int value) => new DBusValue("i", value, null, null);

    public static DBusValue UInt32(uint value) => new DBusValue("u", value, null, null);

    public static DBusValue Int64(long value) => new DBusValue("x", value, null, null);

    public static DBusValue UInt64(ulong value) => new DBusValue("t", value, null, null);

    public static DBusValue Double(double value) => new DBusValue("d", value, null, null);

    public static DBusValue String(string value) => new DBusValue("s", value ?? "", null, null);

    public static DBusValue ObjectPath(string value) => new DBusValue("o", value ?? "", null, null);

    public static DBusValue SignatureValue(string value) => new DBusValue("g", value ?? "", null, null);

    /// <summary>Unix 文件描述符（本实现不发送真正的 fd，仅解码/编码值本身）。</summary>
    public static DBusValue UnixFd(uint handle) => new DBusValue("h", handle, null, null);

    public static DBusValue Variant(DBusValue payload)
    {
        if (payload is null) throw new ArgumentNullException(nameof(payload));
        DBusSignature.ParseSingle(payload.Signature);
        return new DBusValue("v", payload, null, null);
    }

    public static DBusValue Array(string elementType, IReadOnlyList<DBusValue> items)
    {
        if (elementType is null) throw new ArgumentNullException(nameof(elementType));
        DBusSignature.ParseArrayElement(elementType);
        var array = new DBusValue[items.Count];
        for (int i = 0; i < array.Length; i++)
        {
            var item = items[i] ?? throw new ArgumentException("Array item is null.", nameof(items));
            if (!string.Equals(item.Signature, elementType, StringComparison.Ordinal))
                throw new ArgumentException($"Array item {i} has signature '{item.Signature}', expected '{elementType}'.");
            array[i] = item;
        }
        return new DBusValue("a" + elementType, null, array, elementType);
    }

    public static DBusValue EmptyArray(string elementType) => Array(elementType, NoItems);

    public static DBusValue Struct(params DBusValue[] items)
    {
        if (items is null || items.Length == 0)
            throw new ArgumentException("A struct needs at least one field.", nameof(items));
        var sb = new StringBuilder(items.Length + 2);
        sb.Append('(');
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i] ?? throw new ArgumentException("Struct field is null.", nameof(items));
            if (item.Signature.Length == 0) throw new ArgumentException("Struct field has an empty signature.", nameof(items));
            sb.Append(item.Signature);
        }
        sb.Append(')');
        return new DBusValue(sb.ToString(), null, (DBusValue[])items.Clone(), null);
    }

    public static DBusValue DictEntry(DBusValue key, DBusValue value)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (key.Signature.Length != 1 || !IsBasicType(key.Signature[0]))
            throw new ArgumentException("Dictionary keys must be basic types.", nameof(key));
        return new DBusValue("{" + key.Signature + value.Signature + "}", null, new[] { key, value }, null);
    }

    /// <summary>UTF-8 字符数以外的字符串内容。</summary>
    public string AsString()
    {
        if (Signature != "s" && Signature != "o" && Signature != "g")
            throw new InvalidOperationException($"Value of type '{Signature}' is not a string.");
        return (string?)Value ?? "";
    }

    public bool AsBoolean()
    {
        if (Signature != "b") throw new InvalidOperationException($"Value of type '{Signature}' is not a boolean.");
        return (bool)Value!;
    }

    public byte AsByte()
    {
        if (Signature != "y") throw new InvalidOperationException($"Value of type '{Signature}' is not a byte.");
        return (byte)Value!;
    }

    public short AsInt16()
    {
        if (Signature != "n") throw new InvalidOperationException($"Value of type '{Signature}' is not an int16.");
        return (short)Value!;
    }

    public ushort AsUInt16()
    {
        if (Signature != "q") throw new InvalidOperationException($"Value of type '{Signature}' is not a uint16.");
        return (ushort)Value!;
    }

    public int AsInt32()
    {
        if (Signature != "i") throw new InvalidOperationException($"Value of type '{Signature}' is not an int32.");
        return (int)Value!;
    }

    public uint AsUInt32()
    {
        if (Signature != "u" && Signature != "h")
            throw new InvalidOperationException($"Value of type '{Signature}' is not a uint32.");
        return (uint)Value!;
    }

    public long AsInt64()
    {
        if (Signature != "x") throw new InvalidOperationException($"Value of type '{Signature}' is not an int64.");
        return (long)Value!;
    }

    public ulong AsUInt64()
    {
        if (Signature != "t") throw new InvalidOperationException($"Value of type '{Signature}' is not a uint64.");
        return (ulong)Value!;
    }

    public double AsDouble()
    {
        if (Signature != "d") throw new InvalidOperationException($"Value of type '{Signature}' is not a double.");
        return (double)Value!;
    }

    public override string ToString() => $"{Signature}:{Value ?? (Items.Count == 0 ? "<empty>" : Items.Count + " items")}";

    static bool IsBasicType(char code) =>
        code == 'y' || code == 'b' || code == 'n' || code == 'q' || code == 'i' || code == 'u'
        || code == 'x' || code == 't' || code == 'd' || code == 's' || code == 'o' || code == 'g' || code == 'h';
}

/// <summary>D-Bus 类型签名解析与对齐规则。</summary>
internal static class DBusSignature
{
    /// <summary>一个值类型在字节流中的对齐（必为 1/2/4/8 的幂）。</summary>
    public static int Alignment(char typeCode)
    {
        switch (typeCode)
        {
            case 'y':
            case 'g':
            case 'v':
                return 1;
            case 'n':
            case 'q':
                return 2;
            case 'b':
            case 'i':
            case 'u':
            case 's':
            case 'o':
            case 'a':
            case 'h':
                return 4;
            case 'x':
            case 't':
            case 'd':
            case '(':
            case '{':
                return 8;
            default:
                throw new DBusProtocolException($"Unknown D-Bus type code '{typeCode}'.");
        }
    }

    /// <summary>从 <paramref name="index"/> 起解析一个完整类型，返回其签名并推进下标。</summary>
    public static string ParseType(string signature, ref int index)
    {
        if (signature is null) throw new ArgumentNullException(nameof(signature));
        if (index < 0 || index >= signature.Length)
            throw new DBusProtocolException("Unexpected end of D-Bus signature.");
        char code = signature[index++];
        switch (code)
        {
            case 'y':
            case 'b':
            case 'n':
            case 'q':
            case 'i':
            case 'u':
            case 'x':
            case 't':
            case 'd':
            case 'h':
            case 's':
            case 'o':
            case 'g':
            case 'v':
                return code.ToString();
            case 'a':
            {
                string element = ParseType(signature, ref index);
                return "a" + element;
            }
            case '(':
            {
                var sb = new StringBuilder();
                sb.Append('(');
                while (true)
                {
                    if (index >= signature.Length)
                        throw new DBusProtocolException("Unterminated struct in D-Bus signature.");
                    if (signature[index] == ')')
                    {
                        index++;
                        break;
                    }
                    sb.Append(ParseType(signature, ref index));
                }
                if (sb.Length == 1) throw new DBusProtocolException("Empty struct in D-Bus signature.");
                sb.Append(')');
                return sb.ToString();
            }
            case '{':
            {
                if (index >= signature.Length) throw new DBusProtocolException("Unterminated dict entry in D-Bus signature.");
                char keyCode = signature[index];
                if (!IsBasic(keyCode))
                    throw new DBusProtocolException("D-Bus dictionary keys must be basic types.");
                string key = ParseType(signature, ref index);
                string value = ParseType(signature, ref index);
                if (index >= signature.Length || signature[index] != '}')
                    throw new DBusProtocolException("Unterminated dict entry in D-Bus signature.");
                index++;
                return "{" + key + value + "}";
            }
            default:
                throw new DBusProtocolException($"Unknown D-Bus type code '{code}'.");
        }
    }

    /// <summary>解析恰好一个完整类型；带多余内容或为空时抛出。</summary>
    public static string ParseSingle(string signature)
    {
        if (signature is null) throw new ArgumentNullException(nameof(signature));
        if (signature.Length == 0) throw new DBusProtocolException("Empty D-Bus signature.");
        int index = 0;
        string type = ParseType(signature, ref index);
        if (index != signature.Length)
            throw new DBusProtocolException($"Trailing data in single D-Bus type signature '{signature}'.");
        if (type[0] == '{')
            throw new DBusProtocolException("D-Bus dict entries are only valid as array elements.");
        if (signature.Length > 255) throw new DBusProtocolException("D-Bus type signature exceeds 255 bytes.");
        return type;
    }

    /// <summary>解析数组的元素类型；允许字典项（它只能作为数组元素出现）。</summary>
    public static string ParseArrayElement(string elementType)
    {
        if (elementType is null) throw new ArgumentNullException(nameof(elementType));
        if (elementType.Length == 0) throw new DBusProtocolException("Empty D-Bus array element signature.");
        int index = 0;
        string type = ParseType(elementType, ref index);
        if (index != elementType.Length)
            throw new DBusProtocolException($"Trailing data in D-Bus array element signature '{elementType}'.");
        return type;
    }

    /// <summary>把顶层多值签名拆成完整类型列表（如 <c>"sia{sv}"</c>）。</summary>
    public static IReadOnlyList<string> ParseAll(string signature)
    {
        if (signature is null) throw new ArgumentNullException(nameof(signature));
        if (signature.Length > 255) throw new DBusProtocolException("D-Bus signature exceeds 255 bytes.");
        var result = new List<string>();
        int index = 0;
        while (index < signature.Length)
        {
            string type = ParseType(signature, ref index);
            if (type[0] == '{')
                throw new DBusProtocolException("D-Bus dict entries are only valid as array elements.");
            result.Add(type);
        }
        return result;
    }

    static bool IsBasic(char code) =>
        code == 'y' || code == 'b' || code == 'n' || code == 'q' || code == 'i' || code == 'u'
        || code == 'x' || code == 't' || code == 'd' || code == 's' || code == 'o' || code == 'g' || code == 'h';
}

/// <summary>把 D-Bus 值写入小端字节流，负责所有对齐与长度前缀。</summary>
internal sealed class DBusWriter
{
    byte[] _buffer;
    int _position;

    public DBusWriter(int capacity = 256)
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

    public void WriteByte(byte value)
    {
        Align(1);
        WriteRawByte(value);
    }

    public void WriteBoolean(bool value)
    {
        Align(4);
        WriteRawUInt32(value ? 1u : 0u);
    }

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

    public void WriteString(string value) => WriteStringLike(value ?? "", 4);

    public void WriteObjectPath(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (value.Length > 0 && value[0] != '/')
            throw new DBusProtocolException($"D-Bus object paths must start with '/': '{value}'.");
        WriteStringLike(value, 4);
    }

    public void WriteSignature(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        if (bytes.Length > 255) throw new DBusProtocolException("D-Bus signature exceeds 255 bytes.");
        DBusSignature.ParseAll(value);
        Align(1);
        WriteRawByte((byte)bytes.Length);
        Ensure(bytes.Length + 1);
        Array.Copy(bytes, 0, _buffer, _position, bytes.Length);
        _position += bytes.Length;
        WriteRawByte(0);
    }

    public void WriteValue(DBusValue value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        char code = value.Signature[0];
        switch (code)
        {
            case 'y': WriteByte(value.AsByte()); break;
            case 'b': WriteBoolean(value.AsBoolean()); break;
            case 'n': WriteInt16(value.AsInt16()); break;
            case 'q': WriteUInt16(value.AsUInt16()); break;
            case 'i': WriteInt32(value.AsInt32()); break;
            case 'u': WriteUInt32(value.AsUInt32()); break;
            case 'x': WriteInt64(value.AsInt64()); break;
            case 't': WriteUInt64(value.AsUInt64()); break;
            case 'd': WriteDouble(value.AsDouble()); break;
            case 's': WriteString(value.AsString()); break;
            case 'o': WriteObjectPath(value.AsString()); break;
            case 'g': WriteSignature(value.AsString()); break;
            case 'h': WriteUInt32(value.AsUInt32()); break;
            case 'v':
            {
                var payload = value.VariantValue ?? throw new DBusProtocolException("Variant has no payload.");
                WriteSignature(payload.Signature);
                WriteValue(payload);
                break;
            }
            case 'a': WriteArray(value); break;
            case '(': WriteStruct(value); break;
            case '{': WriteDictEntry(value); break;
            default:
                throw new DBusProtocolException($"Cannot write D-Bus type '{value.Signature}'.");
        }
    }

    public byte[] ToArray()
    {
        var result = new byte[_position];
        Array.Copy(_buffer, result, _position);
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

    void WriteStringLike(string value, int alignment)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Align(alignment);
        WriteRawUInt32((uint)bytes.Length);
        Ensure(bytes.Length + 1);
        Array.Copy(bytes, 0, _buffer, _position, bytes.Length);
        _position += bytes.Length;
        WriteRawByte(0);
    }

    void WriteArray(DBusValue value)
    {
        string? element = value.ElementType;
        if (string.IsNullOrEmpty(element))
            throw new DBusProtocolException("Array has no element type.");
        var items = value.Items;
        Align(4);
        int lengthPosition = _position;
        WriteRawUInt32(0);
        Align(DBusSignature.Alignment(element![0]));
        int contentStart = _position;
        for (int i = 0; i < items.Count; i++)
        {
            if (!string.Equals(items[i].Signature, element, StringComparison.Ordinal))
                throw new DBusProtocolException(
                    $"Array item {i} has signature '{items[i].Signature}', expected '{element}'.");
            WriteValue(items[i]);
        }
        PatchUInt32(lengthPosition, unchecked((uint)(_position - contentStart)));
    }

    void WriteStruct(DBusValue value)
    {
        Align(8);
        var items = value.Items;
        for (int i = 0; i < items.Count; i++) WriteValue(items[i]);
    }

    void WriteDictEntry(DBusValue value)
    {
        Align(8);
        var items = value.Items;
        if (items.Count != 2) throw new DBusProtocolException("A dict entry needs exactly two values.");
        WriteValue(items[0]);
        WriteValue(items[1]);
    }

    void Ensure(int extra)
    {
        if (_position + extra <= _buffer.Length) return;
        int size = _buffer.Length * 2;
        while (size < _position + extra) size *= 2;
        Array.Resize(ref _buffer, size);
    }
}

/// <summary>从字节流读取 D-Bus 值；支持小端与大端。</summary>
internal sealed class DBusReader
{
    readonly byte[] _buffer;
    readonly int _start;
    readonly int _end;
    readonly bool _bigEndian;
    int _position;

    public DBusReader(byte[] buffer, int offset, int length, bool bigEndian)
    {
        if (buffer is null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || length < 0 || offset + length > buffer.Length)
            throw new ArgumentOutOfRangeException(nameof(length));
        _buffer = buffer;
        _start = offset;
        _end = offset + length;
        _bigEndian = bigEndian;
    }

    /// <summary>相对数据块起点的位置。</summary>
    public int Position => _position;

    public int Length => _end - _start;

    public void Align(int alignment)
    {
        while ((_position & (alignment - 1)) != 0)
        {
            if (_position >= Length) throw new DBusProtocolException("Alignment padding runs past the end of the message.");
            _position++;
        }
    }

    public byte ReadRawByte()
    {
        if (_position >= Length) throw new DBusProtocolException("Unexpected end of D-Bus message.");
        return _buffer[_start + _position++];
    }

    public uint ReadRawUInt32()
    {
        if (_position + 4 > Length) throw new DBusProtocolException("Unexpected end of D-Bus message.");
        int p = _start + _position;
        _position += 4;
        if (_bigEndian)
            return ((uint)_buffer[p] << 24) | ((uint)_buffer[p + 1] << 16) | ((uint)_buffer[p + 2] << 8) | _buffer[p + 3];
        return _buffer[p] | ((uint)_buffer[p + 1] << 8) | ((uint)_buffer[p + 2] << 16) | ((uint)_buffer[p + 3] << 24);
    }

    public ushort ReadRawUInt16()
    {
        if (_position + 2 > Length) throw new DBusProtocolException("Unexpected end of D-Bus message.");
        int p = _start + _position;
        _position += 2;
        if (_bigEndian) return (ushort)((_buffer[p] << 8) | _buffer[p + 1]);
        return (ushort)(_buffer[p] | (_buffer[p + 1] << 8));
    }

    public ulong ReadRawUInt64()
    {
        if (_position + 8 > Length) throw new DBusProtocolException("Unexpected end of D-Bus message.");
        int p = _start + _position;
        _position += 8;
        ulong value = 0;
        if (_bigEndian)
            for (int i = 0; i < 8; i++) value = (value << 8) | _buffer[p + i];
        else
            for (int i = 7; i >= 0; i--) value = (value << 8) | _buffer[p + i];
        return value;
    }

    public DBusValue ReadValue(string signature)
    {
        string type = DBusSignature.ParseArrayElement(signature);
        return ReadTypedValue(type[0], type);
    }

    public IReadOnlyList<DBusValue> ReadAll(string signature)
    {
        var types = DBusSignature.ParseAll(signature);
        var values = new List<DBusValue>(types.Count);
        for (int i = 0; i < types.Count; i++) values.Add(ReadValue(types[i]));
        return values;
    }

    DBusValue ReadTypedValue(char code, string type)
    {
        switch (code)
        {
            case 'y':
                Align(1);
                return DBusValue.Byte(ReadRawByte());
            case 'b':
            {
                Align(4);
                uint raw = ReadRawUInt32();
                if (raw > 1) throw new DBusProtocolException($"Invalid D-Bus boolean value {raw}.");
                return DBusValue.Boolean(raw != 0);
            }
            case 'n':
                Align(2);
                return DBusValue.Int16(unchecked((short)ReadRawUInt16()));
            case 'q':
                Align(2);
                return DBusValue.UInt16(ReadRawUInt16());
            case 'i':
                Align(4);
                return DBusValue.Int32(unchecked((int)ReadRawUInt32()));
            case 'u':
                Align(4);
                return DBusValue.UInt32(ReadRawUInt32());
            case 'x':
                Align(8);
                return DBusValue.Int64(unchecked((long)ReadRawUInt64()));
            case 't':
                Align(8);
                return DBusValue.UInt64(ReadRawUInt64());
            case 'd':
                Align(8);
                return DBusValue.Double(BitConverter.Int64BitsToDouble(unchecked((long)ReadRawUInt64())));
            case 's':
                return DBusValue.String(ReadStringLike(4));
            case 'o':
                return DBusValue.ObjectPath(ReadStringLike(4));
            case 'g':
                return DBusValue.SignatureValue(ReadSignatureString());
            case 'h':
                Align(4);
                return DBusValue.UnixFd(ReadRawUInt32());
            case 'v':
            {
                string payloadType = ReadSignatureString();
                if (payloadType.Length == 0) throw new DBusProtocolException("Variant has an empty signature.");
                var payload = ReadValue(payloadType);
                return DBusValue.Variant(payload);
            }
            case 'a':
                return ReadArray(type.Substring(1));
            case '(':
                return ReadStruct(type);
            case '{':
                return ReadDictEntry(type);
            default:
                throw new DBusProtocolException($"Cannot read D-Bus type '{type}'.");
        }
    }

    string ReadStringLike(int alignment)
    {
        Align(alignment);
        uint length = ReadRawUInt32();
        if (length > (uint)Length || _position + (int)length + 1 > Length)
            throw new DBusProtocolException("D-Bus string runs past the end of the message.");
        string value = Encoding.UTF8.GetString(_buffer, _start + _position, (int)length);
        _position += (int)length;
        if (ReadRawByte() != 0) throw new DBusProtocolException("D-Bus string is not nul terminated.");
        return value;
    }

    string ReadSignatureString()
    {
        Align(1);
        int length = ReadRawByte();
        if (_position + length + 1 > Length)
            throw new DBusProtocolException("D-Bus signature runs past the end of the message.");
        string value = Encoding.ASCII.GetString(_buffer, _start + _position, length);
        _position += length;
        if (ReadRawByte() != 0) throw new DBusProtocolException("D-Bus signature is not nul terminated.");
        return value;
    }

    DBusValue ReadArray(string elementType)
    {
        Align(4);
        uint length = ReadRawUInt32();
        if (length > (uint)Length) throw new DBusProtocolException("D-Bus array runs past the end of the message.");
        Align(DBusSignature.Alignment(elementType[0]));
        int end = _position + (int)length;
        if (end > Length) throw new DBusProtocolException("D-Bus array runs past the end of the message.");
        var items = new List<DBusValue>();
        while (_position < end) items.Add(ReadValue(elementType));
        if (_position != end) throw new DBusProtocolException("D-Bus array length does not match its elements.");
        return DBusValue.Array(elementType, items);
    }

    DBusValue ReadStruct(string type)
    {
        Align(8);
        string inner = type.Substring(1, type.Length - 2);
        var types = DBusSignature.ParseAll(inner);
        var items = new DBusValue[types.Count];
        for (int i = 0; i < types.Count; i++) items[i] = ReadValue(types[i]);
        return DBusValue.Struct(items);
    }

    DBusValue ReadDictEntry(string type)
    {
        Align(8);
        string inner = type.Substring(1, type.Length - 2);
        var types = DBusSignature.ParseAll(inner);
        if (types.Count != 2) throw new DBusProtocolException("A dict entry needs exactly two types.");
        var key = ReadValue(types[0]);
        var value = ReadValue(types[1]);
        return DBusValue.DictEntry(key, value);
    }
}

/// <summary>一条完整的 D-Bus 消息。</summary>
internal sealed class DBusMessage
{
    public DBusMessageType Type { get; set; }
    public DBusMessageFlags Flags { get; set; }
    public uint Serial { get; set; }
    public string? Path { get; set; }
    public string? Interface { get; set; }
    public string? Member { get; set; }
    public string? ErrorName { get; set; }
    public string? Destination { get; set; }
    public string? Sender { get; set; }
    public string? Signature { get; set; }
    public uint ReplySerial { get; set; }
    public bool HasReplySerial { get; set; }
    public uint UnixFds { get; set; }
    public List<DBusValue> Body { get; } = new List<DBusValue>();

    public static DBusMessage MethodCall(string destination, string path, string iface, string member,
        params DBusValue[] body)
    {
        var message = new DBusMessage
        {
            Type = DBusMessageType.MethodCall,
            Destination = destination,
            Path = path,
            Interface = iface,
            Member = member,
        };
        if (body is not null) message.Body.AddRange(body);
        return message;
    }

    public static DBusMessage Signal(string path, string iface, string member, params DBusValue[] body)
    {
        var message = new DBusMessage
        {
            Type = DBusMessageType.Signal,
            Path = path,
            Interface = iface,
            Member = member,
        };
        if (body is not null) message.Body.AddRange(body);
        return message;
    }

    public static DBusMessage MethodReturn(uint replySerial, params DBusValue[] body)
    {
        var message = new DBusMessage
        {
            Type = DBusMessageType.MethodReturn,
            HasReplySerial = true,
            ReplySerial = replySerial,
        };
        if (body is not null) message.Body.AddRange(body);
        return message;
    }

    public static DBusMessage Error(uint replySerial, string errorName, string text)
    {
        var message = new DBusMessage
        {
            Type = DBusMessageType.Error,
            HasReplySerial = true,
            ReplySerial = replySerial,
            ErrorName = errorName,
        };
        if (!string.IsNullOrEmpty(text)) message.Body.Add(DBusValue.String(text!));
        return message;
    }

    /// <summary>body 各值签名的拼接，消息头里的 SIGNATURE 字段。</summary>
    public string ComputeSignature()
    {
        if (Signature is string explicitSignature) return explicitSignature;
        var sb = new StringBuilder();
        for (int i = 0; i < Body.Count; i++) sb.Append(Body[i].Signature);
        return sb.ToString();
    }
}

/// <summary>消息头的编码与解码。</summary>
internal static class DBusMessageCodec
{
    const int FixedHeaderSize = 16;
    const int MaxMessageSize = 128 * 1024 * 1024;

    public static byte[] Encode(DBusMessage message)
    {
        if (message is null) throw new ArgumentNullException(nameof(message));
        string bodySignature = message.ComputeSignature();
        var bodyTypes = DBusSignature.ParseAll(bodySignature);
        if (bodyTypes.Count != message.Body.Count)
            throw new DBusProtocolException(
                $"Body signature '{bodySignature}' describes {bodyTypes.Count} values but body has {message.Body.Count}.");
        for (int i = 0; i < bodyTypes.Count; i++)
        {
            if (!string.Equals(bodyTypes[i], message.Body[i].Signature, StringComparison.Ordinal))
                throw new DBusProtocolException(
                    $"Body value {i} has signature '{message.Body[i].Signature}', signature says '{bodyTypes[i]}'.");
        }

        var writer = new DBusWriter();
        writer.WriteRawByte((byte)'l');             // 小端
        writer.WriteRawByte((byte)message.Type);
        writer.WriteRawByte((byte)message.Flags);
        writer.WriteRawByte(1);                     // 协议版本
        int bodyLengthPosition = writer.Position;
        writer.WriteRawUInt32(0);
        writer.WriteRawUInt32(message.Serial);
        int fieldsLengthPosition = writer.Position;
        writer.WriteRawUInt32(0);

        writer.Align(8);
        int fieldsStart = writer.Position;
        WriteHeaderField(writer, DBusHeaderField.Path, message.Path is null ? null : DBusValue.ObjectPath(message.Path));
        WriteHeaderField(writer, DBusHeaderField.Interface, message.Interface is null ? null : DBusValue.String(message.Interface));
        WriteHeaderField(writer, DBusHeaderField.Member, message.Member is null ? null : DBusValue.String(message.Member));
        WriteHeaderField(writer, DBusHeaderField.ErrorName, message.ErrorName is null ? null : DBusValue.String(message.ErrorName));
        WriteHeaderField(writer, DBusHeaderField.ReplySerial,
            message.HasReplySerial ? DBusValue.UInt32(message.ReplySerial) : null);
        WriteHeaderField(writer, DBusHeaderField.Destination, message.Destination is null ? null : DBusValue.String(message.Destination));
        WriteHeaderField(writer, DBusHeaderField.Sender, message.Sender is null ? null : DBusValue.String(message.Sender));
        WriteHeaderField(writer, DBusHeaderField.Signature,
            bodySignature.Length == 0 ? null : DBusValue.SignatureValue(bodySignature));
        WriteHeaderField(writer, DBusHeaderField.UnixFds,
            message.UnixFds == 0 ? null : DBusValue.UInt32(message.UnixFds));

        int fieldsEnd = writer.Position;
        writer.Align(8);
        int bodyStart = writer.Position;
        for (int i = 0; i < message.Body.Count; i++) writer.WriteValue(message.Body[i]);
        int bodyEnd = writer.Position;

        writer.PatchUInt32(fieldsLengthPosition, unchecked((uint)(fieldsEnd - fieldsStart)));
        writer.PatchUInt32(bodyLengthPosition, unchecked((uint)(bodyEnd - bodyStart)));
        return writer.ToArray();
    }

    public static DBusMessage Decode(byte[] data) => Decode(data, 0, data?.Length ?? 0);

    public static DBusMessage Decode(byte[] data, int offset, int length)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (offset < 0 || length < FixedHeaderSize || offset + length > data.Length)
            throw new DBusProtocolException("D-Bus message is shorter than its fixed header.");

        byte endianness = data[offset];
        bool bigEndian;
        if (endianness == (byte)'l') bigEndian = false;
        else if (endianness == (byte)'B') bigEndian = true;
        else throw new DBusProtocolException($"Invalid D-Bus endianness byte 0x{endianness:x2}.");

        uint bodyLength = ReadUInt32(data, offset + 4, bigEndian);
        uint serial = ReadUInt32(data, offset + 8, bigEndian);
        uint fieldsLength = ReadUInt32(data, offset + 12, bigEndian);
        if (bodyLength > MaxMessageSize || fieldsLength > MaxMessageSize)
            throw new DBusProtocolException("D-Bus message exceeds the size limit.");

        int fieldsStart = FixedHeaderSize;
        long fieldsEndLong = (long)fieldsStart + fieldsLength;
        if (fieldsEndLong > length) throw new DBusProtocolException("D-Bus header fields run past the end of the message.");
        int bodyStart = Align8((int)fieldsEndLong);
        long totalLong = (long)bodyStart + bodyLength;
        if (totalLong > length) throw new DBusProtocolException("D-Bus body runs past the end of the message.");

        var message = new DBusMessage
        {
            Serial = serial,
        };
        byte type = data[offset + 1];
        if (type < 1 || type > 4) throw new DBusProtocolException($"Invalid D-Bus message type {type}.");
        message.Type = (DBusMessageType)type;
        message.Flags = (DBusMessageFlags)data[offset + 2];
        if (data[offset + 3] != 1)
            throw new DBusProtocolException($"Unsupported D-Bus protocol version {data[offset + 3]}.");

        var fieldsReader = new DBusReader(data, offset + fieldsStart, (int)fieldsLength, bigEndian);
        while (fieldsReader.Position < fieldsReader.Length)
        {
            fieldsReader.Align(8);
            if (fieldsReader.Position >= fieldsReader.Length) break;
            byte code = fieldsReader.ReadRawByte();
            var variant = fieldsReader.ReadValue("v");
            var payload = variant.VariantValue
                ?? throw new DBusProtocolException("D-Bus header field has no variant payload.");
            ApplyField(message, code, payload);
        }
        if (fieldsReader.Position != fieldsReader.Length)
            throw new DBusProtocolException("D-Bus header field array length is inconsistent.");

        string signature = message.Signature ?? "";
        if (signature.Length > 0)
        {
            var bodyReader = new DBusReader(data, offset + bodyStart, (int)bodyLength, bigEndian);
            var values = bodyReader.ReadAll(signature);
            message.Body.AddRange(values);
            if (bodyReader.Position != bodyReader.Length)
                throw new DBusProtocolException("D-Bus body length does not match its signature.");
        }
        else if (bodyLength != 0)
        {
            throw new DBusProtocolException("D-Bus message has a body but no signature.");
        }
        return message;
    }

    /// <summary>
    /// 由固定头（16 字节）计算整条消息的字节数。传输层先读 16 字节，再读余下部分。
    /// </summary>
    public static int GetTotalLength(byte[] header)
    {
        if (header is null) throw new ArgumentNullException(nameof(header));
        if (header.Length < FixedHeaderSize) throw new DBusProtocolException("D-Bus header is shorter than 16 bytes.");
        byte endianness = header[0];
        bool bigEndian;
        if (endianness == (byte)'l') bigEndian = false;
        else if (endianness == (byte)'B') bigEndian = true;
        else throw new DBusProtocolException($"Invalid D-Bus endianness byte 0x{endianness:x2}.");
        uint bodyLength = ReadUInt32(header, 4, bigEndian);
        uint fieldsLength = ReadUInt32(header, 12, bigEndian);
        if (bodyLength > MaxMessageSize || fieldsLength > MaxMessageSize)
            throw new DBusProtocolException("D-Bus message exceeds the size limit.");
        long total = Align8((long)FixedHeaderSize + fieldsLength) + bodyLength;
        if (total < FixedHeaderSize || total > MaxMessageSize)
            throw new DBusProtocolException("D-Bus message has an invalid total length.");
        return (int)total;
    }

    static void WriteHeaderField(DBusWriter writer, DBusHeaderField field, DBusValue? value)
    {
        if (value is null) return;
        writer.Align(8);
        writer.WriteRawByte((byte)field);
        writer.WriteSignature(value.Signature);
        writer.WriteValue(value);
    }

    static void ApplyField(DBusMessage message, byte code, DBusValue payload)
    {
        switch ((DBusHeaderField)code)
        {
            case DBusHeaderField.Path:
                message.Path = payload.AsString();
                break;
            case DBusHeaderField.Interface:
                message.Interface = payload.AsString();
                break;
            case DBusHeaderField.Member:
                message.Member = payload.AsString();
                break;
            case DBusHeaderField.ErrorName:
                message.ErrorName = payload.AsString();
                break;
            case DBusHeaderField.ReplySerial:
                message.ReplySerial = payload.AsUInt32();
                message.HasReplySerial = true;
                break;
            case DBusHeaderField.Destination:
                message.Destination = payload.AsString();
                break;
            case DBusHeaderField.Sender:
                message.Sender = payload.AsString();
                break;
            case DBusHeaderField.Signature:
                message.Signature = payload.AsString();
                break;
            case DBusHeaderField.UnixFds:
                message.UnixFds = payload.AsUInt32();
                break;
            default:
                // 未知头字段按规范忽略
                break;
        }
    }

    static uint ReadUInt32(byte[] data, int position, bool bigEndian)
    {
        if (bigEndian)
            return ((uint)data[position] << 24) | ((uint)data[position + 1] << 16)
                | ((uint)data[position + 2] << 8) | data[position + 3];
        return data[position] | ((uint)data[position + 1] << 8)
            | ((uint)data[position + 2] << 16) | ((uint)data[position + 3] << 24);
    }

    static int Align8(long value) => (int)((value + 7) & ~7L);
}

/// <summary>从流中读取完整消息（供客户端与假总线共用）。</summary>
internal static class DBusMessageStream
{
    public static DBusMessage Read(Stream stream)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        var header = new byte[16];
        ReadExactly(stream, header, 0, 16);
        int total = DBusMessageCodec.GetTotalLength(header);
        if (total == 16) return DBusMessageCodec.Decode(header, 0, 16);
        var buffer = new byte[total];
        Array.Copy(header, buffer, 16);
        ReadExactly(stream, buffer, 16, total - 16);
        return DBusMessageCodec.Decode(buffer, 0, total);
    }

    public static void ReadExactly(Stream stream, byte[] buffer, int offset, int count)
    {
        while (count > 0)
        {
            int read = stream.Read(buffer, offset, count);
            if (read <= 0) throw new EndOfStreamException("The D-Bus connection was closed.");
            offset += read;
            count -= read;
        }
    }
}
