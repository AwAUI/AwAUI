using System;
using System.Collections.Generic;

namespace AwAUI.Linux.Shared;

/// <summary>
/// AT-SPI2 的 D-Bus 内省 XML 与方法回复签名的唯一来源。
/// <para>
/// 签名逐项对照 at-spi2-core 的 <c>xml/*.xml</c>（Accessible / Component / Action / Text /
/// EditableText / Value / Application）。<see cref="ReplySignatures"/> 是处理器必须遵守的
/// 出参签名；<see cref="EnsureReplySignature"/> 在运行期校验，单元测试则校验它与 XML 一致。
/// </para>
/// <para>X11 与 Wayland 的 AT-SPI 桥都用这里的 XML 回答 Introspect，并按同一张表校验回复。</para>
/// <para><see cref="CacheXml"/> 是 <see cref="LinuxAtSpiPaths.Cache"/> 单独的契约，回复签名同在一张表里。</para>
/// </summary>
internal static class LinuxAtSpiIntrospection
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

    /// <summary>Cache.GetItems 的条目签名（at-spi2-core 2.x 的 <c>CACHE_ITEM_SIGNATURE</c>）。</summary>
    public const string CacheItemSignature = "((so)(so)(so)iiassusau)";

    /// <summary>
    /// <see cref="LinuxAtSpiPaths.Cache"/> 上的内省 XML：只有 Introspectable、Peer 与 org.a11y.atspi.Cache。
    /// 可访问对象路径不实现 Cache，所以它与 <see cref="Xml"/> 分开。
    /// </summary>
    public const string CacheXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<!DOCTYPE node PUBLIC \"-//freedesktop//DTD D-BUS Object Introspection 1.0//EN\"\n" +
        " \"http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd\">\n" +
        "<node name=\"/org/a11y/atspi/cache\">\n" +
        "  <interface name=\"org.freedesktop.DBus.Introspectable\">\n" +
        "    <method name=\"Introspect\"><arg direction=\"out\" type=\"s\"/></method>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.freedesktop.DBus.Peer\">\n" +
        "    <method name=\"Ping\"/>\n" +
        "    <method name=\"GetMachineId\"><arg direction=\"out\" type=\"s\"/></method>\n" +
        "  </interface>\n" +
        "  <interface name=\"org.a11y.atspi.Cache\">\n" +
        "    <method name=\"GetItems\"><arg direction=\"out\" type=\"a" + CacheItemSignature + "\"/></method>\n" +
        "    <signal name=\"AddAccessible\"><arg type=\"" + CacheItemSignature + "\"/></signal>\n" +
        "    <signal name=\"RemoveAccessible\"><arg type=\"(so)\"/></signal>\n" +
        "  </interface>\n" +
        "</node>\n";

    static readonly Dictionary<string, string> s_replySignatures = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Key(LinuxAtSpiInterfaces.Introspectable, "Introspect")] = "s",
        [Key(LinuxAtSpiInterfaces.Peer, "Ping")] = "",
        [Key(LinuxAtSpiInterfaces.Peer, "GetMachineId")] = "s",
        [Key(LinuxAtSpiInterfaces.Properties, "Get")] = "v",
        [Key(LinuxAtSpiInterfaces.Properties, "GetAll")] = "a{sv}",
        [Key(LinuxAtSpiInterfaces.Properties, "Set")] = "",

        [Key(LinuxAtSpiInterfaces.Accessible, "GetChildren")] = "a(so)",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetChildAtIndex")] = "(so)",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetIndexInParent")] = "i",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetRole")] = "u",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetRoleName")] = "s",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetLocalizedRoleName")] = "s",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetState")] = "au",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetAttributes")] = "a{ss}",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetApplication")] = "(so)",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetInterfaces")] = "as",
        [Key(LinuxAtSpiInterfaces.Accessible, "GetRelationSet")] = "a(ua(so))",

        [Key(LinuxAtSpiInterfaces.Application, "GetLocale")] = "s",
        [Key(LinuxAtSpiInterfaces.Application, "GetApplicationBusAddress")] = "s",

        [Key(LinuxAtSpiInterfaces.Component, "GetExtents")] = "(iiii)",
        [Key(LinuxAtSpiInterfaces.Component, "Contains")] = "b",
        [Key(LinuxAtSpiInterfaces.Component, "GetAccessibleAtPoint")] = "(so)",
        [Key(LinuxAtSpiInterfaces.Component, "GrabFocus")] = "b",
        [Key(LinuxAtSpiInterfaces.Component, "GetPosition")] = "ii",
        [Key(LinuxAtSpiInterfaces.Component, "GetSize")] = "ii",
        [Key(LinuxAtSpiInterfaces.Component, "GetLayer")] = "u",
        [Key(LinuxAtSpiInterfaces.Component, "GetMDIZOrder")] = "n",
        [Key(LinuxAtSpiInterfaces.Component, "ScrollTo")] = "b",
        [Key(LinuxAtSpiInterfaces.Component, "ScrollToPoint")] = "b",

        [Key(LinuxAtSpiInterfaces.Action, "GetActions")] = "a(sss)",
        [Key(LinuxAtSpiInterfaces.Action, "DoAction")] = "b",
        [Key(LinuxAtSpiInterfaces.Action, "GetName")] = "s",
        [Key(LinuxAtSpiInterfaces.Action, "GetDescription")] = "s",
        [Key(LinuxAtSpiInterfaces.Action, "GetLocalizedName")] = "s",
        [Key(LinuxAtSpiInterfaces.Action, "GetKeyBinding")] = "s",

        [Key(LinuxAtSpiInterfaces.Text, "GetText")] = "s",
        [Key(LinuxAtSpiInterfaces.Text, "GetStringAtOffset")] = "sii",
        [Key(LinuxAtSpiInterfaces.Text, "GetTextBeforeOffset")] = "sii",
        [Key(LinuxAtSpiInterfaces.Text, "GetTextAtOffset")] = "sii",
        [Key(LinuxAtSpiInterfaces.Text, "GetTextAfterOffset")] = "sii",
        [Key(LinuxAtSpiInterfaces.Text, "GetCharacterAtOffset")] = "i",
        [Key(LinuxAtSpiInterfaces.Text, "GetAttributeValue")] = "s",
        [Key(LinuxAtSpiInterfaces.Text, "GetAttributes")] = "a{ss}ii",
        [Key(LinuxAtSpiInterfaces.Text, "GetDefaultAttributes")] = "a{ss}",
        [Key(LinuxAtSpiInterfaces.Text, "GetCharacterExtents")] = "iiii",
        [Key(LinuxAtSpiInterfaces.Text, "GetOffsetAtPoint")] = "i",
        [Key(LinuxAtSpiInterfaces.Text, "GetNSelections")] = "i",
        [Key(LinuxAtSpiInterfaces.Text, "GetSelection")] = "ii",
        [Key(LinuxAtSpiInterfaces.Text, "AddSelection")] = "b",
        [Key(LinuxAtSpiInterfaces.Text, "RemoveSelection")] = "b",
        [Key(LinuxAtSpiInterfaces.Text, "SetSelection")] = "b",
        [Key(LinuxAtSpiInterfaces.Text, "GetRangeExtents")] = "iiii",
        [Key(LinuxAtSpiInterfaces.Text, "SetCaretOffset")] = "b",

        [Key(LinuxAtSpiInterfaces.EditableText, "SetTextContents")] = "b",
        [Key(LinuxAtSpiInterfaces.EditableText, "InsertText")] = "b",
        [Key(LinuxAtSpiInterfaces.EditableText, "CopyText")] = "",
        [Key(LinuxAtSpiInterfaces.EditableText, "CutText")] = "b",
        [Key(LinuxAtSpiInterfaces.EditableText, "DeleteText")] = "b",
        [Key(LinuxAtSpiInterfaces.EditableText, "PasteText")] = "b",

        [Key(LinuxAtSpiInterfaces.Cache, "GetItems")] = "a" + CacheItemSignature,
    };

    static string Key(string iface, string member) => iface + "." + member;

    /// <summary>方法与出参签名（多个出参按顺序拼接）。未实现的 AT-SPI 成员不在此表中。</summary>
    public static IReadOnlyDictionary<string, string> ReplySignatures => s_replySignatures;

    /// <summary>按接口 / 成员查询内省 XML 中声明的出参签名；未声明时返回 null。</summary>
    public static string? ReplySignature(string? iface, string? member)
        => s_replySignatures.TryGetValue(Key(iface ?? "", member ?? ""), out string? signature) ? signature : null;

    /// <summary>拼出回复体的 D-Bus 签名（多个出参按顺序拼接，无出参为空串）。</summary>
    public static string BodySignature(IReadOnlyList<LinuxDBusValue> body) => LinuxDBusSignature.Of(body);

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

/// <summary>
/// <see cref="LinuxAtSpiPaths.Cache"/> 上的 org.a11y.atspi.Cache（X11 / Wayland 共用的纯逻辑）。
/// <para>
/// libatspi 在发现应用时调用 GetItems 预取整棵树；对象不存在时它会在每个辅助技术客户端里打印
/// “AT-SPI: Error in GetItems … Unknown accessible object path” 警告。这里与 Qt 一样返回空数组：
/// 客户端因此不缓存任何节点，名称、角色、状态、子项都按需实时查询，不会因缺少 AddAccessible /
/// RemoveAccessible 信号而读到过期缓存。
/// </para>
/// </summary>
internal static class LinuxAtSpiCache
{
    public static bool IsCachePath(string? path) => string.Equals(path, LinuxAtSpiPaths.Cache, StringComparison.Ordinal);

    /// <summary>处理发往 Cache 路径的调用：Introspect / Peer / GetItems，其余为 UnknownMethod / UnknownInterface。</summary>
    public static LinuxDBusMessage Handle(LinuxDBusMessage call, string machineId)
    {
        string iface = call.Interface ?? "";
        string member = call.Member ?? "";
        switch (iface)
        {
            case LinuxAtSpiInterfaces.Cache when member == "GetItems":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.EmptyArray(LinuxAtSpiIntrospection.CacheItemSignature));
            case LinuxAtSpiInterfaces.Introspectable when member == "Introspect":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(LinuxAtSpiIntrospection.CacheXml));
            case LinuxAtSpiInterfaces.Peer when member == "Ping":
                return LinuxDBusMessage.MethodReturn(call.Serial);
            case LinuxAtSpiInterfaces.Peer when member == "GetMachineId":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(machineId ?? ""));
            case LinuxAtSpiInterfaces.Cache:
            case LinuxAtSpiInterfaces.Introspectable:
            case LinuxAtSpiInterfaces.Peer:
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod",
                    $"Unknown {iface} method '{member}'.");
            default:
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownInterface",
                    $"Interface '{iface}' is not implemented on {LinuxAtSpiPaths.Cache}.");
        }
    }
}
