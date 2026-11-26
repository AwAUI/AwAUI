using System;
using System.Text;
using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

/// <summary>D-Bus SASL EXTERNAL 的首包、十六进制与回复解析。</summary>
public class DBusAuthTests
{
    [Fact]
    public void Uid_is_hex_encoded_after_the_nul_preamble()
    {
        byte[] bytes = DBusAuth.BuildExternalInitialBytes("1000");
        Assert.Equal(0, bytes[0]);
        Assert.Equal("\0AUTH EXTERNAL 31303030\r\n", Encoding.ASCII.GetString(bytes));
        Assert.Equal("31303030", DBusAuth.HexEncode("1000"));
    }

    [Fact]
    public void Begin_is_sent_after_a_successful_handshake()
    {
        Assert.Equal("BEGIN\r\n", Encoding.ASCII.GetString(DBusAuth.BuildBeginBytes()));
    }

    [Theory]
    [InlineData("OK deadbeef", typeof(DBusAuthOk), "deadbeef")]
    [InlineData("OK\r\n", typeof(DBusAuthOk), null)]
    [InlineData("REJECTED EXTERNAL ANONYMOUS", typeof(DBusAuthRejected), null)]
    [InlineData("ERROR bad", typeof(DBusAuthError), null)]
    [InlineData("DATA", typeof(DBusAuthData), null)]
    [InlineData("", typeof(DBusAuthUnknown), null)]
    [InlineData(null, typeof(DBusAuthUnknown), null)]
    public void Replies_are_parsed(string? line, Type expectedType, string? guid)
    {
        var reply = DBusAuth.ParseReply(line);
        Assert.Equal(expectedType, reply.Value?.GetType());
        if (reply is DBusAuthOk ok) Assert.Equal(guid, ok.Guid);
    }

    [Fact]
    public void Rejected_reply_lists_the_offered_mechanisms()
    {
        var reply = DBusAuth.ParseReply("REJECTED EXTERNAL ANONYMOUS\r\n");
        Assert.True(reply is DBusAuthRejected { Mechanisms: "EXTERNAL ANONYMOUS" });
    }
}
