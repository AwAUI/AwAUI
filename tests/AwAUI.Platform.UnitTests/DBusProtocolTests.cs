using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// D-Bus 线协议编解码：对齐、长度前缀、基本类型、数组 / 结构 / 字典项 / 变体、
/// 已知字节向量（规范示例）与消息头往返。
/// </summary>
public class DBusProtocolTests
{
    static byte[] Write(params DBusValue[] values)
    {
        var writer = new DBusWriter();
        for (int i = 0; i < values.Length; i++) writer.WriteValue(values[i]);
        return writer.ToArray();
    }

    static byte[] WriteRawString(string value)
    {
        var writer = new DBusWriter();
        writer.WriteValue(DBusValue.String(value));
        return writer.ToArray();
    }

    [Fact]
    public void String_uses_a_uint32_byte_length_and_nul_terminator()
    {
        // 规范示例：字符串 "hello" = 05 00 00 00 'h' 'e' 'l' 'l' 'o' 00
        Assert.Equal(new byte[] { 5, 0, 0, 0, (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o', 0 },
            WriteRawString("hello"));
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0 }, WriteRawString(""));
    }

    [Fact]
    public void Basic_types_have_the_expected_endianness_and_alignment()
    {
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, Write(DBusValue.UInt32(1)));
        Assert.Equal(new byte[] { 7, 0, 0, 0, 0, 0, 0, 0 }, Write(DBusValue.Int64(7)));
        Assert.Equal(new byte[] { 0x34, 0x12, 0, 0, 0, 0, 0, 0 }, Write(DBusValue.Double(BitConverter.Int64BitsToDouble(0x1234))));
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, Write(DBusValue.Boolean(true)));

        var writer = new DBusWriter();
        writer.WriteByte(0xAA);
        writer.WriteUInt32(0x11223344);
        Assert.Equal(new byte[] { 0xAA, 0, 0, 0, 0x44, 0x33, 0x22, 0x11 }, writer.ToArray());
    }

    [Fact]
    public void Array_of_int32_has_a_byte_length_prefix()
    {
        var array = DBusValue.Array("i", new[] { DBusValue.Int32(1), DBusValue.Int32(2) });
        Assert.Equal(
            new byte[] { 8, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0 },
            Write(array));
    }

    [Fact]
    public void Struct_is_aligned_to_eight_and_fields_keep_their_own_alignment()
    {
        var value = DBusValue.Struct(DBusValue.Byte(1), DBusValue.UInt16(2));
        Assert.Equal("(yq)", value.Signature);
        Assert.Equal(new byte[] { 1, 0, 2, 0 }, Write(value));
    }

    [Fact]
    public void Variant_writes_its_signature_then_an_aligned_value()
    {
        var value = DBusValue.Variant(DBusValue.Int32(7));
        // 01 'i' 00 | 对齐填充 | 07 00 00 00
        Assert.Equal(new byte[] { 1, (byte)'i', 0, 0, 7, 0, 0, 0 }, Write(value));
    }

    [Fact]
    public void Dict_entry_round_trips_inside_an_array_of_variants()
    {
        var dict = DBusValue.Array("{sv}", new[]
        {
            DBusValue.DictEntry(DBusValue.String("key"), DBusValue.Variant(DBusValue.UInt32(9))),
            DBusValue.DictEntry(DBusValue.String("on"), DBusValue.Variant(DBusValue.Boolean(true))),
        });
        byte[] bytes = Write(dict);
        var reader = new DBusReader(bytes, 0, bytes.Length, bigEndian: false);
        var decoded = reader.ReadValue("a{sv}");
        Assert.Equal(dict.Signature, decoded.Signature);
        Assert.Equal(2, decoded.Items.Count);
        Assert.Equal("key", decoded.Items[0].Items[0].AsString());
        Assert.Equal(9u, decoded.Items[0].Items[1].VariantValue!.AsUInt32());
        Assert.True(decoded.Items[1].Items[1].VariantValue!.AsBoolean());
        Assert.Equal(bytes.Length, reader.Position);
    }

    [Fact]
    public void All_basic_types_round_trip_in_one_untyped_sequence()
    {
        var values = new[]
        {
            DBusValue.Byte(0xFE),
            DBusValue.Boolean(true),
            DBusValue.Int16(-2),
            DBusValue.UInt16(65530),
            DBusValue.Int32(-123456),
            DBusValue.UInt32(4_000_000_000u),
            DBusValue.Int64(-9_000_000_000L),
            DBusValue.UInt64(18_000_000_000UL),
            DBusValue.Double(3.5),
            DBusValue.String("héllo"),
            DBusValue.ObjectPath("/org/a11y/atspi/accessible/n1"),
            DBusValue.SignatureValue("a{sv}"),
            DBusValue.UnixFd(3),
        };
        var writer = new DBusWriter();
        var signature = new StringBuilder();
        for (int i = 0; i < values.Length; i++)
        {
            writer.WriteValue(values[i]);
            signature.Append(values[i].Signature);
        }
        var bytes = writer.ToArray();
        var reader = new DBusReader(bytes, 0, bytes.Length, bigEndian: false);
        var decoded = reader.ReadAll(signature.ToString());
        Assert.Equal(values.Length, decoded.Count);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(values[i].Signature, decoded[i].Signature);
            Assert.Equal(values[i].Value, decoded[i].Value);
        }
        Assert.Equal(bytes.Length, reader.Position);
    }

    [Fact]
    public void Method_call_round_trips_with_headers_and_body()
    {
        var message = DBusMessage.MethodCall("org.example.Dest", "/org/example", "org.example.Iface", "Do",
            DBusValue.String("x"), DBusValue.Int32(5));
        message.Serial = 7;
        message.Flags = DBusMessageFlags.NoReplyExpected;
        byte[] bytes = DBusMessageCodec.Encode(message);

        Assert.Equal(bytes.Length, DBusMessageCodec.GetTotalLength(
            new[] { bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7],
                bytes[8], bytes[9], bytes[10], bytes[11], bytes[12], bytes[13], bytes[14], bytes[15] }));

        var decoded = DBusMessageCodec.Decode(bytes);
        Assert.Equal(DBusMessageType.MethodCall, decoded.Type);
        Assert.Equal(DBusMessageFlags.NoReplyExpected, decoded.Flags);
        Assert.Equal(7u, decoded.Serial);
        Assert.Equal("/org/example", decoded.Path);
        Assert.Equal("org.example.Dest", decoded.Destination);
        Assert.Equal("org.example.Iface", decoded.Interface);
        Assert.Equal("Do", decoded.Member);
        Assert.Equal("si", decoded.Signature);
        Assert.Equal(2, decoded.Body.Count);
        Assert.Equal("x", decoded.Body[0].AsString());
        Assert.Equal(5, decoded.Body[1].AsInt32());
    }

    [Fact]
    public void Empty_method_call_has_no_signature_field_and_empty_body()
    {
        var message = DBusMessage.MethodCall("org.example.Dest", "/org/example", "org.example.Iface", "Ping");
        message.Serial = 1;
        var decoded = DBusMessageCodec.Decode(DBusMessageCodec.Encode(message));
        Assert.Null(decoded.Signature);
        Assert.Empty(decoded.Body);
    }

    [Fact]
    public void Signal_and_error_replies_round_trip()
    {
        var signal = DBusMessage.Signal("/org/a11y/atspi/accessible/n1", "org.a11y.atspi.Event.Object", "StateChanged",
            DBusValue.String("focused"), DBusValue.Int32(0), DBusValue.Int32(0),
            DBusValue.Variant(DBusValue.Int32(1)), DBusValue.EmptyArray("{sv}"));
        signal.Serial = 2;
        var decodedSignal = DBusMessageCodec.Decode(DBusMessageCodec.Encode(signal));
        Assert.Equal(DBusMessageType.Signal, decodedSignal.Type);
        Assert.Equal("siiva{sv}", decodedSignal.Signature);
        Assert.Equal("focused", decodedSignal.Body[0].AsString());

        var error = DBusMessage.Error(9, "org.freedesktop.DBus.Error.UnknownMethod", "nope");
        var decodedError = DBusMessageCodec.Decode(DBusMessageCodec.Encode(error));
        Assert.Equal(DBusMessageType.Error, decodedError.Type);
        Assert.True(decodedError.HasReplySerial);
        Assert.Equal(9u, decodedError.ReplySerial);
        Assert.Equal("org.freedesktop.DBus.Error.UnknownMethod", decodedError.ErrorName);
    }

    [Fact]
    public void Array_of_structs_round_trips()
    {
        var value = DBusValue.Array("(so)", new[]
        {
            DBusValue.Struct(DBusValue.String(":1.5"), DBusValue.ObjectPath("/org/a11y/atspi/accessible/root")),
            DBusValue.Struct(DBusValue.String(":1.5"), DBusValue.ObjectPath("/org/a11y/atspi/accessible/n1")),
        });
        byte[] bytes = Write(value);
        var reader = new DBusReader(bytes, 0, bytes.Length, bigEndian: false);
        var decoded = reader.ReadValue("a(so)");
        Assert.Equal(2, decoded.Items.Count);
        Assert.Equal(":1.5", decoded.Items[1].Items[0].AsString());
        Assert.Equal("/org/a11y/atspi/accessible/n1", decoded.Items[1].Items[1].AsString());
    }

    [Fact]
    public void Signature_parser_handles_nesting()
    {
        Assert.Equal(new[] { "s", "i", "i", "v", "a{sv}" },
            DBusSignature.ParseAll("siiva{sv}"));
        Assert.Equal("a(ua(so))", DBusSignature.ParseSingle("a(ua(so))"));
        Assert.Equal("aai", DBusSignature.ParseSingle("aai"));
        Assert.Throws<DBusProtocolException>(() => DBusSignature.ParseSingle("a"));
        Assert.Throws<DBusProtocolException>(() => DBusSignature.ParseSingle("("));
        Assert.Throws<DBusProtocolException>(() => DBusSignature.ParseSingle("{sv}"));
    }

    [Fact]
    public void Malformed_messages_are_rejected()
    {
        Assert.Throws<DBusProtocolException>(() => DBusMessageCodec.GetTotalLength(new byte[16]));
        Assert.Throws<DBusProtocolException>(() => DBusMessageCodec.Decode(new byte[10]));
        Assert.Throws<DBusProtocolException>(() => DBusSignature.Alignment('z'));
        Assert.Throws<ArgumentException>(() => DBusValue.Array("i", new[] { DBusValue.String("no") }));
    }

    [Fact]
    public void Decoder_rejects_a_body_without_a_signature()
    {
        var message = DBusMessage.MethodCall("d", "/p", "i", "m");
        message.Serial = 1;
        var bytes = DBusMessageCodec.Encode(message);
        // 手工在 body 区放一个字节，同时保留“无签名”头：篡改 body 长度
        var tampered = new byte[bytes.Length + 8];
        Array.Copy(bytes, tampered, bytes.Length);
        tampered[4] = 1; // body length = 1（小端）
        Assert.Throws<DBusProtocolException>(() => DBusMessageCodec.Decode(tampered, 0, tampered.Length));
    }
}
