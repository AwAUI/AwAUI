#!/usr/bin/env python3
"""从会话总线检查探针应用的托盘：StatusNotifierItem 注册与属性、com.canonical.dbusmenu 菜单。

与面板（KDE Plasma / GNOME AppIndicator 扩展 / waybar）读取托盘的方式一致：
经 StatusNotifierWatcher.RegisteredStatusNotifierItems 找到条目，读 org.kde.StatusNotifierItem 属性，
再对 Menu 属性指向的对象调用 GetLayout / AboutToShow / Event，并监听 LayoutUpdated。
"""
import argparse

from gi.repository import Gio, GLib

from checklib import Checks, ProbeLog, pump, pump_until

SNI = "org.kde.StatusNotifierItem"
MENU = "com.canonical.dbusmenu"


def call(bus, dest, path, iface, method, params=None, reply=None, timeout=3000):
    return bus.call_sync(dest, path, iface, method, params, reply and GLib.VariantType.new(reply),
                         Gio.DBusCallFlags.NONE, timeout, None).unpack()


def labels(layout):
    """GetLayout 的 (ia{sv}av) 节点 → [(id, label, props)]（只展开顶层子项）。"""
    _, _, children = layout
    out = []
    for child in children:
        cid, props, _ = child
        out.append((cid, props.get("label", ""), props))
    return out


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--log", required=True)
    parser.add_argument("--backend", default="?")
    args = parser.parse_args()
    log = ProbeLog(args.log)
    c = Checks("StatusNotifierItem + DBusMenu (%s)" % args.backend)
    bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)

    # ---------------------------------------------------------------- 注册
    items = []

    def registered():
        nonlocal items
        try:
            items = call(bus, "org.kde.StatusNotifierWatcher", "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties",
                         "Get", GLib.Variant("(ss)", ("org.kde.StatusNotifierWatcher", "RegisteredStatusNotifierItems")))[0]
        except GLib.Error:
            items = []
        return bool(items)

    c.check(pump_until(registered, 10), "the tray item registered with the StatusNotifierWatcher", items)
    if not items:
        c.finish()
    item = items[0]
    service, _, rest = item.partition("/")
    path = "/" + rest if rest else "/StatusNotifierItem"
    c.check(service.startswith("org.kde.StatusNotifierItem-"), "the item uses a well-known StatusNotifierItem-<pid>-<n> name", service)
    owner = call(bus, "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner",
                 GLib.Variant("(s)", (service,)))[0]
    c.check(owner.startswith(":"), "the item name has an owner on the session bus", owner)

    xml = call(bus, service, path, "org.freedesktop.DBus.Introspectable", "Introspect")[0]
    info = Gio.DBusNodeInfo.new_for_xml(xml)
    sni = info.lookup_interface(SNI)
    c.check(sni is not None, "Introspect advertises org.kde.StatusNotifierItem")

    # ---------------------------------------------------------------- 属性
    props = call(bus, service, path, "org.freedesktop.DBus.Properties", "GetAll", GLib.Variant("(s)", (SNI,)))[0]
    print("  properties: " + ", ".join(sorted(props)), flush=True)
    c.check(props.get("Title") == "AwAUI probe", "Title", props.get("Title"))
    c.check(props.get("Status") == "Active", "Status is Active", props.get("Status"))
    c.check(props.get("Category") == "ApplicationStatus", "Category", props.get("Category"))
    tip = props.get("ToolTip")
    c.check(isinstance(tip, tuple) and len(tip) == 4 and tip[2] == "AwAUI probe tooltip", "ToolTip (sa(iiay)ss) carries the text", tip)
    pix = props.get("IconPixmap") or []
    ok_pix = len(pix) == 1 and pix[0][0] == 16 and pix[0][1] == 16 and len(pix[0][2]) == 16 * 16 * 4
    c.check(ok_pix, "IconPixmap has one 16x16 ARGB32 image", [(p[0], p[1], len(p[2])) for p in pix])
    if ok_pix:
        data = bytes(pix[0][2])
        c.check(data[:4] == b"\xff\xff\x00\x00" and data == data[:4] * 256,
                "IconPixmap pixels are big-endian ARGB (opaque red = FF FF 00 00)", data[:8].hex())
    c.check(props.get("Menu") == "/MenuBar", "Menu points at the dbusmenu object", props.get("Menu"))
    # 每个属性也能单独 Get（面板在 NewTitle 等信号之后逐个读取）
    title = call(bus, service, path, "org.freedesktop.DBus.Properties", "Get", GLib.Variant("(ss)", (SNI, "Title")))[0]
    c.check(title == "AwAUI probe", "Properties.Get(Title)", title)
    for name in ("Id", "IconName", "ItemIsMenu", "WindowId"):
        c.check(name in props, "property %s is present" % name, props.get(name))

    # ---------------------------------------------------------------- Activate
    log.mark()
    call(bus, service, path, SNI, "Activate", GLib.Variant("(ii)", (10, 10)))
    c.check(log.wait_for("PROBE tray-activate"), "Activate(x, y) raises TrayIcon.Clicked")

    # ---------------------------------------------------------------- DBusMenu
    menu_path = props.get("Menu") or "/MenuBar"
    mxml = call(bus, service, menu_path, "org.freedesktop.DBus.Introspectable", "Introspect")[0]
    c.check(Gio.DBusNodeInfo.new_for_xml(mxml).lookup_interface(MENU) is not None, "Introspect on the menu advertises com.canonical.dbusmenu")
    version = call(bus, service, menu_path, "org.freedesktop.DBus.Properties", "Get", GLib.Variant("(ss)", (MENU, "Version")))[0]
    c.check(version >= 3, "dbusmenu Version property", version)

    layout_updates = []
    sub = bus.signal_subscribe(service, MENU, "LayoutUpdated", menu_path, None, Gio.DBusSignalFlags.NONE,
                               lambda *a: layout_updates.append(a[5].unpack()))
    prop_updates = []
    sub2 = bus.signal_subscribe(service, MENU, "ItemsPropertiesUpdated", menu_path, None, Gio.DBusSignalFlags.NONE,
                                lambda *a: prop_updates.append(a[5].unpack()))

    need = call(bus, service, menu_path, MENU, "AboutToShow", GLib.Variant("(i)", (0,)))[0]
    c.check(need in (True, False), "AboutToShow(0) answers", need)
    revision, layout = call(bus, service, menu_path, MENU, "GetLayout", GLib.Variant("(iias)", (0, -1, [])))
    entries = labels(layout)
    print("  layout rev %d: %s" % (revision, [(i, l) for i, l, _ in entries]), flush=True)
    texts = [l for _, l, _ in entries]
    c.check(texts[:3] == ["Ping", "Add item", "Checked"] and texts[-1] == "Quit", "GetLayout returns the menu items in order", texts)
    sep = [p for _, _, p in entries if p.get("type") == "separator"]
    c.check(len(sep) == 1, "the separator is exposed with type=separator")
    checked = [p for _, l, p in entries if l == "Checked"]
    c.check(checked and checked[0].get("toggle-type") == "checkmark" and checked[0].get("toggle-state") == 1,
            "the checked item has toggle-type=checkmark and toggle-state=1", checked and checked[0])
    ids = {l: i for i, l, _ in entries}

    group = call(bus, service, menu_path, MENU, "GetGroupProperties", GLib.Variant("(aias)", ([ids["Ping"]], ["label"])))[0]
    c.check(group and group[0][1].get("label") == "Ping", "GetGroupProperties returns the label", group)

    log.mark()
    call(bus, service, menu_path, MENU, "Event", GLib.Variant("(isvu)", (ids["Ping"], "clicked", GLib.Variant("s", ""), 0)))
    c.check(log.wait_for("PROBE tray-menu ping"), "Event(id, 'clicked') triggers the menu item")

    log.mark()
    del layout_updates[:]
    call(bus, service, menu_path, MENU, "Event", GLib.Variant("(isvu)", (ids["Add item"], "clicked", GLib.Variant("s", ""), 0)))
    c.check(log.wait_for("PROBE tray-menu add-item Extra 1"), "Event('clicked') on 'Add item' runs the handler")
    c.check(pump_until(lambda: layout_updates, 3), "LayoutUpdated fires after the menu structure changes", layout_updates)
    revision2, layout2 = call(bus, service, menu_path, MENU, "GetLayout", GLib.Variant("(iias)", (0, -1, [])))
    texts2 = [l for _, l, _ in labels(layout2)]
    c.check("Extra 1" in texts2, "GetLayout returns the new item", texts2)
    c.check(revision2 > revision, "the layout revision increases", (revision, revision2))
    if layout_updates:
        c.check(layout_updates[-1][0] == revision2, "LayoutUpdated carries the new revision", layout_updates[-1])
    ids2 = {l: i for i, l, _ in labels(layout2)}
    c.check(all(ids2.get(k) == v for k, v in ids.items()), "existing items keep their ids across a rebuild",
            {k: (v, ids2.get(k)) for k, v in ids.items()})

    log.mark()
    res = call(bus, service, menu_path, MENU, "EventGroup",
               GLib.Variant("(a(isvu))", ([(ids2["Extra 1"], "clicked", GLib.Variant("s", ""), 0)],)))
    c.check(log.wait_for("PROBE tray-menu Extra 1"), "EventGroup('clicked') triggers the new item", res)

    bus.signal_unsubscribe(sub)
    bus.signal_unsubscribe(sub2)
    pump(0.1)
    c.finish()


if __name__ == "__main__":
    main()
