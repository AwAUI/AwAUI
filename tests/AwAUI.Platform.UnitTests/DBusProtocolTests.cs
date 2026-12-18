using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Linux.Shared;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// D-Bus 线协议编解码：对齐、长度前缀、基本类型、数组 / 结构 / 字典项 / 变体、
/// 已知字节向量（规范示例）与消息头往返。
/// </summary>
public class DBusProtocolTests
{
    static byte[] Write(params LinuxDBusValue[] values)
    {
        var writer = new LinuxDBusWriter();
        for (int i = 0; i < values.Length; i++) writer.WriteValue(values[i]);
        return writer.ToArray();
    }

    static byte[] WriteRawString(string value)
    {
        var writer = new LinuxDBusWriter();
        writer.WriteValue(LinuxDBusValue.String(value));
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
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, Write(LinuxDBusValue.UInt32(1)));
        Assert.Equal(new byte[] { 7, 0, 0, 0, 0, 0, 0, 0 }, Write(LinuxDBusValue.Int64(7)));
        Assert.Equal(new byte[] { 0x34, 0x12, 0, 0, 0, 0, 0, 0 }, Write(LinuxDBusValue.Double(BitConverter.Int64BitsToDouble(0x1234))));
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, Write(LinuxDBusValue.Boolean(true)));

        var writer = new LinuxDBusWriter();
        writer.WriteByte(0xAA);
        writer.WriteUInt32(0x11223344);
        Assert.Equal(new byte[] { 0xAA, 0, 0, 0, 0x44, 0x33, 0x22, 0x11 }, writer.ToArray());
    }

    [Fact]
    public void Array_of_int32_has_a_byte_length_prefix()
    {
        var array = LinuxDBusValue.Array("i", new[] { LinuxDBusValue.Int32(1), LinuxDBusValue.Int32(2) });
        Assert.Equal(
            new byte[] { 8, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0 },
            Write(array));
    }

    [Fact]
    public void Struct_is_aligned_to_eight_and_fields_keep_their_own_alignment()
    {
        var value = LinuxDBusValue.Struct(LinuxDBusValue.Byte(1), LinuxDBusValue.UInt16(2));
        Assert.Equal("(yq)", value.Signature);
        Assert.Equal(new byte[] { 1, 0, 2, 0 }, Write(value));
    }

    [Fact]
    public void Variant_writes_its_signature_then_an_aligned_value()
    {
        var value = LinuxDBusValue.Variant(LinuxDBusValue.Int32(7));
        // 01 'i' 00 | 对齐填充 | 07 00 00 00
        Assert.Equal(new byte[] { 1, (byte)'i', 0, 0, 7, 0, 0, 0 }, Write(value));
    }

    [Fact]
    public void Dict_entry_round_trips_inside_an_array_of_variants()
    {
        var dict = LinuxDBusValue.Array("{sv}", new[]
        {
            LinuxDBusValue.DictEntry(LinuxDBusValue.String("key"), LinuxDBusValue.Variant(LinuxDBusValue.UInt32(9))),
            LinuxDBusValue.DictEntry(LinuxDBusValue.String("on"), LinuxDBusValue.Variant(LinuxDBusValue.Boolean(true))),
        });
        byte[] bytes = Write(dict);
        var reader = new LinuxDBusReader(bytes, 0, bytes.Length, bigEndian: false);
        var decoded = reader.ReadValue("a{sv}");
        Assert.Equal(dict.Signature, decoded.Signature);
        Assert.Equal(2, decoded.Items.Count);
        Assert.Equal("key", decoded.Items[0].Items[0].AsString());
        Assert.Equal(9u, decoded.Items[0].Items[1].Inner!.AsUInt32());
        Assert.True(decoded.Items[1].Items[1].Inner!.AsBoolean());
        Assert.Equal(bytes.Length, reader.Position);
    }

    [Fact]
    public void All_basic_types_round_trip_in_one_untyped_sequence()
    {
        var values = new[]
        {
            LinuxDBusValue.Byte(0xFE),
            LinuxDBusValue.Boolean(true),
            LinuxDBusValue.Int16(-2),
            LinuxDBusValue.UInt16(65530),
            LinuxDBusValue.Int32(-123456),
            LinuxDBusValue.UInt32(4_000_000_000u),
            LinuxDBusValue.Int64(-9_000_000_000L),
            LinuxDBusValue.UInt64(18_000_000_000UL),
            LinuxDBusValue.Double(3.5),
            LinuxDBusValue.String("héllo"),
            LinuxDBusValue.ObjectPath("/org/a11y/atspi/accessible/n1"),
            LinuxDBusValue.TypeSignature("a{sv}"),
            LinuxDBusValue.UnixFd(3),
        };
        var writer = new LinuxDBusWriter();
        var signature = new StringBuilder();
        for (int i = 0; i < values.Length; i++)
        {
            writer.WriteValue(values[i]);
            signature.Append(values[i].Signature);
        }
        var bytes = writer.ToArray();
        var reader = new LinuxDBusReader(bytes, 0, bytes.Length, bigEndian: false);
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
        var message = LinuxDBusMessage.MethodCall("org.example.Dest", "/org/example", "org.example.Iface", "Do",
            LinuxDBusValue.String("x"), LinuxDBusValue.Int32(5));
        message.Serial = 7;
        message.Flags = LinuxDBusMessageFlags.NoReplyExpected;
        byte[] bytes = LinuxDBusWire.Encode(message);

        Assert.Equal(bytes.Length, LinuxDBusWire.GetTotalLength(
            new[] { bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7],
                bytes[8], bytes[9], bytes[10], bytes[11], bytes[12], bytes[13], bytes[14], bytes[15] }));

        var decoded = LinuxDBusWire.Decode(bytes);
        Assert.Equal(LinuxDBusMessageType.MethodCall, decoded.Type);
        Assert.Equal(LinuxDBusMessageFlags.NoReplyExpected, decoded.Flags);
        Assert.Equal(7u, decoded.Serial);
        Assert.Equal("/org/example", decoded.Path);
        Assert.Equal("org.example.Dest", decoded.Destination);
        Assert.Equal("org.example.Iface", decoded.Interface);
        Assert.Equal("Do", decoded.Member);
        Assert.Equal("si", decoded.BodySignature);
        Assert.Equal(2, decoded.Body.Count);
        Assert.Equal("x", decoded.Body[0].AsString());
        Assert.Equal(5, decoded.Body[1].AsInt32());
    }

    [Fact]
    public void Empty_method_call_has_no_signature_field_and_empty_body()
    {
        var message = LinuxDBusMessage.MethodCall("org.example.Dest", "/org/example", "org.example.Iface", "Ping");
        message.Serial = 1;
        var decoded = LinuxDBusWire.Decode(LinuxDBusWire.Encode(message));
        Assert.Equal("", decoded.BodySignature);
        Assert.Empty(decoded.Body);
    }

    [Fact]
    public void Signal_and_error_replies_round_trip()
    {
        var signal = LinuxDBusMessage.Signal("/org/a11y/atspi/accessible/n1", "org.a11y.atspi.Event.Object", "StateChanged",
            LinuxDBusValue.String("focused"), LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(0),
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(1)), LinuxDBusValue.EmptyArray("{sv}"));
        signal.Serial = 2;
        var decodedSignal = LinuxDBusWire.Decode(LinuxDBusWire.Encode(signal));
        Assert.Equal(LinuxDBusMessageType.Signal, decodedSignal.Type);
        Assert.Equal("siiva{sv}", decodedSignal.BodySignature);
        Assert.Equal("focused", decodedSignal.Body[0].AsString());

        var error = LinuxDBusMessage.Error(9, "org.freedesktop.DBus.Error.UnknownMethod", "nope");
        var decodedError = LinuxDBusWire.Decode(LinuxDBusWire.Encode(error));
        Assert.Equal(LinuxDBusMessageType.Error, decodedError.Type);
        Assert.True(decodedError.HasReplySerial);
        Assert.Equal(9u, decodedError.ReplySerial);
        Assert.Equal("org.freedesktop.DBus.Error.UnknownMethod", decodedError.ErrorName);
    }

    [Fact]
    public void Array_of_structs_round_trips()
    {
        var value = LinuxDBusValue.Array("(so)", new[]
        {
            LinuxDBusValue.Struct(LinuxDBusValue.String(":1.5"), LinuxDBusValue.ObjectPath("/org/a11y/atspi/accessible/root")),
            LinuxDBusValue.Struct(LinuxDBusValue.String(":1.5"), LinuxDBusValue.ObjectPath("/org/a11y/atspi/accessible/n1")),
        });
        byte[] bytes = Write(value);
        var reader = new LinuxDBusReader(bytes, 0, bytes.Length, bigEndian: false);
        var decoded = reader.ReadValue("a(so)");
        Assert.Equal(2, decoded.Items.Count);
        Assert.Equal(":1.5", decoded.Items[1].Items[0].AsString());
        Assert.Equal("/org/a11y/atspi/accessible/n1", decoded.Items[1].Items[1].AsString());
    }

    [Fact]
    public void Signature_parser_handles_nesting()
    {
        Assert.Equal(new[] { "s", "i", "i", "v", "a{sv}" },
            LinuxDBusSignature.ParseAll("siiva{sv}"));
        Assert.Equal("a(ua(so))", LinuxDBusSignature.ParseSingle("a(ua(so))"));
        Assert.Equal("aai", LinuxDBusSignature.ParseSingle("aai"));
        Assert.Throws<LinuxDBusException>(() => LinuxDBusSignature.ParseSingle("a"));
        Assert.Throws<LinuxDBusException>(() => LinuxDBusSignature.ParseSingle("("));
        Assert.Throws<LinuxDBusException>(() => LinuxDBusSignature.ParseSingle("{sv}"));
    }

    [Fact]
    public void Malformed_messages_are_rejected()
    {
        Assert.Throws<LinuxDBusException>(() => LinuxDBusWire.GetTotalLength(new byte[16]));
        Assert.Throws<LinuxDBusException>(() => LinuxDBusWire.Decode(new byte[10]));
        Assert.Throws<LinuxDBusException>(() => LinuxDBusSignature.Alignment('z'));
        Assert.Throws<ArgumentException>(() => LinuxDBusValue.Array("i", new[] { LinuxDBusValue.String("no") }));
    }

    [Fact]
    public void Decoder_rejects_a_body_without_a_signature()
    {
        var message = LinuxDBusMessage.MethodCall("d", "/p", "i", "m");
        message.Serial = 1;
        var bytes = LinuxDBusWire.Encode(message);
        // 手工在 body 区放一个字节，同时保留“无签名”头：篡改 body 长度
        var tampered = new byte[bytes.Length + 8];
        Array.Copy(bytes, tampered, bytes.Length);
        tampered[4] = 1; // body length = 1（小端）
        Assert.Throws<LinuxDBusException>(() => LinuxDBusWire.Decode(tampered, 0, tampered.Length));
    }
}
