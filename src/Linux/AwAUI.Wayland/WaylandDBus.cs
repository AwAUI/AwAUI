using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

/// <summary>D-Bus message types per D-Bus wire specification.</summary>
internal enum WaylandDBusMessageType : byte
{
    MethodCall = 1,
    MethodReturn = 2,
    Error = 3,
    Signal = 4,
}

[Flags]
internal enum WaylandDBusMessageFlags : byte
{
    None = 0,
    NoReplyExpected = 1,
    NoAutoStart = 2,
}

internal enum WaylandDBusHeaderField : byte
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

internal sealed class WaylandDBusException : Exception
{
    public WaylandDBusException(string message) : base(message) { }
}

internal sealed class WaylandDBusRemoteException : Exception
{
    public WaylandDBusRemoteException(string errorName, string message) : base(message)
    {
        ErrorName = errorName;
    }

    public string ErrorName { get; }
}

/// <summary>A typed D-Bus wire value (basic type, variant, array, struct, or dict entry).</summary>
internal sealed class WaylandDBusValue
{
    static readonly WaylandDBusValue[] NoItems = System.Array.Empty<WaylandDBusValue>();

    readonly WaylandDBusValue[] _items;
    readonly byte[]? _rawBytes;

    WaylandDBusValue(string signature, object? value, WaylandDBusValue[]? items, string? elementType, byte[]? rawBytes = null)
    {
        Signature = signature;
        Value = value;
        _items = items ?? NoItems;
        ElementType = elementType;
        _rawBytes = rawBytes;
    }

    public string Signature { get; }
    public object? Value { get; }
    public string? ElementType { get; }
    public IReadOnlyList<WaylandDBusValue> Items => _items;
    public byte[]? RawBytes => _rawBytes;
    public WaylandDBusValue? VariantValue => Signature == "v" ? Value as WaylandDBusValue : null;

    public static WaylandDBusValue Byte(byte value) => new("y", value, null, null);
    public static WaylandDBusValue Boolean(bool value) => new("b", value, null, null);
    public static WaylandDBusValue Int16(short value) => new("n", value, null, null);
    public static WaylandDBusValue UInt16(ushort value) => new("q", value, null, null);
    public static WaylandDBusValue Int32(int value) => new("i", value, null, null);
    public static WaylandDBusValue UInt32(uint value) => new("u", value, null, null);
    public static WaylandDBusValue Int64(long value) => new("x", value, null, null);
    public static WaylandDBusValue UInt64(ulong value) => new("t", value, null, null);
    public static WaylandDBusValue Double(double value) => new("d", value, null, null);
    public static WaylandDBusValue String(string value) => new("s", value ?? "", null, null);
    public static WaylandDBusValue ObjectPath(string value) => new("o", value ?? "", null, null);
    public static WaylandDBusValue SignatureValue(string value) => new("g", value ?? "", null, null);
    public static WaylandDBusValue UnixFd(uint handle) => new("h", handle, null, null);

    public static WaylandDBusValue ByteArray(byte[] bytes)
    {
        if (bytes is null) throw new ArgumentNullException(nameof(bytes));
        return new WaylandDBusValue("ay", null, null, "y", bytes);
    }

    public static WaylandDBusValue Variant(WaylandDBusValue payload)
    {
        if (payload is null) throw new ArgumentNullException(nameof(payload));
        WaylandDBusSignature.ParseSingle(payload.Signature);
        return new WaylandDBusValue("v", payload, null, null);
    }

    public static WaylandDBusValue Array(string elementType, IReadOnlyList<WaylandDBusValue> items)
    {
        if (elementType is null) throw new ArgumentNullException(nameof(elementType));
        WaylandDBusSignature.ParseArrayElement(elementType);
        var arr = new WaylandDBusValue[items.Count];
        for (int i = 0; i < arr.Length; i++)
        {
            var item = items[i] ?? throw new ArgumentException("Array item is null.", nameof(items));
            if (!string.Equals(item.Signature, elementType, StringComparison.Ordinal))
                throw new ArgumentException($"Array item {i} has signature '{item.Signature}', expected '{elementType}'.");
            arr[i] = item;
        }
        return new WaylandDBusValue("a" + elementType, null, arr, elementType);
    }

    public static WaylandDBusValue EmptyArray(string elementType) => Array(elementType, NoItems);

    public static WaylandDBusValue Struct(params WaylandDBusValue[] items)
    {
        if (items is null || items.Length == 0)
            throw new ArgumentException("A struct requires at least one field.", nameof(items));
        var sb = new StringBuilder(items.Length + 2);
        sb.Append('(');
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i] ?? throw new ArgumentException("Struct field is null.", nameof(items));
            sb.Append(item.Signature);
        }
        sb.Append(')');
        return new WaylandDBusValue(sb.ToString(), null, (WaylandDBusValue[])items.Clone(), null);
    }

    public static WaylandDBusValue DictEntry(WaylandDBusValue key, WaylandDBusValue value)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (key.Signature.Length != 1 || !WaylandDBusSignature.IsBasic(key.Signature[0]))
            throw new ArgumentException("Dictionary keys must be basic types.", nameof(key));
        return new WaylandDBusValue("{" + key.Signature + value.Signature + "}", null, new[] { key, value }, null);
    }

    public string AsString()
    {
        if (Signature != "s" && Signature != "o" && Signature != "g")
            throw new InvalidOperationException($"Value '{Signature}' is not a string.");
        return (string?)Value ?? "";
    }

    public bool AsBoolean() => Signature == "b" ? (bool)Value! : throw new InvalidOperationException($"Value '{Signature}' is not a boolean.");
    public byte AsByte() => Signature == "y" ? (byte)Value! : throw new InvalidOperationException($"Value '{Signature}' is not a byte.");
    public short AsInt16() => Signature == "n" ? (short)Value! : throw new InvalidOperationException($"Value '{Signature}' is not an int16.");
    public ushort AsUInt16() => Signature == "q" ? (ushort)Value! : throw new InvalidOperationException($"Value '{Signature}' is not a uint16.");
    public int AsInt32() => Signature == "i" ? (int)Value! : throw new InvalidOperationException($"Value '{Signature}' is not an int32.");
    public uint AsUInt32() => Signature == "u" || Signature == "h" ? (uint)Value! : throw new InvalidOperationException($"Value '{Signature}' is not a uint32.");
    public long AsInt64() => Signature == "x" ? (long)Value! : throw new InvalidOperationException($"Value '{Signature}' is not an int64.");
    public ulong AsUInt64() => Signature == "t" ? (ulong)Value! : throw new InvalidOperationException($"Value '{Signature}' is not a uint64.");
    public double AsDouble() => Signature == "d" ? (double)Value! : throw new InvalidOperationException($"Value '{Signature}' is not a double.");
}

internal static class WaylandDBusSignature
{
    public static bool IsBasic(char code) =>
        code == 'y' || code == 'b' || code == 'n' || code == 'q' || code == 'i' || code == 'u'
        || code == 'x' || code == 't' || code == 'd' || code == 's' || code == 'o' || code == 'g' || code == 'h';

    public static int Alignment(char typeCode) => typeCode switch
    {
        'y' or 'g' or 'v' => 1,
        'n' or 'q' => 2,
        'b' or 'i' or 'u' or 's' or 'o' or 'a' or 'h' => 4,
        'x' or 't' or 'd' or '(' or '{' => 8,
        _ => throw new WaylandDBusException($"Unknown D-Bus type code '{typeCode}'."),
    };

    public static string ParseType(string signature, ref int index)
    {
        if (signature is null) throw new ArgumentNullException(nameof(signature));
        if (index < 0 || index >= signature.Length)
            throw new WaylandDBusException("Unexpected end of D-Bus signature.");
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
                    if (index >= signature.Length) throw new WaylandDBusException("Unterminated struct.");
                    if (signature[index] == ')') { index++; break; }
                    sb.Append(ParseType(signature, ref index));
                }
                if (sb.Length == 1) throw new WaylandDBusException("Empty struct.");
                sb.Append(')');
                return sb.ToString();
            }
            case '{':
            {
                if (index >= signature.Length || !IsBasic(signature[index]))
                    throw new WaylandDBusException("Invalid dict key.");
                string key = ParseType(signature, ref index);
                string val = ParseType(signature, ref index);
                if (index >= signature.Length || signature[index] != '}')
                    throw new WaylandDBusException("Unterminated dict entry.");
                index++;
                return "{" + key + val + "}";
            }
            default:
                throw new WaylandDBusException($"Unknown D-Bus type code '{code}'.");
        }
    }

    public static string ParseSingle(string signature)
    {
        if (string.IsNullOrEmpty(signature)) throw new WaylandDBusException("Empty D-Bus signature.");
        int idx = 0;
        string t = ParseType(signature, ref idx);
        if (idx != signature.Length || t[0] == '{' || signature.Length > 255)
            throw new WaylandDBusException($"Invalid single D-Bus signature '{signature}'.");
        return t;
    }

    public static string ParseArrayElement(string elementType)
    {
        if (string.IsNullOrEmpty(elementType)) throw new WaylandDBusException("Empty array element signature.");
        int idx = 0;
        string t = ParseType(elementType, ref idx);
        if (idx != elementType.Length)
            throw new WaylandDBusException($"Trailing data in array element signature '{elementType}'.");
        return t;
    }

    public static IReadOnlyList<string> ParseAll(string signature)
    {
        if (signature is null) throw new ArgumentNullException(nameof(signature));
        if (signature.Length > 255) throw new WaylandDBusException("D-Bus signature exceeds 255 bytes.");
        var result = new List<string>();
        int idx = 0;
        while (idx < signature.Length)
        {
            string t = ParseType(signature, ref idx);
            if (t[0] == '{') throw new WaylandDBusException("Dict entry outside array.");
            result.Add(t);
        }
        return result;
    }
}

internal sealed class WaylandDBusMessage
{
    public WaylandDBusMessageType Type { get; set; }
    public WaylandDBusMessageFlags Flags { get; set; }
    public uint Serial { get; set; }
    public string? Path { get; set; }
    public string? Interface { get; set; }
    public string? Member { get; set; }
    public string? ErrorName { get; set; }
    public uint ReplySerial { get; set; }
    public bool HasReplySerial { get; set; }
    public string? Destination { get; set; }
    public string? Sender { get; set; }
    public IReadOnlyList<WaylandDBusValue> Body { get; set; } = Array.Empty<WaylandDBusValue>();

    public string BodySignature
    {
        get
        {
            if (Body.Count == 0) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < Body.Count; i++) sb.Append(Body[i].Signature);
            return sb.ToString();
        }
    }

    public static WaylandDBusMessage MethodCall(string? destination, string path, string? iface, string member, params WaylandDBusValue[] body) =>
        new()
        {
            Type = WaylandDBusMessageType.MethodCall,
            Destination = destination,
            Path = path,
            Interface = iface,
            Member = member,
            Body = body ?? Array.Empty<WaylandDBusValue>(),
        };

    public static WaylandDBusMessage MethodReturn(uint replySerial, params WaylandDBusValue[] body) =>
        new()
        {
            Type = WaylandDBusMessageType.MethodReturn,
            ReplySerial = replySerial,
            HasReplySerial = true,
            Body = body ?? Array.Empty<WaylandDBusValue>(),
        };

    public static WaylandDBusMessage Error(uint replySerial, string errorName, string message) =>
        new()
        {
            Type = WaylandDBusMessageType.Error,
            ReplySerial = replySerial,
            HasReplySerial = true,
            ErrorName = errorName,
            Body = string.IsNullOrEmpty(message) ? Array.Empty<WaylandDBusValue>() : new[] { WaylandDBusValue.String(message) },
        };

    public static WaylandDBusMessage Signal(string path, string iface, string member, params WaylandDBusValue[] body) =>
        new()
        {
            Type = WaylandDBusMessageType.Signal,
            Path = path,
            Interface = iface,
            Member = member,
            Body = body ?? Array.Empty<WaylandDBusValue>(),
        };
}

internal sealed class WaylandDBusWriter
{
    byte[] _buffer;
    int _position;

    public WaylandDBusWriter(int capacity = 256) => _buffer = new byte[Math.Max(16, capacity)];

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

    public void WriteUInt16(ushort value)
    {
        Align(2);
        Ensure(2);
        _buffer[_position++] = (byte)value;
        _buffer[_position++] = (byte)(value >> 8);
    }

    public void WriteUInt32(uint value)
    {
        Align(4);
        WriteRawUInt32(value);
    }

    public void WriteUInt64(ulong value)
    {
        Align(8);
        Ensure(8);
        for (int i = 0; i < 8; i++) _buffer[_position++] = (byte)(value >> (8 * i));
    }

    public void WriteString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? "");
        Align(4);
        WriteRawUInt32((uint)bytes.Length);
        Ensure(bytes.Length + 1);
        Buffer.BlockCopy(bytes, 0, _buffer, _position, bytes.Length);
        _position += bytes.Length;
        WriteRawByte(0);
    }

    public void WriteSignature(string value)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(value ?? "");
        if (bytes.Length > 255) throw new WaylandDBusException("D-Bus signature exceeds 255 bytes.");
        WaylandDBusSignature.ParseAll(value ?? "");
        Align(1);
        WriteRawByte((byte)bytes.Length);
        Ensure(bytes.Length + 1);
        Buffer.BlockCopy(bytes, 0, _buffer, _position, bytes.Length);
        _position += bytes.Length;
        WriteRawByte(0);
    }

    public void WriteValue(WaylandDBusValue value)
    {
        char code = value.Signature[0];
        switch (code)
        {
            case 'y': Align(1); WriteRawByte(value.AsByte()); break;
            case 'b': WriteUInt32(value.AsBoolean() ? 1u : 0u); break;
            case 'n': WriteUInt16(unchecked((ushort)value.AsInt16())); break;
            case 'q': WriteUInt16(value.AsUInt16()); break;
            case 'i': WriteUInt32(unchecked((uint)value.AsInt32())); break;
            case 'u': WriteUInt32(value.AsUInt32()); break;
            case 'h': WriteUInt32(value.AsUInt32()); break;
            case 'x': WriteUInt64(unchecked((ulong)value.AsInt64())); break;
            case 't': WriteUInt64(value.AsUInt64()); break;
            case 'd': WriteUInt64(unchecked((ulong)BitConverter.DoubleToInt64Bits(value.AsDouble()))); break;
            case 's': WriteString(value.AsString()); break;
            case 'o': WriteString(value.AsString()); break;
            case 'g': WriteSignature(value.AsString()); break;
            case 'v':
            {
                var payload = value.VariantValue ?? throw new WaylandDBusException("Variant has no payload.");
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
                Align(8);
                WriteValue(value.Items[0]);
                WriteValue(value.Items[1]);
                break;
            default:
                throw new WaylandDBusException($"Unsupported D-Bus type '{value.Signature}'.");
        }
    }

    void WriteArray(WaylandDBusValue value)
    {
        if (value.RawBytes is byte[] raw)
        {
            Align(4);
            WriteRawUInt32((uint)raw.Length);
            Ensure(raw.Length);
            Buffer.BlockCopy(raw, 0, _buffer, _position, raw.Length);
            _position += raw.Length;
            return;
        }

        string element = value.ElementType ?? throw new WaylandDBusException("Array missing element type.");
        Align(4);
        int lengthPos = _position;
        WriteRawUInt32(0);
        Align(WaylandDBusSignature.Alignment(element[0]));
        int contentStart = _position;
        for (int i = 0; i < value.Items.Count; i++) WriteValue(value.Items[i]);
        PatchUInt32(lengthPos, unchecked((uint)(_position - contentStart)));
    }

    public void PatchUInt32(int pos, uint value)
    {
        _buffer[pos] = (byte)value;
        _buffer[pos + 1] = (byte)(value >> 8);
        _buffer[pos + 2] = (byte)(value >> 16);
        _buffer[pos + 3] = (byte)(value >> 24);
    }

    public byte[] ToArray()
    {
        var result = new byte[_position];
        Buffer.BlockCopy(_buffer, 0, result, 0, _position);
        return result;
    }

    void Ensure(int extra)
    {
        if (_position + extra <= _buffer.Length) return;
        int size = _buffer.Length * 2;
        while (size < _position + extra) size *= 2;
        Array.Resize(ref _buffer, size);
    }
}

internal sealed class WaylandDBusReader
{
    readonly byte[] _buffer;
    readonly int _start;
    readonly int _length;
    readonly bool _bigEndian;
    int _position;

    public WaylandDBusReader(byte[] buffer, int offset, int length, bool bigEndian)
    {
        _buffer = buffer;
        _start = offset;
        _length = length;
        _bigEndian = bigEndian;
    }

    public int Position => _position;

    public void Align(int alignment)
    {
        while ((_position & (alignment - 1)) != 0)
        {
            if (_position >= _length) throw new WaylandDBusException("Alignment past end.");
            _position++;
        }
    }

    public byte ReadRawByte()
    {
        if (_position >= _length) throw new WaylandDBusException("Unexpected end of D-Bus message.");
        return _buffer[_start + _position++];
    }

    public ushort ReadRawUInt16()
    {
        if (_position + 2 > _length) throw new WaylandDBusException("Unexpected end of D-Bus message.");
        int p = _start + _position;
        _position += 2;
        return _bigEndian ? (ushort)((_buffer[p] << 8) | _buffer[p + 1]) : (ushort)(_buffer[p] | (_buffer[p + 1] << 8));
    }

    public uint ReadRawUInt32()
    {
        if (_position + 4 > _length) throw new WaylandDBusException("Unexpected end of D-Bus message.");
        int p = _start + _position;
        _position += 4;
        if (_bigEndian)
            return ((uint)_buffer[p] << 24) | ((uint)_buffer[p + 1] << 16) | ((uint)_buffer[p + 2] << 8) | _buffer[p + 3];
        return _buffer[p] | ((uint)_buffer[p + 1] << 8) | ((uint)_buffer[p + 2] << 16) | ((uint)_buffer[p + 3] << 24);
    }

    public ulong ReadRawUInt64()
    {
        if (_position + 8 > _length) throw new WaylandDBusException("Unexpected end of D-Bus message.");
        int p = _start + _position;
        _position += 8;
        ulong v = 0;
        if (_bigEndian)
            for (int i = 0; i < 8; i++) v = (v << 8) | _buffer[p + i];
        else
            for (int i = 7; i >= 0; i--) v = (v << 8) | _buffer[p + i];
        return v;
    }

    public IReadOnlyList<WaylandDBusValue> ReadAll(string signature)
    {
        var types = WaylandDBusSignature.ParseAll(signature);
        var values = new List<WaylandDBusValue>(types.Count);
        for (int i = 0; i < types.Count; i++) values.Add(ReadValue(types[i]));
        return values;
    }

    public WaylandDBusValue ReadValue(string signature)
    {
        string t = WaylandDBusSignature.ParseArrayElement(signature);
        switch (t[0])
        {
            case 'y': Align(1); return WaylandDBusValue.Byte(ReadRawByte());
            case 'b':
            {
                Align(4);
                uint raw = ReadRawUInt32();
                if (raw > 1) throw new WaylandDBusException($"Invalid boolean {raw}.");
                return WaylandDBusValue.Boolean(raw != 0);
            }
            case 'n': Align(2); return WaylandDBusValue.Int16(unchecked((short)ReadRawUInt16()));
            case 'q': Align(2); return WaylandDBusValue.UInt16(ReadRawUInt16());
            case 'i': Align(4); return WaylandDBusValue.Int32(unchecked((int)ReadRawUInt32()));
            case 'u': Align(4); return WaylandDBusValue.UInt32(ReadRawUInt32());
            case 'h': Align(4); return WaylandDBusValue.UnixFd(ReadRawUInt32());
            case 'x': Align(8); return WaylandDBusValue.Int64(unchecked((long)ReadRawUInt64()));
            case 't': Align(8); return WaylandDBusValue.UInt64(ReadRawUInt64());
            case 'd': Align(8); return WaylandDBusValue.Double(BitConverter.Int64BitsToDouble(unchecked((long)ReadRawUInt64())));
            case 's': return WaylandDBusValue.String(ReadString());
            case 'o': return WaylandDBusValue.ObjectPath(ReadString());
            case 'g': return WaylandDBusValue.SignatureValue(ReadSignature());
            case 'v':
            {
                string payloadType = ReadSignature();
                return WaylandDBusValue.Variant(ReadValue(payloadType));
            }
            case 'a': return ReadArray(t.Substring(1));
            case '(':
            {
                Align(8);
                var fieldTypes = WaylandDBusSignature.ParseAll(t.Substring(1, t.Length - 2));
                var fields = new WaylandDBusValue[fieldTypes.Count];
                for (int i = 0; i < fields.Length; i++) fields[i] = ReadValue(fieldTypes[i]);
                return WaylandDBusValue.Struct(fields);
            }
            case '{':
            {
                Align(8);
                var kvTypes = WaylandDBusSignature.ParseAll(t.Substring(1, t.Length - 2));
                if (kvTypes.Count != 2) throw new WaylandDBusException("Dict entry must have 2 types.");
                return WaylandDBusValue.DictEntry(ReadValue(kvTypes[0]), ReadValue(kvTypes[1]));
            }
            default:
                throw new WaylandDBusException($"Cannot read D-Bus type '{t}'.");
        }
    }

    string ReadString()
    {
        Align(4);
        uint len = ReadRawUInt32();
        if (len > (uint)_length || _position + (int)len + 1 > _length)
            throw new WaylandDBusException("String past end of message.");
        string s = Encoding.UTF8.GetString(_buffer, _start + _position, (int)len);
        _position += (int)len;
        if (ReadRawByte() != 0) throw new WaylandDBusException("String not NUL terminated.");
        return s;
    }

    string ReadSignature()
    {
        Align(1);
        int len = ReadRawByte();
        if (_position + len + 1 > _length) throw new WaylandDBusException("Signature past end of message.");
        string s = Encoding.ASCII.GetString(_buffer, _start + _position, len);
        _position += len;
        if (ReadRawByte() != 0) throw new WaylandDBusException("Signature not NUL terminated.");
        return s;
    }

    WaylandDBusValue ReadArray(string elementType)
    {
        Align(4);
        uint len = ReadRawUInt32();
        if (len > (uint)_length) throw new WaylandDBusException("Array past end.");
        if (elementType == "y")
        {
            if (_position + (int)len > _length) throw new WaylandDBusException("Byte array past end.");
            var bytes = new byte[len];
            Buffer.BlockCopy(_buffer, _start + _position, bytes, 0, (int)len);
            _position += (int)len;
            return WaylandDBusValue.ByteArray(bytes);
        }
        Align(WaylandDBusSignature.Alignment(elementType[0]));
        int end = _position + (int)len;
        if (end > _length) throw new WaylandDBusException("Array past end.");
        var items = new List<WaylandDBusValue>();
        while (_position < end) items.Add(ReadValue(elementType));
        if (_position != end) throw new WaylandDBusException("Array length mismatch.");
        return WaylandDBusValue.Array(elementType, items);
    }
}

internal static class WaylandDBusCodec
{
    public const int MaxMessageSize = 16 * 1024 * 1024;

    public static byte[] Encode(WaylandDBusMessage message)
    {
        if (message is null) throw new ArgumentNullException(nameof(message));
        if (message.Serial == 0) throw new WaylandDBusException("D-Bus message serial must be non-zero.");

        var bodyWriter = new WaylandDBusWriter();
        for (int i = 0; i < message.Body.Count; i++)
            bodyWriter.WriteValue(message.Body[i]);
        byte[] bodyBytes = bodyWriter.ToArray();

        var fields = new List<WaylandDBusValue>(8);
        if (message.Path is not null) fields.Add(Field(WaylandDBusHeaderField.Path, WaylandDBusValue.ObjectPath(message.Path)));
        if (message.Interface is not null) fields.Add(Field(WaylandDBusHeaderField.Interface, WaylandDBusValue.String(message.Interface)));
        if (message.Member is not null) fields.Add(Field(WaylandDBusHeaderField.Member, WaylandDBusValue.String(message.Member)));
        if (message.ErrorName is not null) fields.Add(Field(WaylandDBusHeaderField.ErrorName, WaylandDBusValue.String(message.ErrorName)));
        if (message.HasReplySerial) fields.Add(Field(WaylandDBusHeaderField.ReplySerial, WaylandDBusValue.UInt32(message.ReplySerial)));
        if (message.Destination is not null) fields.Add(Field(WaylandDBusHeaderField.Destination, WaylandDBusValue.String(message.Destination)));
        if (message.Sender is not null) fields.Add(Field(WaylandDBusHeaderField.Sender, WaylandDBusValue.String(message.Sender)));
        string bodySig = message.BodySignature;
        if (bodySig.Length > 0) fields.Add(Field(WaylandDBusHeaderField.Signature, WaylandDBusValue.SignatureValue(bodySig)));

        var headerWriter = new WaylandDBusWriter(128 + bodyBytes.Length);
        headerWriter.WriteRawByte((byte)'l');
        headerWriter.WriteRawByte((byte)message.Type);
        headerWriter.WriteRawByte((byte)message.Flags);
        headerWriter.WriteRawByte(1); // protocol version
        headerWriter.WriteRawUInt32((uint)bodyBytes.Length);
        headerWriter.WriteRawUInt32(message.Serial);
        headerWriter.WriteValue(WaylandDBusValue.Array("(yv)", fields));
        headerWriter.Align(8);

        byte[] headerBytes = headerWriter.ToArray();
        var full = new byte[headerBytes.Length + bodyBytes.Length];
        Buffer.BlockCopy(headerBytes, 0, full, 0, headerBytes.Length);
        Buffer.BlockCopy(bodyBytes, 0, full, headerBytes.Length, bodyBytes.Length);
        return full;
    }

    public static WaylandDBusMessage Decode(byte[] data)
    {
        if (data is null || data.Length < 16)
            throw new WaylandDBusException("D-Bus message too short.");
        bool bigEndian = data[0] switch
        {
            (byte)'l' => false,
            (byte)'B' => true,
            _ => throw new WaylandDBusException($"Invalid D-Bus endianness byte 0x{data[0]:X2}."),
        };
        if (data[3] != 1) throw new WaylandDBusException($"Unsupported D-Bus protocol version {data[3]}.");

        var reader = new WaylandDBusReader(data, 0, data.Length, bigEndian);
        reader.ReadRawByte(); // endian
        var type = (WaylandDBusMessageType)reader.ReadRawByte();
        var flags = (WaylandDBusMessageFlags)reader.ReadRawByte();
        reader.ReadRawByte(); // version
        uint bodyLength = reader.ReadRawUInt32();
        uint serial = reader.ReadRawUInt32();
        var fieldArray = reader.ReadValue("a(yv)");
        reader.Align(8);

        if (reader.Position + (int)bodyLength > data.Length)
            throw new WaylandDBusException("D-Bus message body truncated.");

        var msg = new WaylandDBusMessage { Type = type, Flags = flags, Serial = serial };
        string bodySignature = "";
        for (int i = 0; i < fieldArray.Items.Count; i++)
        {
            var entry = fieldArray.Items[i];
            var field = (WaylandDBusHeaderField)entry.Items[0].AsByte();
            var val = entry.Items[1].VariantValue!;
            switch (field)
            {
                case WaylandDBusHeaderField.Path: msg.Path = val.AsString(); break;
                case WaylandDBusHeaderField.Interface: msg.Interface = val.AsString(); break;
                case WaylandDBusHeaderField.Member: msg.Member = val.AsString(); break;
                case WaylandDBusHeaderField.ErrorName: msg.ErrorName = val.AsString(); break;
                case WaylandDBusHeaderField.ReplySerial: msg.ReplySerial = val.AsUInt32(); msg.HasReplySerial = true; break;
                case WaylandDBusHeaderField.Destination: msg.Destination = val.AsString(); break;
                case WaylandDBusHeaderField.Sender: msg.Sender = val.AsString(); break;
                case WaylandDBusHeaderField.Signature: bodySignature = val.AsString(); break;
            }
        }

        if (bodySignature.Length > 0 && bodyLength > 0)
        {
            var bodyReader = new WaylandDBusReader(data, reader.Position, (int)bodyLength, bigEndian);
            msg.Body = bodyReader.ReadAll(bodySignature);
        }

        return msg;
    }

    public static WaylandDBusMessage ReadFromStream(Stream stream)
    {
        var fixedHeader = new byte[16];
        ReadExact(stream, fixedHeader, 0, 16);
        bool bigEndian = fixedHeader[0] switch
        {
            (byte)'l' => false,
            (byte)'B' => true,
            _ => throw new WaylandDBusException($"Invalid D-Bus endianness byte 0x{fixedHeader[0]:X2}."),
        };

        uint bodyLength = ReadUInt32(fixedHeader, 4, bigEndian);
        uint fieldsLength = ReadUInt32(fixedHeader, 12, bigEndian);
        int headerTotal = 16 + (int)fieldsLength;
        int alignedHeader = (headerTotal + 7) & ~7;
        long total = alignedHeader + (long)bodyLength;
        if (total > MaxMessageSize) throw new WaylandDBusException("D-Bus message exceeds size limit.");

        var full = new byte[total];
        Buffer.BlockCopy(fixedHeader, 0, full, 0, 16);
        int remaining = (int)total - 16;
        if (remaining > 0) ReadExact(stream, full, 16, remaining);
        return Decode(full);
    }

    static WaylandDBusValue Field(WaylandDBusHeaderField id, WaylandDBusValue value) =>
        WaylandDBusValue.Struct(WaylandDBusValue.Byte((byte)id), WaylandDBusValue.Variant(value));

    static uint ReadUInt32(byte[] buf, int offset, bool bigEndian) => bigEndian
        ? ((uint)buf[offset] << 24) | ((uint)buf[offset + 1] << 16) | ((uint)buf[offset + 2] << 8) | buf[offset + 3]
        : buf[offset] | ((uint)buf[offset + 1] << 8) | ((uint)buf[offset + 2] << 16) | ((uint)buf[offset + 3] << 24);

    static void ReadExact(Stream stream, byte[] buffer, int offset, int count)
    {
        int readTotal = 0;
        while (readTotal < count)
        {
            int n = stream.Read(buffer, offset + readTotal, count - readTotal);
            if (n <= 0) throw new EndOfStreamException("D-Bus stream closed.");
            readTotal += n;
        }
    }
}

internal sealed class WaylandDBusAddress
{
    public WaylandDBusAddress(string value, bool isAbstract, string? guid)
    {
        Value = value;
        IsAbstract = isAbstract;
        Guid = guid;
    }

    public string Value { get; }
    public bool IsAbstract { get; }
    public string? Guid { get; }
}

internal static class WaylandDBusAddressParser
{
    public static bool TryParse(string? address, out WaylandDBusAddress? result)
    {
        result = null;
        if (string.IsNullOrEmpty(address)) return false;

        string[] entries = address!.Split(';');
        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i].Trim();
            int colon = entry.IndexOf(':');
            if (colon <= 0) continue;
            if (!string.Equals(entry.Substring(0, colon), "unix", StringComparison.Ordinal)) continue;

            string? path = null;
            string? abstractName = null;
            string? guid = null;
            string[] pairs = entry.Substring(colon + 1).Split(',');
            for (int p = 0; p < pairs.Length; p++)
            {
                string pair = pairs[p].Trim();
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                string key = pair.Substring(0, eq);
                string val = PercentDecode(pair.Substring(eq + 1));
                if (string.Equals(key, "path", StringComparison.Ordinal)) path = val;
                else if (string.Equals(key, "abstract", StringComparison.Ordinal)) abstractName = val;
                else if (string.Equals(key, "guid", StringComparison.Ordinal)) guid = val;
            }

            if (!string.IsNullOrEmpty(path)) { result = new WaylandDBusAddress(path!, false, guid); return true; }
            if (!string.IsNullOrEmpty(abstractName)) { result = new WaylandDBusAddress(abstractName!, true, guid); return true; }
        }
        return false;
    }

    public static string PercentDecode(string value)
    {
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

    static bool TryHex(char c, out int v)
    {
        if (c >= '0' && c <= '9') { v = c - '0'; return true; }
        if (c >= 'a' && c <= 'f') { v = c - 'a' + 10; return true; }
        if (c >= 'A' && c <= 'F') { v = c - 'A' + 10; return true; }
        v = 0;
        return false;
    }
}

internal static class WaylandDBusAuth
{
    public static byte[] BuildExternalInitialBytes(string uid)
    {
        string cmd = "AUTH EXTERNAL " + HexEncode(uid) + "\r\n";
        byte[] cmdBytes = Encoding.ASCII.GetBytes(cmd);
        var buf = new byte[cmdBytes.Length + 1];
        Buffer.BlockCopy(cmdBytes, 0, buf, 1, cmdBytes.Length);
        return buf;
    }

    public static byte[] BuildBeginBytes() => Encoding.ASCII.GetBytes("BEGIN\r\n");

    public static string HexEncode(string value)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        var sb = new StringBuilder(bytes.Length * 2);
        for (int i = 0; i < bytes.Length; i++)
        {
            sb.Append("0123456789abcdef"[bytes[i] >> 4]);
            sb.Append("0123456789abcdef"[bytes[i] & 0xF]);
        }
        return sb.ToString();
    }

    public static bool IsOkReply(string? line)
    {
        if (string.IsNullOrEmpty(line)) return false;
        string trimmed = line!.TrimEnd('\r', '\n');
        return trimmed.StartsWith("OK", StringComparison.OrdinalIgnoreCase)
            && (trimmed.Length == 2 || trimmed[2] == ' ');
    }
}

internal static unsafe class WaylandDBusUnixSocket
{
    public static uint GetUid() => RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? getuid() : 0u;

    public static Stream? TryConnect(WaylandDBusAddress address)
    {
        if (address is null || !RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return null;
        int fd = -1;
        try
        {
            fd = socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
            if (fd < 0) fd = socket(AF_UNIX, SOCK_STREAM, 0);
            if (fd < 0) return null;

            byte[] bytes = Encoding.UTF8.GetBytes(address.Value);
            if (bytes.Length == 0 || bytes.Length > 107) { close(fd); return null; }

            var sockaddr = new byte[2 + 108];
            if (BitConverter.IsLittleEndian) { sockaddr[0] = (byte)(AF_UNIX & 0xFF); sockaddr[1] = (byte)(AF_UNIX >> 8); }
            else { sockaddr[0] = (byte)(AF_UNIX >> 8); sockaddr[1] = (byte)(AF_UNIX & 0xFF); }

            uint len;
            if (address.IsAbstract)
            {
                Buffer.BlockCopy(bytes, 0, sockaddr, 3, bytes.Length);
                len = (uint)(2 + 1 + bytes.Length);
            }
            else
            {
                Buffer.BlockCopy(bytes, 0, sockaddr, 2, bytes.Length);
                len = (uint)(2 + bytes.Length + 1);
            }

            int res;
            fixed (byte* p = sockaddr) res = connect(fd, p, len);
            if (res != 0) { close(fd); return null; }

            var stream = new WaylandUnixSocketStream(fd);
            fd = -1;
            return stream;
        }
        catch
        {
            if (fd >= 0) close(fd);
            return null;
        }
    }

    sealed class WaylandUnixSocketStream : Stream
    {
        int _fd;
        int _readTimeout = -1;
        bool _disposed;

        public WaylandUnixSocketStream(int fd) => _fd = fd;

        public override bool CanRead => !_disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => !_disposed;
        public override bool CanTimeout => true;
        public override int ReadTimeout { get => _readTimeout; set => _readTimeout = value; }
        public override int WriteTimeout { get => -1; set { } }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) return 0;
            int fd = _fd;
            if (_disposed || fd < 0) throw new ObjectDisposedException(nameof(WaylandUnixSocketStream));
            if (_readTimeout >= 0 && !Wait(fd, POLLIN, _readTimeout)) throw new TimeoutException("D-Bus read timed out.");

            while (true)
            {
                IntPtr n;
                fixed (byte* p = buffer) n = read(fd, p + offset, (UIntPtr)(uint)count);
                long len = n.ToInt64();
                if (len >= 0) return (int)len;
                int err = Marshal.GetLastWin32Error();
                if (err == EINTR || err == EAGAIN) continue;
                if (_disposed) return 0;
                throw new IOException($"D-Bus read failed (errno {err}).");
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            int fd = _fd;
            if (_disposed || fd < 0) throw new ObjectDisposedException(nameof(WaylandUnixSocketStream));
            int written = 0;
            while (written < count)
            {
                if (!Wait(fd, POLLOUT, -1)) continue;
                IntPtr n;
                fixed (byte* p = buffer) n = write(fd, p + offset + written, (UIntPtr)(uint)(count - written));
                long len = n.ToInt64();
                if (len > 0) { written += (int)len; continue; }
                int err = Marshal.GetLastWin32Error();
                if (err == EINTR || err == EAGAIN) continue;
                if (_disposed) throw new ObjectDisposedException(nameof(WaylandUnixSocketStream));
                throw new IOException($"D-Bus write failed (errno {err}).");
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (_disposed) return;
            _disposed = true;
            int fd = _fd;
            _fd = -1;
            if (fd >= 0)
            {
                shutdown(fd, SHUT_RDWR);
                close(fd);
            }
            base.Dispose(disposing);
        }

        static bool Wait(int fd, short events, int timeout)
        {
            while (true)
            {
                var pfd = new PollFd { fd = fd, events = events };
                int res = poll(&pfd, 1, timeout);
                if (res > 0)
                {
                    if ((pfd.revents & (POLLERR | POLLHUP | POLLNVAL)) != 0 && (pfd.revents & events) == 0)
                        throw new IOException("D-Bus socket disconnected.");
                    return (pfd.revents & events) != 0;
                }
                if (res == 0) return false;
                if (Marshal.GetLastWin32Error() == EINTR) continue;
                throw new IOException("D-Bus poll failed.");
            }
        }
    }
}

/// <summary>Minimal pure-C# D-Bus client supporting SASL EXTERNAL auth, sync startup calls, and async reader loop.</summary>
internal sealed class WaylandDBusClient : IDisposable
{
    public const string DBusService = "org.freedesktop.DBus";
    public const string DBusPath = "/org/freedesktop/DBus";

    readonly Stream _stream;
    readonly object _writeLock = new();
    readonly object _stateLock = new();
    uint _serial;
    Thread? _reader;
    volatile bool _closed;
    Action<WaylandDBusMessage>? _onMessage;
    Action<Exception?>? _onClosed;

    public WaylandDBusClient(Stream stream) => _stream = stream ?? throw new ArgumentNullException(nameof(stream));

    public string? UniqueName { get; private set; }
    public bool IsClosed => _closed;

    public void Authenticate(string uid, int timeoutMs = 5000)
    {
        SetReadTimeout(timeoutMs);
        WriteRaw(WaylandDBusAuth.BuildExternalInitialBytes(uid));
        string? line = ReadLine();
        if (!WaylandDBusAuth.IsOkReply(line))
            throw new WaylandDBusException($"D-Bus SASL EXTERNAL auth failed: {line ?? "<eof>"}");
        WriteRaw(WaylandDBusAuth.BuildBeginBytes());
    }

    public string Hello(int timeoutMs = 5000)
    {
        var reply = Call(WaylandDBusMessage.MethodCall(DBusService, DBusPath, DBusService, "Hello"), timeoutMs);
        if (reply.Body.Count == 0 || reply.Body[0].Signature != "s")
            throw new WaylandDBusException("Hello did not return a unique name.");
        UniqueName = reply.Body[0].AsString();
        return UniqueName;
    }

    public uint RequestName(string name, uint flags = 0, int timeoutMs = 5000)
    {
        var reply = Call(WaylandDBusMessage.MethodCall(DBusService, DBusPath, DBusService, "RequestName",
            WaylandDBusValue.String(name), WaylandDBusValue.UInt32(flags)), timeoutMs);
        return reply.Body.Count > 0 && reply.Body[0].Signature == "u" ? reply.Body[0].AsUInt32() : 0u;
    }

    public string? GetA11yBusAddress(int timeoutMs = 5000)
    {
        var reply = Call(WaylandDBusMessage.MethodCall("org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress"), timeoutMs);
        return reply.Body.Count > 0 && reply.Body[0].Signature == "s" ? reply.Body[0].AsString() : null;
    }

    public void Send(WaylandDBusMessage message)
    {
        lock (_writeLock)
        {
            if (_closed) throw new ObjectDisposedException(nameof(WaylandDBusClient));
            if (message.Serial == 0) message.Serial = NextSerial();
            byte[] bytes = WaylandDBusCodec.Encode(message);
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush();
        }
    }

    public WaylandDBusMessage Call(WaylandDBusMessage call, int timeoutMs = 5000)
    {
        lock (_stateLock)
        {
            if (_reader is not null) throw new InvalidOperationException("Sync Call cannot be used after StartReader.");
        }
        int prev = SetReadTimeout(timeoutMs);
        try
        {
            Send(call);
            uint serial = call.Serial;
            while (true)
            {
                var msg = WaylandDBusCodec.ReadFromStream(_stream);
                if (msg.HasReplySerial && msg.ReplySerial == serial)
                {
                    if (msg.Type == WaylandDBusMessageType.Error)
                    {
                        string text = msg.Body.Count > 0 && msg.Body[0].Signature == "s"
                            ? msg.Body[0].AsString()
                            : (msg.ErrorName ?? "D-Bus error");
                        throw new WaylandDBusRemoteException(msg.ErrorName ?? "org.freedesktop.DBus.Error.Failed", text);
                    }
                    return msg;
                }
            }
        }
        finally
        {
            SetReadTimeout(prev);
        }
    }

    public void Reply(WaylandDBusMessage call, params WaylandDBusValue[] body)
    {
        if ((call.Flags & WaylandDBusMessageFlags.NoReplyExpected) != 0) return;
        Send(WaylandDBusMessage.MethodReturn(call.Serial, body));
    }

    public void ReplyError(WaylandDBusMessage call, string errorName, string text)
    {
        if ((call.Flags & WaylandDBusMessageFlags.NoReplyExpected) != 0) return;
        Send(WaylandDBusMessage.Error(call.Serial, errorName, text));
    }

    public void EmitSignal(string path, string iface, string member, params WaylandDBusValue[] body) =>
        Send(WaylandDBusMessage.Signal(path, iface, member, body));

    public void SendCallNoReply(string destination, string path, string iface, string member, params WaylandDBusValue[] body)
    {
        var msg = WaylandDBusMessage.MethodCall(destination, path, iface, member, body);
        msg.Flags |= WaylandDBusMessageFlags.NoReplyExpected;
        Send(msg);
    }

    public void StartReader(Action<WaylandDBusMessage> onMessage, Action<Exception?>? onClosed = null)
    {
        lock (_stateLock)
        {
            if (_reader is not null || _closed) return;
            _onMessage = onMessage;
            _onClosed = onClosed;
            SetReadTimeout(Timeout.Infinite);
            _reader = new Thread(ReaderLoop) { IsBackground = true, Name = "AwAUI Wayland D-Bus reader" };
            _reader.Start();
        }
    }

    void ReaderLoop()
    {
        Exception? err = null;
        try
        {
            while (!_closed)
            {
                var msg = WaylandDBusCodec.ReadFromStream(_stream);
                try { _onMessage?.Invoke(msg); } catch { }
            }
        }
        catch (Exception e)
        {
            if (!_closed) err = e;
        }
        finally
        {
            _closed = true;
            try { _stream.Dispose(); } catch { }
            try { _onClosed?.Invoke(err); } catch { }
        }
    }

    uint NextSerial()
    {
        uint s = unchecked(++_serial);
        if (s == 0) s = unchecked(++_serial);
        return s;
    }

    void WriteRaw(byte[] bytes)
    {
        lock (_writeLock)
        {
            if (_closed) throw new ObjectDisposedException(nameof(WaylandDBusClient));
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush();
        }
    }

    string? ReadLine()
    {
        var sb = new StringBuilder(64);
        while (sb.Length < 16384)
        {
            int b = _stream.ReadByte();
            if (b < 0) return sb.Length == 0 ? null : sb.ToString();
            if (b == '\n') return sb.ToString();
            sb.Append((char)b);
        }
        throw new WaylandDBusException("SASL line too long.");
    }

    int SetReadTimeout(int ms)
    {
        try
        {
            if (!_stream.CanTimeout) return Timeout.Infinite;
            int prev = _stream.ReadTimeout;
            _stream.ReadTimeout = ms;
            return prev;
        }
        catch (InvalidOperationException)
        {
            return Timeout.Infinite;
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
}
