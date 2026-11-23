using System;
using System.Collections.Generic;
using System.Text;

namespace AwAUI.X11;

/// <summary>
/// AT-SPI2 的 D-Bus 内省 XML 与方法回复签名的唯一来源。
/// <para>
/// 签名逐项对照 at-spi2-core 的 <c>xml/*.xml</c>（Accessible / Component / Action / Text /
/// EditableText / Value / Application）。<see cref="ReplySignatures"/> 是处理器必须遵守的
/// 出参签名；<see cref="EnsureReplySignature"/> 在运行期校验，单元测试则校验它与 XML 一致。
/// </para>
/// </summary>
internal static class X11AccessibilityIntrospection
{
    public const string Xml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<!DOCTYPE node PUBLIC \"-//freedesktop//DTD D-BUS Object Introspection 1.0//EN\"\n" +
        " \"http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd\">\n" +
        "<node name=\"/org/a11y/atspi/accessible/root\">\n" +
        "  <interface name=\"org.freedesktop.DBus.Introspectable\">\n" +
        "    <method name=\"Introspect\"><arg direction=\"out\" type=\"s\"/></method>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.freedesktop.DBus.Peer\">\n" +
        "    <method name=\"Ping\"/>\n" +
        "    <method name=\"GetMachineId\"><arg direction=\"out\" type=\"s\"/></method>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.freedesktop.DBus.Properties\">\n" +
        "    <method name=\"Get\"><arg direction=\"in\" type=\"s\"/><arg direction=\"in\" type=\"s\"/><arg direction=\"out\" type=\"v\"/></method>\n" +
        "    <method name=\"GetAll\"><arg direction=\"in\" type=\"s\"/><arg direction=\"out\" type=\"a{sv}\"/></method>\n" +
        "    <method name=\"Set\"><arg direction=\"in\" type=\"s\"/><arg direction=\"in\" type=\"s\"/><arg direction=\"in\" type=\"v\"/></method>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.a11y.atspi.Accessible\">\n" +
        "    <method name=\"GetChildren\"><arg direction=\"out\" type=\"a(so)\"/></method>\n" +
        "    <method name=\"GetChildAtIndex\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"(so)\"/></method>\n" +
        "    <method name=\"GetIndexInParent\"><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetRole\"><arg direction=\"out\" type=\"u\"/></method>\n" +
        "    <method name=\"GetRoleName\"><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <method name=\"GetLocalizedRoleName\"><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <method name=\"GetState\"><arg direction=\"out\" type=\"au\"/></method>\n" +
        "    <method name=\"GetAttributes\"><arg direction=\"out\" type=\"a{ss}\"/></method>\n" +
        "    <method name=\"GetApplication\"><arg direction=\"out\" type=\"(so)\"/></method>\n" +
        "    <method name=\"GetInterfaces\"><arg direction=\"out\" type=\"as\"/></method>\n" +
        "    <method name=\"GetRelationSet\"><arg direction=\"out\" type=\"a(ua(so))\"/></method>\n" +
        "    <property name=\"version\" type=\"u\" access=\"read\"/>\n" +
        "    <property name=\"Name\" type=\"s\" access=\"read\"/>\n" +
        "    <property name=\"Description\" type=\"s\" access=\"read\"/>\n" +
        "    <property name=\"Parent\" type=\"(so)\" access=\"read\"/>\n" +
        "    <property name=\"ChildCount\" type=\"i\" access=\"read\"/>\n" +
        "    <property name=\"Locale\" type=\"s\" access=\"read\"/>\n" +
        "    <property name=\"AccessibleId\" type=\"s\" access=\"read\"/>\n" +
        "    <property name=\"HelpText\" type=\"s\" access=\"read\"/>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.a11y.atspi.Application\">\n" +
        "    <method name=\"GetLocale\"><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <method name=\"GetApplicationBusAddress\"><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <property name=\"ToolkitName\" type=\"s\" access=\"read\"/>\n" +
        "    <property name=\"ToolkitVersion\" type=\"s\" access=\"read\"/>\n" +
        "    <property name=\"Version\" type=\"s\" access=\"read\"/>\n" +
        "    <property name=\"AtspiVersion\" type=\"s\" access=\"read\"/>\n" +
        "    <property name=\"InterfaceVersion\" type=\"u\" access=\"read\"/>\n" +
        "    <property name=\"Id\" type=\"i\" access=\"readwrite\"/>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.a11y.atspi.Component\">\n" +
        "    <method name=\"GetExtents\"><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"(iiii)\"/></method>\n" +
        "    <method name=\"Contains\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"GetAccessibleAtPoint\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"(so)\"/></method>\n" +
        "    <method name=\"GrabFocus\"><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"GetPosition\"><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetSize\"><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetLayer\"><arg direction=\"out\" type=\"u\"/></method>\n" +
        "    <method name=\"GetMDIZOrder\"><arg direction=\"out\" type=\"n\"/></method>\n" +
        "    <method name=\"ScrollTo\"><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"ScrollToPoint\"><arg direction=\"in\" type=\"u\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <property name=\"version\" type=\"u\" access=\"read\"/>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.a11y.atspi.Action\">\n" +
        "    <method name=\"GetActions\"><arg direction=\"out\" type=\"a(sss)\"/></method>\n" +
        "    <method name=\"DoAction\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"GetName\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <method name=\"GetDescription\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <method name=\"GetLocalizedName\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <method name=\"GetKeyBinding\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <property name=\"version\" type=\"u\" access=\"read\"/>\n" +
        "    <property name=\"NActions\" type=\"i\" access=\"read\"/>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.a11y.atspi.Value\">\n" +
        "    <property name=\"version\" type=\"u\" access=\"read\"/>\n" +
        "    <property name=\"CurrentValue\" type=\"d\" access=\"readwrite\"/>\n" +
        "    <property name=\"MinimumValue\" type=\"d\" access=\"read\"/>\n" +
        "    <property name=\"MaximumValue\" type=\"d\" access=\"read\"/>\n" +
        "    <property name=\"MinimumIncrement\" type=\"d\" access=\"read\"/>\n" +
        "    <property name=\"Text\" type=\"s\" access=\"read\"/>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.a11y.atspi.Text\">\n" +
        "    <method name=\"GetText\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <method name=\"GetStringAtOffset\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"s\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetTextBeforeOffset\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"s\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetTextAtOffset\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"s\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetTextAfterOffset\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"s\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetCharacterAtOffset\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetAttributeValue\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"s\"/><arg direction=\"out\" type=\"s\"/></method>\n" +
        "    <method name=\"GetAttributes\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"a{ss}\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetDefaultAttributes\"><arg direction=\"out\" type=\"a{ss}\"/></method>\n" +
        "    <method name=\"GetCharacterExtents\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetOffsetAtPoint\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetNSelections\"><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"GetSelection\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"AddSelection\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"RemoveSelection\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"SetSelection\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"GetRangeExtents\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"u\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/><arg direction=\"out\" type=\"i\"/></method>\n" +
        "    <method name=\"SetCaretOffset\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <property name=\"version\" type=\"u\" access=\"read\"/>\n" +
        "    <property name=\"CaretOffset\" type=\"i\" access=\"read\"/>\n" +
        "    <property name=\"CharacterCount\" type=\"i\" access=\"read\"/>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.a11y.atspi.EditableText\">\n" +
        "    <method name=\"SetTextContents\"><arg direction=\"in\" type=\"s\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"InsertText\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"s\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"CopyText\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/></method>\n" +
        "    <method name=\"CutText\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"DeleteText\"><arg direction=\"in\" type=\"i\"/><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <method name=\"PasteText\"><arg direction=\"in\" type=\"i\"/><arg direction=\"out\" type=\"b\"/></method>\n" +
        "    <property name=\"version\" type=\"u\" access=\"read\"/>\n" +
        "  </interface>\n" +
        "</node>\n";

    static readonly Dictionary<string, string> s_replySignatures = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Key(X11AccessibilityInterfaces.Introspectable, "Introspect")] = "s",
        [Key(X11AccessibilityInterfaces.Peer, "Ping")] = "",
        [Key(X11AccessibilityInterfaces.Peer, "GetMachineId")] = "s",
        [Key(X11AccessibilityInterfaces.Properties, "Get")] = "v",
        [Key(X11AccessibilityInterfaces.Properties, "GetAll")] = "a{sv}",
        [Key(X11AccessibilityInterfaces.Properties, "Set")] = "",

        [Key(X11AccessibilityInterfaces.Accessible, "GetChildren")] = "a(so)",
        [Key(X11AccessibilityInterfaces.Accessible, "GetChildAtIndex")] = "(so)",
        [Key(X11AccessibilityInterfaces.Accessible, "GetIndexInParent")] = "i",
        [Key(X11AccessibilityInterfaces.Accessible, "GetRole")] = "u",
        [Key(X11AccessibilityInterfaces.Accessible, "GetRoleName")] = "s",
        [Key(X11AccessibilityInterfaces.Accessible, "GetLocalizedRoleName")] = "s",
        [Key(X11AccessibilityInterfaces.Accessible, "GetState")] = "au",
        [Key(X11AccessibilityInterfaces.Accessible, "GetAttributes")] = "a{ss}",
        [Key(X11AccessibilityInterfaces.Accessible, "GetApplication")] = "(so)",
        [Key(X11AccessibilityInterfaces.Accessible, "GetInterfaces")] = "as",
        [Key(X11AccessibilityInterfaces.Accessible, "GetRelationSet")] = "a(ua(so))",

        [Key(X11AccessibilityInterfaces.Application, "GetLocale")] = "s",
        [Key(X11AccessibilityInterfaces.Application, "GetApplicationBusAddress")] = "s",

        [Key(X11AccessibilityInterfaces.Component, "GetExtents")] = "(iiii)",
        [Key(X11AccessibilityInterfaces.Component, "Contains")] = "b",
        [Key(X11AccessibilityInterfaces.Component, "GetAccessibleAtPoint")] = "(so)",
        [Key(X11AccessibilityInterfaces.Component, "GrabFocus")] = "b",
        [Key(X11AccessibilityInterfaces.Component, "GetPosition")] = "ii",
        [Key(X11AccessibilityInterfaces.Component, "GetSize")] = "ii",
        [Key(X11AccessibilityInterfaces.Component, "GetLayer")] = "u",
        [Key(X11AccessibilityInterfaces.Component, "GetMDIZOrder")] = "n",
        [Key(X11AccessibilityInterfaces.Component, "ScrollTo")] = "b",
        [Key(X11AccessibilityInterfaces.Component, "ScrollToPoint")] = "b",

        [Key(X11AccessibilityInterfaces.Action, "GetActions")] = "a(sss)",
        [Key(X11AccessibilityInterfaces.Action, "DoAction")] = "b",
        [Key(X11AccessibilityInterfaces.Action, "GetName")] = "s",
        [Key(X11AccessibilityInterfaces.Action, "GetDescription")] = "s",
        [Key(X11AccessibilityInterfaces.Action, "GetLocalizedName")] = "s",
        [Key(X11AccessibilityInterfaces.Action, "GetKeyBinding")] = "s",

        [Key(X11AccessibilityInterfaces.Text, "GetText")] = "s",
        [Key(X11AccessibilityInterfaces.Text, "GetStringAtOffset")] = "sii",
        [Key(X11AccessibilityInterfaces.Text, "GetTextBeforeOffset")] = "sii",
        [Key(X11AccessibilityInterfaces.Text, "GetTextAtOffset")] = "sii",
        [Key(X11AccessibilityInterfaces.Text, "GetTextAfterOffset")] = "sii",
        [Key(X11AccessibilityInterfaces.Text, "GetCharacterAtOffset")] = "i",
        [Key(X11AccessibilityInterfaces.Text, "GetAttributeValue")] = "s",
        [Key(X11AccessibilityInterfaces.Text, "GetAttributes")] = "a{ss}ii",
        [Key(X11AccessibilityInterfaces.Text, "GetDefaultAttributes")] = "a{ss}",
        [Key(X11AccessibilityInterfaces.Text, "GetCharacterExtents")] = "iiii",
        [Key(X11AccessibilityInterfaces.Text, "GetOffsetAtPoint")] = "i",
        [Key(X11AccessibilityInterfaces.Text, "GetNSelections")] = "i",
        [Key(X11AccessibilityInterfaces.Text, "GetSelection")] = "ii",
        [Key(X11AccessibilityInterfaces.Text, "AddSelection")] = "b",
        [Key(X11AccessibilityInterfaces.Text, "RemoveSelection")] = "b",
        [Key(X11AccessibilityInterfaces.Text, "SetSelection")] = "b",
        [Key(X11AccessibilityInterfaces.Text, "GetRangeExtents")] = "iiii",
        [Key(X11AccessibilityInterfaces.Text, "SetCaretOffset")] = "b",

        [Key(X11AccessibilityInterfaces.EditableText, "SetTextContents")] = "b",
        [Key(X11AccessibilityInterfaces.EditableText, "InsertText")] = "b",
        [Key(X11AccessibilityInterfaces.EditableText, "CopyText")] = "",
        [Key(X11AccessibilityInterfaces.EditableText, "CutText")] = "b",
        [Key(X11AccessibilityInterfaces.EditableText, "DeleteText")] = "b",
        [Key(X11AccessibilityInterfaces.EditableText, "PasteText")] = "b",
    };

    static string Key(string iface, string member) => iface + "." + member;

    /// <summary>方法与出参签名（多个出参按顺序拼接）。未实现的 AT-SPI 成员不在此表中。</summary>
    public static IReadOnlyDictionary<string, string> ReplySignatures => s_replySignatures;

    /// <summary>按接口 / 成员查询内省 XML 中声明的出参签名；未声明时返回 null。</summary>
    public static string? ReplySignature(string? iface, string? member)
        => s_replySignatures.TryGetValue(Key(iface ?? "", member ?? ""), out string? signature) ? signature : null;

    /// <summary>拼出回复体的 D-Bus 签名（多个出参按顺序拼接，无出参为空串）。</summary>
    public static string BodySignature(IReadOnlyList<DBusValue> body)
    {
        if (body.Count == 0) return "";
        var builder = new StringBuilder();
        for (int i = 0; i < body.Count; i++) builder.Append(body[i].Signature);
        return builder.ToString();
    }

    /// <summary>运行期校验：处理器实际回复的签名必须与内省 XML 声明一致。</summary>
    public static void EnsureReplySignature(string? iface, string? member, string actual)
    {
        string key = Key(iface ?? "", member ?? "");
        if (!s_replySignatures.TryGetValue(key, out string? expected))
            throw new InvalidOperationException($"No advertised reply signature for '{key}'.");
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Reply signature for '{key}' is '{actual}', but the introspection XML advertises '{expected}'.");
    }
}
