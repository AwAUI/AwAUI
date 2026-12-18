using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using AwAUI.X11;
using AwAUI.Linux.Shared;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// 内省 XML 与处理器回复签名的一致性：XML 是公开契约，<see cref="X11AccessibilityIntrospection.ReplySignatures"/>
/// 是处理器运行期校验所用的表，两者必须逐项相等。
/// </summary>
public class X11AccessibilityIntrospectionTests
{
    static XDocument ParseXml()
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(X11AccessibilityIntrospection.Xml), settings);
        return XDocument.Load(reader);
    }

    [Fact]
    public void Every_advertised_method_declares_the_reply_signature_the_handlers_use()
    {
        var advertised = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var iface in ParseXml().Descendants("interface"))
        {
            string ifaceName = (string?)iface.Attribute("name") ?? "";
            foreach (var method in iface.Elements("method"))
            {
                string member = (string?)method.Attribute("name") ?? "";
                string outSignature = string.Concat(method.Elements("arg")
                    .Where(arg => (string?)arg.Attribute("direction") == "out")
                    .Select(arg => (string?)arg.Attribute("type") ?? ""));
                string key = ifaceName + "." + member;
                Assert.True(X11AccessibilityIntrospection.ReplySignatures.TryGetValue(key, out string? actual),
                    $"Missing reply signature contract for {key}.");
                Assert.Equal(outSignature, actual);
                advertised[key] = outSignature;
            }
        }

        // 反向检查：表里不能有 XML 未声明的成员（否则处理器会实现客户端无法发现的私有契约）。
        foreach (var pair in X11AccessibilityIntrospection.ReplySignatures)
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
        X11AccessibilityIntrospection.EnsureReplySignature("org.a11y.atspi.Accessible", "GetState", "au");
        Assert.Throws<InvalidOperationException>(() =>
            X11AccessibilityIntrospection.EnsureReplySignature("org.a11y.atspi.Accessible", "GetState", "(uu)"));
        Assert.Throws<InvalidOperationException>(() =>
            X11AccessibilityIntrospection.EnsureReplySignature("org.a11y.atspi.Accessible", "NotAMethod", "s"));

        Assert.Equal("", X11AccessibilityIntrospection.BodySignature(Array.Empty<LinuxDBusValue>()));
        Assert.Equal("ii", X11AccessibilityIntrospection.BodySignature(
            new[] { LinuxDBusValue.Int32(1), LinuxDBusValue.Int32(2) }));
        Assert.Equal("au", X11AccessibilityIntrospection.BodySignature(new[]
        {
            LinuxDBusValue.Array("u", new[] { LinuxDBusValue.UInt32(1), LinuxDBusValue.UInt32(0) }),
        }));
    }

    static string MethodOut(XElement iface, string member) =>
        string.Concat(iface.Elements("method")
            .Single(m => (string?)m.Attribute("name") == member)
            .Elements("arg")
            .Where(arg => (string?)arg.Attribute("direction") == "out")
            .Select(arg => (string?)arg.Attribute("type") ?? ""));
}
