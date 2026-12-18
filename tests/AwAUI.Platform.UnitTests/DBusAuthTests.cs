using System;
using System.Text;
using AwAUI.Linux.Shared;

namespace AwAUI.Platform.UnitTests;

/// <summary>D-Bus SASL EXTERNAL 的首包、十六进制与回复解析。</summary>
public class DBusAuthTests
{
    [Fact]
    public void Uid_is_hex_encoded_after_the_nul_preamble()
    {
        byte[] bytes = LinuxDBusAuth.BuildExternalInitialBytes("1000");
        Assert.Equal(0, bytes[0]);
        Assert.Equal("\0AUTH EXTERNAL 31303030\r\n", Encoding.ASCII.GetString(bytes));
        Assert.Equal("31303030", LinuxDBusAuth.HexEncode("1000"));
    }

    [Fact]
    public void Begin_is_sent_after_a_successful_handshake()
    {
        Assert.Equal("BEGIN\r\n", Encoding.ASCII.GetString(LinuxDBusAuth.BuildBeginBytes()));
    }

    [Theory]
    [InlineData("OK deadbeef", typeof(LinuxDBusAuthOk), "deadbeef")]
    [InlineData("OK\r\n", typeof(LinuxDBusAuthOk), null)]
    [InlineData("REJECTED EXTERNAL ANONYMOUS", typeof(LinuxDBusAuthRejected), null)]
    [InlineData("ERROR bad", typeof(LinuxDBusAuthError), null)]
    [InlineData("DATA", typeof(LinuxDBusAuthData), null)]
    [InlineData("", typeof(LinuxDBusAuthUnknown), null)]
    [InlineData(null, typeof(LinuxDBusAuthUnknown), null)]
    public void Replies_are_parsed(string? line, Type expectedType, string? guid)
    {
        var reply = LinuxDBusAuth.ParseReply(line);
        Assert.Equal(expectedType, reply.Value?.GetType());
        if (reply is LinuxDBusAuthOk ok) Assert.Equal(guid, ok.Guid);
    }

    [Fact]
    public void Rejected_reply_lists_the_offered_mechanisms()
    {
        var reply = LinuxDBusAuth.ParseReply("REJECTED EXTERNAL ANONYMOUS\r\n");
        Assert.True(reply is LinuxDBusAuthRejected { Mechanisms: "EXTERNAL ANONYMOUS" });
    }
}
