#!/usr/bin/env python3
"""最小的 org.kde.StatusNotifierWatcher（会话总线），代替 KDE / GNOME 面板接收托盘注册。

实现规范要求的方法、属性与信号：RegisterStatusNotifierItem / RegisterStatusNotifierHost、
RegisteredStatusNotifierItems / IsStatusNotifierHostRegistered / ProtocolVersion、
StatusNotifierItemRegistered / Unregistered / HostRegistered。条目所有者掉线时自动注销。
每次注册追加一行 "<service><path>" 到 --items-file，供驱动脚本检查（例如 watcher 重启后的重新注册）。
"""
import argparse
import sys

from gi.repository import Gio, GLib

XML = """
<node>
  <interface name="org.kde.StatusNotifierWatcher">
    <method name="RegisterStatusNotifierItem"><arg type="s" direction="in"/></method>
    <method name="RegisterStatusNotifierHost"><arg type="s" direction="in"/></method>
    <property name="RegisteredStatusNotifierItems" type="as" access="read"/>
    <property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
    <property name="ProtocolVersion" type="i" access="read"/>
    <signal name="StatusNotifierItemRegistered"><arg type="s"/></signal>
    <signal name="StatusNotifierItemUnregistered"><arg type="s"/></signal>
    <signal name="StatusNotifierHostRegistered"/>
  </interface>
</node>
"""

PATH = "/StatusNotifierWatcher"
IFACE = "org.kde.StatusNotifierWatcher"


class Watcher:
    def __init__(self, items_file):
        self.items = []          # "service/path"
        self.owners = {}         # item -> 唯一连接名
        self.items_file = items_file
        self.conn = None

    def log(self, text):
        print("watcher: " + text, flush=True)

    def record(self, item):
        if self.items_file:
            with open(self.items_file, "a", encoding="utf-8") as f:
                f.write(item + "\n")

    def on_call(self, conn, sender, path, iface, method, params, invocation):
        if method == "RegisterStatusNotifierItem":
            arg = params.unpack()[0]
            # 规范：参数可以是服务名（路径默认 /StatusNotifierItem），也可以是对象路径（服务为调用方）
            if arg.startswith("/"):
                service, obj = sender, arg
            else:
                service, obj = arg, "/StatusNotifierItem"
            item = service + obj
            if item not in self.items:
                self.items.append(item)
                self.owners[item] = sender
            self.log("registered " + item + " (sender " + sender + ")")
            self.record(item)
            conn.emit_signal(None, PATH, IFACE, "StatusNotifierItemRegistered", GLib.Variant("(s)", (item,)))
            invocation.return_value(None)
        elif method == "RegisterStatusNotifierHost":
            conn.emit_signal(None, PATH, IFACE, "StatusNotifierHostRegistered", None)
            invocation.return_value(None)
        else:
            invocation.return_dbus_error("org.freedesktop.DBus.Error.UnknownMethod", method)

    def on_get(self, conn, sender, path, iface, prop):
        if prop == "RegisteredStatusNotifierItems":
            return GLib.Variant("as", self.items)
        if prop == "IsStatusNotifierHostRegistered":
            return GLib.Variant("b", True)
        if prop == "ProtocolVersion":
            return GLib.Variant("i", 0)
        return None

    def on_owner_changed(self, conn, sender, path, iface, signal, params):
        name, old, new = params.unpack()
        if new:
            return
        for item, owner in list(self.owners.items()):
            if owner == name or item.startswith(name + "/"):
                self.items.remove(item)
                del self.owners[item]
                self.log("unregistered " + item)
                conn.emit_signal(None, PATH, IFACE, "StatusNotifierItemUnregistered", GLib.Variant("(s)", (item,)))

    def on_bus(self, conn, name):
        self.conn = conn
        info = Gio.DBusNodeInfo.new_for_xml(XML).interfaces[0]
        conn.register_object(PATH, info, self.on_call, self.on_get, None)
        conn.signal_subscribe("org.freedesktop.DBus", "org.freedesktop.DBus", "NameOwnerChanged",
                              "/org/freedesktop/DBus", None, Gio.DBusSignalFlags.NONE, self.on_owner_changed)

    def on_name(self, conn, name):
        self.log("owns " + name)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--items-file")
    args = parser.parse_args()
    watcher = Watcher(args.items_file)
    Gio.bus_own_name(Gio.BusType.SESSION, "org.kde.StatusNotifierWatcher", Gio.BusNameOwnerFlags.NONE,
                     watcher.on_bus, watcher.on_name, lambda c, n: (print("watcher: lost name", flush=True), sys.exit(1)))
    GLib.MainLoop().run()


if __name__ == "__main__":
    main()
