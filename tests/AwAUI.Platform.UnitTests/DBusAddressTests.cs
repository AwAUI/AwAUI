using System;
using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

/// <summary>D-Bus 地址解析：多段、tcp 跳过、百分号转义、path/abstract 选择。</summary>
public class DBusAddressTests
{
    [Fact]
    public void Parses_a_unix_path_address()
    {
        Assert.True(DBusAddressParser.TryParse("unix:path=/run/user/1000/bus", out var address, out _));
        Assert.NotNull(address);
        Assert.Equal(DBusAddressKind.UnixPath, address!.Kind);
        Assert.Equal("/run/user/1000/bus", address.Value);
        Assert.Null(address.Guid);
    }

    [Fact]
    public void Parses_an_abstract_address_and_guid()
    {
        Assert.True(DBusAddressParser.TryParse("unix:abstract=/tmp/dbus-AbC123,guid=deadbeef", out var address, out _));
        Assert.NotNull(address);
        Assert.Equal(DBusAddressKind.UnixAbstract, address!.Kind);
        Assert.Equal("/tmp/dbus-AbC123", address.Value);
        Assert.Equal("deadbeef", address.Guid);
    }

    [Fact]
    public void Skips_unsupported_transports_and_uses_the_first_unix_entry()
    {
        Assert.True(DBusAddressParser.TryParse(
            "tcp:host=localhost,port=1234;unix:path=/tmp/bus,guid=1;unix:path=/other", out var address, out _));
        Assert.Equal(DBusAddressKind.UnixPath, address!.Kind);
        Assert.Equal("/tmp/bus", address.Value);
        Assert.Equal("1", address.Guid);
    }

    [Fact]
    public void Prefers_path_when_both_path_and_abstract_are_present()
    {
        Assert.True(DBusAddressParser.TryParse("unix:abstract=/tmp/a,path=/tmp/b", out var address, out _));
        Assert.Equal(DBusAddressKind.UnixPath, address!.Kind);
        Assert.Equal("/tmp/b", address.Value);
    }

    [Fact]
    public void Percent_escapes_are_decoded()
    {
        Assert.True(DBusAddressParser.TryParse("unix:path=/tmp/a%20b%2Fc", out var address, out _));
        Assert.Equal("/tmp/a b/c", address!.Value);
        Assert.Equal("a b", DBusAddressParser.PercentDecode("a%20b"));
        Assert.Equal("50%", DBusAddressParser.PercentDecode("50%"));
        Assert.Equal("%zz", DBusAddressParser.PercentDecode("%zz"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tcp:host=localhost,port=1234")]
    [InlineData("unix:guid=abc")]
    [InlineData("unix")]
    public void Invalid_or_unsupported_addresses_fail_without_throwing(string? input)
    {
        Assert.False(DBusAddressParser.TryParse(input, out var address, out var error));
        Assert.Null(address);
        Assert.False(string.IsNullOrEmpty(error));
    }
}
