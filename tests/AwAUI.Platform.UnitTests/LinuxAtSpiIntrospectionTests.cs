using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using AwAUI.Linux.Shared;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// 内省 XML 与处理器回复签名的一致性：XML 是公开契约，<see cref="LinuxAtSpiIntrospection.ReplySignatures"/>
/// 是处理器运行期校验所用的表，两者必须逐项相等。
/// </summary>
public class LinuxAtSpiIntrospectionTests
{
    static XDocument ParseXml() => Parse(LinuxAtSpiIntrospection.Xml);

    static XDocument Parse(string xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        return XDocument.Load(reader);
    }

    [Fact]
    public void Every_advertised_method_declares_the_reply_signature_the_handlers_use()
    {
        var advertised = new Dictionary<string, string>(StringComparer.Ordinal);
        // 可访问对象路径与 Cache 路径各有一份 XML，回复签名共用一张表
        var interfaces = ParseXml().Descendants("interface")
            .Concat(Parse(LinuxAtSpiIntrospection.CacheXml).Descendants("interface"));
        foreach (var iface in interfaces)
        {
            string ifaceName = (string?)iface.Attribute("name") ?? "";
            foreach (var method in iface.Elements("method"))
            {
                string member = (string?)method.Attribute("name") ?? "";
                string outSignature = string.Concat(method.Elements("arg")
                    .Where(arg => (string?)arg.Attribute("direction") == "out")
                    .Select(arg => (string?)arg.Attribute("type") ?? ""));
                string key = ifaceName + "." + member;
                Assert.True(LinuxAtSpiIntrospection.ReplySignatures.TryGetValue(key, out string? actual),
                    $"Missing reply signature contract for {key}.");
                Assert.Equal(outSignature, actual);
                if (advertised.TryGetValue(key, out string? previous)) Assert.Equal(previous, outSignature);
                advertised[key] = outSignature;
            }
        }

        // 反向检查：表里不能有 XML 未声明的成员（否则处理器会实现客户端无法发现的私有契约）。
        foreach (var pair in LinuxAtSpiIntrospection.ReplySignatures)
            Assert.True(advertised.ContainsKey(pair.Key), $"Reply signature for {pair.Key} is not advertised.");
    }

    [Fact]
    public void Corrected_members_are_advertised_with_the_spec_signatures()
    {
        var doc = ParseXml();

        XElement Interface(string name) =>
            doc.Descendants("interface").Single(i => (string?)i.Attribute("name") == name);

        // GetState 是 au，聚合坐标 / 尺寸 / 选区 / 范围外接矩形都是多个独立出参。
        Assert.Equal("au", MethodOut(Interface("org.a11y.atspi.Accessible"), "GetState"));
        Assert.Equal("s", MethodOut(Interface("org.a11y.atspi.Accessible"), "GetLocalizedRoleName"));
        Assert.Equal("ii", MethodOut(Interface("org.a11y.atspi.Component"), "GetPosition"));
        Assert.Equal("ii", MethodOut(Interface("org.a11y.atspi.Component"), "GetSize"));
        Assert.Equal("n", MethodOut(Interface("org.a11y.atspi.Component"), "GetMDIZOrder"));
        Assert.Equal("b", MethodOut(Interface("org.a11y.atspi.Component"), "ScrollTo"));
        Assert.Equal("b", MethodOut(Interface("org.a11y.atspi.Component"), "ScrollToPoint"));
        Assert.Equal("iiii", MethodOut(Interface("org.a11y.atspi.Text"), "GetCharacterExtents"));
        Assert.Equal("iiii", MethodOut(Interface("org.a11y.atspi.Text"), "GetRangeExtents"));
        Assert.Equal("ii", MethodOut(Interface("org.a11y.atspi.Text"), "GetSelection"));
        Assert.Equal("b", MethodOut(Interface("org.a11y.atspi.EditableText"), "CutText"));
        Assert.Equal("b", MethodOut(Interface("org.a11y.atspi.EditableText"), "PasteText"));

        // Action 的规范方法名。
        var action = Interface("org.a11y.atspi.Action");
        Assert.NotNull(action.Elements("method").SingleOrDefault(m => (string?)m.Attribute("name") == "GetName"));
        Assert.NotNull(action.Elements("method").SingleOrDefault(m => (string?)m.Attribute("name") == "GetDescription"));
        Assert.NotNull(action.Elements("method").SingleOrDefault(m => (string?)m.Attribute("name") == "GetLocalizedName"));
        Assert.Null(action.Elements("method").SingleOrDefault(m => (string?)m.Attribute("name") == "GetActionName"));

        // Application 的缺失成员与 Value.CurrentValue 的读写权限。
        var application = Interface("org.a11y.atspi.Application");
        Assert.NotNull(application.Elements("method").SingleOrDefault(m => (string?)m.Attribute("name") == "GetLocale"));
        Assert.NotNull(application.Elements("method").SingleOrDefault(m => (string?)m.Attribute("name") == "GetApplicationBusAddress"));
        Assert.Contains(application.Elements("property"), p => (string?)p.Attribute("name") == "AtspiVersion");
        Assert.Contains(application.Elements("property"), p => (string?)p.Attribute("name") == "InterfaceVersion");
        var currentValue = Interface("org.a11y.atspi.Value").Elements("property")
            .Single(p => (string?)p.Attribute("name") == "CurrentValue");
        Assert.Equal("readwrite", (string?)currentValue.Attribute("access"));
    }

    [Fact]
    public void Runtime_validation_rejects_replies_that_do_not_match_the_introspection()
    {
        LinuxAtSpiIntrospection.EnsureReplySignature("org.a11y.atspi.Accessible", "GetState", "au");
        Assert.Throws<InvalidOperationException>(() =>
            LinuxAtSpiIntrospection.EnsureReplySignature("org.a11y.atspi.Accessible", "GetState", "(uu)"));
        Assert.Throws<InvalidOperationException>(() =>
            LinuxAtSpiIntrospection.EnsureReplySignature("org.a11y.atspi.Accessible", "NotAMethod", "s"));

        Assert.Equal("", LinuxAtSpiIntrospection.BodySignature(Array.Empty<LinuxDBusValue>()));
        Assert.Equal("ii", LinuxAtSpiIntrospection.BodySignature(
            new[] { LinuxDBusValue.Int32(1), LinuxDBusValue.Int32(2) }));
        Assert.Equal("au", LinuxAtSpiIntrospection.BodySignature(new[]
        {
            LinuxDBusValue.Array("u", new[] { LinuxDBusValue.UInt32(1), LinuxDBusValue.UInt32(0) }),
        }));
    }

    /// <summary>
    /// libatspi 发现应用后立即调用 /org/a11y/atspi/cache 上的 Cache.GetItems；以前回 UnknownObject，
    /// 每个辅助技术客户端都会打印 “AT-SPI: Error in GetItems” 警告（容器里用真实 libatspi 观察到）。
    /// 现在回空数组，签名必须是 libatspi 认识的 a((so)(so)(so)iiassusau)，否则它同样当作不支持。
    /// </summary>
    [Fact]
    public void Cache_get_items_returns_an_empty_array_with_the_libatspi_item_signature()
    {
        var call = LinuxDBusMessage.MethodCall(":1.5", LinuxAtSpiPaths.Cache, LinuxAtSpiInterfaces.Cache, "GetItems");
        Assert.True(LinuxAtSpiCache.IsCachePath(call.Path));
        Assert.False(LinuxAtSpiCache.IsCachePath(LinuxAtSpiPaths.Root));

        var reply = LinuxAtSpiCache.Handle(call, "machine");
        Assert.Equal(LinuxDBusMessageType.MethodReturn, reply.Type);
        string signature = LinuxAtSpiIntrospection.BodySignature(reply.Body);
        Assert.Equal("a((so)(so)(so)iiassusau)", signature);
        Assert.Empty(reply.Body[0].Items);
        LinuxAtSpiIntrospection.EnsureReplySignature(LinuxAtSpiInterfaces.Cache, "GetItems", signature);

        // 线上编码可往返（空的结构体数组也要按 8 字节对齐）
        var decoded = LinuxDBusWire.Decode(LinuxDBusWire.Encode(LinuxDBusMessage.MethodReturn(7, reply.Body[0])));
        Assert.Equal("a((so)(so)(so)iiassusau)", LinuxAtSpiIntrospection.BodySignature(decoded.Body));
        Assert.Empty(decoded.Body[0].Items);

        var introspect = LinuxAtSpiCache.Handle(
            LinuxDBusMessage.MethodCall(":1.5", LinuxAtSpiPaths.Cache, LinuxAtSpiInterfaces.Introspectable, "Introspect"), "machine");
        Assert.Equal(LinuxAtSpiIntrospection.CacheXml, introspect.Body[0].AsString());
        var cacheInterface = Parse(LinuxAtSpiIntrospection.CacheXml).Descendants("interface")
            .Single(i => (string?)i.Attribute("name") == LinuxAtSpiInterfaces.Cache);
        Assert.Equal("a((so)(so)(so)iiassusau)", MethodOut(cacheInterface, "GetItems"));

        Assert.Equal("machine", LinuxAtSpiCache.Handle(
            LinuxDBusMessage.MethodCall(":1.5", LinuxAtSpiPaths.Cache, LinuxAtSpiInterfaces.Peer, "GetMachineId"), "machine").Body[0].AsString());
        Assert.Equal("org.freedesktop.DBus.Error.UnknownInterface", LinuxAtSpiCache.Handle(
            LinuxDBusMessage.MethodCall(":1.5", LinuxAtSpiPaths.Cache, LinuxAtSpiInterfaces.Accessible, "GetRole"), "machine").ErrorName);
        Assert.Equal("org.freedesktop.DBus.Error.UnknownMethod", LinuxAtSpiCache.Handle(
            LinuxDBusMessage.MethodCall(":1.5", LinuxAtSpiPaths.Cache, LinuxAtSpiInterfaces.Cache, "GetChildren"), "machine").ErrorName);
    }

    static string MethodOut(XElement iface, string member) =>
        string.Concat(iface.Elements("method")
            .Single(m => (string?)m.Attribute("name") == member)
            .Elements("arg")
            .Where(arg => (string?)arg.Attribute("direction") == "out")
            .Select(arg => (string?)arg.Attribute("type") ?? ""));
}
