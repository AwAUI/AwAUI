using System.Linq;
using AwAUI.Linux.Shared;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// AT-SPI 层次：桌面 → 应用对象（ROLE_APPLICATION，<see cref="LinuxAtSpiPaths.Root"/>）→ 窗口（快照根，ROLE_FRAME）。
/// 以前快照根直接以 frame 角色挂在桌面下，真实的 Orca 因此找不到顶层窗口（“could not find top-level object”），
/// 把获得焦点的文本框当成活动窗口，也从不播报窗口标题（容器里用 Orca 实测发现）。
/// </summary>
public class LinuxAtSpiApplicationObjectTests
{
    const string Bus = ":1.42";

    static LinuxDBusMessage Call(string iface, string member, params LinuxDBusValue[] body) =>
        LinuxDBusMessage.MethodCall(Bus, LinuxAtSpiPaths.Root, iface, member, body);

    static LinuxDBusMessage Handle(LinuxDBusMessage call, bool hasWindow = true)
    {
        int id = 0;
        return Handle(call, ref id, hasWindow);
    }

    static LinuxDBusMessage Handle(LinuxDBusMessage call, ref int applicationId, bool hasWindow = true)
    {
        var reply = LinuxAtSpiApplicationObject.Handle(call, Bus, "probe-app", hasWindow, ref applicationId);
        if (reply.Type == LinuxDBusMessageType.MethodReturn)
            LinuxAtSpiIntrospection.EnsureReplySignature(call.Interface, call.Member, LinuxAtSpiIntrospection.BodySignature(reply.Body));
        return reply;
    }

    [Fact]
    public void Application_object_has_the_application_role_and_the_window_as_its_only_child()
    {
        Assert.Equal((uint)LinuxAtSpiRoles.Application, Handle(Call(LinuxAtSpiInterfaces.Accessible, "GetRole")).Body[0].AsUInt32());
        Assert.Equal("application", Handle(Call(LinuxAtSpiInterfaces.Accessible, "GetRoleName")).Body[0].AsString());

        var children = Handle(Call(LinuxAtSpiInterfaces.Accessible, "GetChildren")).Body[0].Items;
        var window = Assert.Single(children);
        Assert.Equal(Bus, window.Items[0].AsString());
        Assert.Equal(LinuxAtSpiPaths.Window, window.Items[1].AsString());
        Assert.Equal(LinuxAtSpiPaths.Window,
            Handle(Call(LinuxAtSpiInterfaces.Accessible, "GetChildAtIndex", LinuxDBusValue.Int32(0))).Body[0].Items[1].AsString());
        Assert.Equal("/org/a11y/atspi/null",
            Handle(Call(LinuxAtSpiInterfaces.Accessible, "GetChildAtIndex", LinuxDBusValue.Int32(1))).Body[0].Items[1].AsString());
        Assert.Empty(Handle(Call(LinuxAtSpiInterfaces.Accessible, "GetChildren"), hasWindow: false).Body[0].Items);

        Assert.Equal(new[] { LinuxAtSpiInterfaces.Accessible, LinuxAtSpiInterfaces.Application },
            Handle(Call(LinuxAtSpiInterfaces.Accessible, "GetInterfaces")).Body[0].Items.Select(v => v.AsString()));
        Assert.Equal(LinuxAtSpiPaths.Root, Handle(Call(LinuxAtSpiInterfaces.Accessible, "GetApplication")).Body[0].Items[1].AsString());
        Assert.Equal(-1, Handle(Call(LinuxAtSpiInterfaces.Accessible, "GetIndexInParent")).Body[0].AsInt32());

        // 应用对象不是可见控件：没有 Component，坐标查询走窗口
        Assert.Equal("org.freedesktop.DBus.Error.UnknownInterface",
            Handle(Call(LinuxAtSpiInterfaces.Component, "GetExtents", LinuxDBusValue.UInt32(0))).ErrorName);
    }

    [Fact]
    public void Application_properties_name_the_app_point_at_the_registry_and_accept_the_registry_id()
    {
        LinuxDBusValue Get(string iface, string property) =>
            Handle(Call(LinuxAtSpiInterfaces.Properties, "Get", LinuxDBusValue.String(iface), LinuxDBusValue.String(property))).Body[0].Inner!;

        Assert.Equal("probe-app", Get(LinuxAtSpiInterfaces.Accessible, "Name").AsString());
        Assert.Equal(1, Get(LinuxAtSpiInterfaces.Accessible, "ChildCount").AsInt32());
        var parent = Get(LinuxAtSpiInterfaces.Accessible, "Parent");
        Assert.Equal(LinuxAtSpiInterfaces.Registry, parent.Items[0].AsString());
        Assert.Equal(LinuxAtSpiPaths.Root, parent.Items[1].AsString());
        Assert.Equal("AwAUI", Get(LinuxAtSpiInterfaces.Application, "ToolkitName").AsString());

        var all = Handle(Call(LinuxAtSpiInterfaces.Properties, "GetAll", LinuxDBusValue.String(LinuxAtSpiInterfaces.Accessible))).Body[0];
        Assert.Equal(LinuxAtSpiProperties.Names(LinuxAtSpiInterfaces.Accessible),
            all.Items.Select(entry => entry.Items[0].AsString()));

        int applicationId = 0;
        var set = Handle(Call(LinuxAtSpiInterfaces.Properties, "Set", LinuxDBusValue.String(LinuxAtSpiInterfaces.Application),
            LinuxDBusValue.String("Id"), LinuxDBusValue.Variant(LinuxDBusValue.Int32(9))), ref applicationId);
        Assert.Equal(LinuxDBusMessageType.MethodReturn, set.Type);
        Assert.Equal(9, applicationId);
        Assert.Equal(9, Handle(Call(LinuxAtSpiInterfaces.Properties, "Get", LinuxDBusValue.String(LinuxAtSpiInterfaces.Application),
            LinuxDBusValue.String("Id")), ref applicationId).Body[0].Inner!.AsInt32());
        Assert.Equal("org.freedesktop.DBus.Error.PropertyReadOnly",
            Handle(Call(LinuxAtSpiInterfaces.Properties, "Set", LinuxDBusValue.String(LinuxAtSpiInterfaces.Value),
                LinuxDBusValue.String("CurrentValue"), LinuxDBusValue.Variant(LinuxDBusValue.Double(1)))).ErrorName);
    }

    [Fact]
    public void Window_is_named_by_its_title_and_reports_active_only_while_the_platform_window_is_active()
    {
        var root = new AccessibilityNodeSnapshot { Id = "root", Role = "root", ChildIds = new[] { "field" } };
        Assert.True(LinuxAtSpiProperties.TryGet(LinuxAtSpiInterfaces.Accessible, "Name", root, true, "AwAUI runtime probe", 0,
            LinuxAtSpiApplicationObject.RegistryReference, out var name));
        Assert.Equal("AwAUI runtime probe", name!.AsString());
        Assert.True(LinuxAtSpiProperties.TryGet(LinuxAtSpiInterfaces.Accessible, "Name", root, true, null, 0,
            LinuxAtSpiApplicationObject.RegistryReference, out var fallback));
        Assert.Equal("AwAUI", fallback!.AsString());
        Assert.Equal((int)LinuxAtSpiRoles.Frame, LinuxAtSpiMapping.Role("root"));

        Assert.True(LinuxAtSpiMapping.WindowStates(root, windowActive: true).IsSet(LinuxAtSpiStates.Active));
        Assert.False(LinuxAtSpiMapping.WindowStates(root, windowActive: false).IsSet(LinuxAtSpiStates.Active));
        Assert.True(LinuxAtSpiMapping.WindowStates(null, windowActive: false).IsSet(LinuxAtSpiStates.Showing));

        var signals = LinuxAtSpiSignals.WindowActivation(true, "AwAUI runtime probe");
        Assert.Equal(2, signals.Length);
        Assert.All(signals, s => Assert.Equal(LinuxAtSpiPaths.Window, s.Path));
        Assert.Equal((LinuxAtSpiInterfaces.EventObject, "StateChanged", "active", 1),
            (signals[0].Interface, signals[0].Member, signals[0].Body[0].AsString(), signals[0].Body[1].AsInt32()));
        Assert.Equal((LinuxAtSpiInterfaces.EventWindow, "Activate", "AwAUI runtime probe"),
            (signals[1].Interface, signals[1].Member, signals[1].Body[3].Inner!.AsString()));
        Assert.Equal("Deactivate", LinuxAtSpiSignals.WindowActivation(false, "t")[1].Member);
    }
}
