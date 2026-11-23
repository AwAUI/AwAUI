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
    [InlineData("OK deadbeef", 0, "deadbeef")]
    [InlineData("OK\r\n", 0, null)]
    [InlineData("REJECTED EXTERNAL ANONYMOUS", 1, null)]
    [InlineData("ERROR bad", 2, null)]
    [InlineData("DATA", 3, null)]
    [InlineData("", 4, null)]
    [InlineData(null, 4, null)]
    public void Replies_are_parsed(string? line, int kind, string? guid)
    {
        var reply = DBusAuth.ParseReply(line);
        Assert.Equal((DBusAuthReplyKind)kind, reply.Kind);
        Assert.Equal(guid, reply.Guid);
    }

    [Fact]
    public void Rejected_reply_lists_the_offered_mechanisms()
    {
        var reply = DBusAuth.ParseReply("REJECTED EXTERNAL ANONYMOUS\r\n");
        Assert.Equal("EXTERNAL ANONYMOUS", reply.Mechanisms);
    }
}
