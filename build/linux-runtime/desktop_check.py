#!/usr/bin/env python3
"""在真实桌面会话（desktop-session.sh start 之后）里检查探针应用的托盘与分享，全部经真实宿主驱动。

  desktop_check.py tray                 托盘：真实 watcher 的注册、面板上可见的图标（截图找纯红像素）、
                                        点击图标触发 Activate、打开面板绘制的菜单并点 "Ping"、协议级 tray_check.py
  desktop_check.py share [--no-portal]  分享：从面板菜单点 "Share mail"，经 Email portal（或 AWAUI_NO_PORTAL=1 时 xdg-email）
                                        打开真实邮件程序，经 AT-SPI 读撰写窗口的主题、正文与附件

输入全部来自 xdotool（X11 会话里直接作用于 Xvfb，Wayland 会话里由嵌套合成器转发给 Wayland 客户端）。
截图写到 $LOG（xwd → PNG）。已知的第三方问题记为 KNOWN，不算失败（见 docs/platform-services.md）。
"""
import argparse
import os
import shutil
import subprocess
import sys
import time

import gi

gi.require_version("Atspi", "2.0")
from gi.repository import Atspi, Gio, GLib  # noqa: E402

from checklib import Checks, ProbeLog, pump_until  # noqa: E402

PROBE = os.environ.get("PROBE", "/probe/AwAUI.Linux.Runtime.Smoke")
DESKTOP = os.environ["AWAUI_DESKTOP"]
SESSION = os.environ["AWAUI_SESSION"]
MAILER = os.environ.get("AWAUI_MAILER", "thunderbird")
LOG = os.environ["AWAUI_LOG"]
# 探针的后端（desktop-session.sh 写入）：默认与会话类型相同（x11 / wayland），PROBE_BACKEND=gtk 启动的会话为 GTK 宿主后端，
# gtk3 为只让探针进程用 GTK 3 的 GTK 宿主后端（AWAUI_GTK3_MASK 目录里的假 libgtk-4.so.1 经 LD_LIBRARY_PATH 屏蔽 GTK 4）
BACKEND = os.environ.get("AWAUI_PROBE_BACKEND") or SESSION
GTK3_MASK = os.environ.get("AWAUI_GTK3_MASK", "")
# flatpak-run.sh：探针在 Flatpak 沙箱里运行（PROBE 指向 flatpak-probe.sh）
FLATPAK = os.environ.get("AWAUI_FLATPAK") == "1"
# snap-run.sh：探针在严格约束的 snap 里运行（PROBE 指向 /snap/bin/awaui-probe）。snap 看不到 /out，诊断日志写到
# AWAUI_DIAG_DIR（快照的 $SNAP_USER_COMMON，宿主上是同一路径），检查结束后复制到日志目录
SNAP = os.environ.get("AWAUI_SNAP") == "1"
DIAG_DIR = os.environ.get("AWAUI_DIAG_DIR") or os.environ["AWAUI_LOG"]
HOST = os.environ.get("HOST_DISPLAY", ":99")

SUBJECT = "AwAUI share Grüße"
BODY_LINES = ["Hello from AwAUI, it's a test.", "Second line", "https://example.com/awaui?a=1&b=2"]
ATTACHMENTS = ["report.txt", "second file.csv"]


class KnownChecks(Checks):
    """Checks + KNOWN：条件不成立时打印 KNOWN（已知的第三方行为），不计入失败。"""

    def known(self, condition, description, why):
        if condition:
            return self.check(True, description)
        print("  KNOWN " + description + "  (" + why + ")", flush=True)
        return False


def portal_version():
    """portal 后端（-kde / -gtk）的版本元组，取不到时为 (0,)。"""
    try:
        return tuple(int(p) for p in os.environ.get("AWAUI_PORTAL_BACKEND_VERSION", "").split("."))
    except ValueError:
        return (0,)


def xdotool(*args):
    subprocess.run(["xdotool", *map(str, args)], env=dict(os.environ, DISPLAY=HOST), check=False)


def screenshot(name):
    path = os.path.join(LOG, name + ".png")
    xwd = subprocess.run(["xwd", "-root", "-silent", "-display", HOST], capture_output=True, check=True).stdout
    subprocess.run(["convert", "xwd:-", path], input=xwd, check=True)
    return path


def find_red_icon():
    """截图里纯红（#FF0000）像素的包围盒中心：探针的托盘图标是 16×16 纯红，面板按自己的尺寸缩放。"""
    xwd = subprocess.run(["xwd", "-root", "-silent", "-display", HOST], capture_output=True, check=True).stdout
    ppm = subprocess.run(["convert", "xwd:-", "-depth", "8", "ppm:-"], input=xwd, capture_output=True, check=True).stdout
    # P6 头：魔数、宽、高、最大值，之间可能有 # 注释行（ImageMagick 会写 #xwdump）
    fields, pos = [], 0
    while len(fields) < 4:
        end = ppm.index(b"\n", pos)
        line = ppm[pos:end].split(b"#", 1)[0]
        fields += line.split()
        pos = end + 1
    w, h = int(fields[1]), int(fields[2])
    data = ppm[pos:]
    xs, ys = [], []
    for y in range(h):
        row = data[y * w * 3:(y + 1) * w * 3]
        start = 0
        while True:
            i = row.find(b"\xff\x00\x00", start)
            if i < 0:
                break
            if i % 3 == 0:
                xs.append(i // 3)
                ys.append(y)
            start = i + 1
    if len(xs) < 64:  # 少于 8×8 个像素不算图标
        return None
    return (min(xs) + max(xs)) // 2, (min(ys) + max(ys)) // 2, max(xs) - min(xs) + 1, max(ys) - min(ys) + 1


def keep_diag(log_name):
    """诊断日志不在日志目录里（snap）时复制过去。"""
    src = os.path.join(DIAG_DIR, log_name + "-awaui.log")
    if DIAG_DIR != LOG and os.path.exists(src):
        shutil.copyfile(src, os.path.join(LOG, log_name + "-awaui.log"))


def probe_backend_env():
    """探针选后端的环境变量：AWAUI_LINUX_BACKEND（gtk3 也是 gtk），gtk3 另把 LD_LIBRARY_PATH 指向屏蔽 GTK 4 的目录。"""
    env = {"AWAUI_LINUX_BACKEND": "gtk" if BACKEND == "gtk3" else BACKEND}
    if BACKEND == "gtk3" and GTK3_MASK:
        old = os.environ.get("LD_LIBRARY_PATH", "")
        env["LD_LIBRARY_PATH"] = GTK3_MASK + (":" + old if old else "")
    return env


def start_probe(extra_env, log_name):
    diag = os.path.join(DIAG_DIR, log_name + "-awaui.log")
    # 诊断日志按追加写：先删掉上一次运行（例如换邮件程序前）的内容，检查只看本次的 [Share] 行
    if os.path.exists(diag):
        os.remove(diag)
    env = dict(os.environ, AWAUI_LINUX_LOG=diag, **probe_backend_env())
    env.update(extra_env)
    out = open(os.path.join(LOG, log_name + ".log"), "w")
    proc = subprocess.Popen([PROBE, "--timeout", "900"], stdout=out, stderr=subprocess.STDOUT, env=env)
    log = ProbeLog(os.path.join(LOG, log_name + ".log"))
    return proc, log


def watcher_items(bus):
    try:
        return bus.call_sync("org.kde.StatusNotifierWatcher", "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties",
                             "Get", GLib.Variant("(ss)", ("org.kde.StatusNotifierWatcher", "RegisteredStatusNotifierItems")),
                             None, Gio.DBusCallFlags.NONE, 2000, None).unpack()[0]
    except GLib.Error:
        return []


def host_registered(bus):
    try:
        return bus.call_sync("org.kde.StatusNotifierWatcher", "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties",
                             "Get", GLib.Variant("(ss)", ("org.kde.StatusNotifierWatcher", "IsStatusNotifierHostRegistered")),
                             None, Gio.DBusCallFlags.NONE, 2000, None).unpack()[0]
    except GLib.Error:
        return False


def open_menu(icon):
    """KDE：右键打开 DBusMenu；GNOME AppIndicator：左键单击（等过双击间隔后打开菜单，双击才是 Activate）。"""
    x, y = icon[0], icon[1]
    xdotool("mousemove", x, y)
    time.sleep(0.3)
    xdotool("click", 3 if DESKTOP == "kde" else 1)
    time.sleep(1.5)


def activate(icon):
    """KDE：左键单击 → Activate；GNOME AppIndicator：有菜单时双击 → Activate。"""
    xdotool("mousemove", icon[0], icon[1])
    time.sleep(0.3)
    if DESKTOP == "kde":
        xdotool("click", 1)
    else:
        xdotool("click", "--repeat", 2, "--delay", 80, 1)


def choose_menu_item(downs):
    """键盘选菜单项：面板绘制的菜单打开后按 Down 若干次再回车。不可用的项不能获得焦点，按键会跳过它。"""
    for _ in range(downs):
        xdotool("key", "Down")
        time.sleep(0.15)
    xdotool("key", "Return")


def locate_icon(c, timeout=20):
    found = [None]

    def look():
        found[0] = find_red_icon()
        return found[0] is not None

    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline and not look():
        time.sleep(0.5)
    return found[0]


def probe_window_on_x11():
    """探针窗口是不是 X11 窗口：在会话客户端的 X 显示（Wayland 会话里是嵌套合成器的 Xwayland）上按标题查找。
    原生 Wayland 窗口（Wayland 后端，或 GDK 连 Wayland 的 GTK 后端）不在 X 显示上。"""
    r = subprocess.run(["xdotool", "search", "--name", "^AwAUI runtime probe$"], capture_output=True, text=True,
                       env=dict(os.environ), check=False)
    return bool(r.stdout.strip())


# ------------------------------------------------------------------------------------------------ tray
def run_tray():
    c = KnownChecks("tray via real host (%s/%s, %s backend)" % (DESKTOP, SESSION, BACKEND))
    bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
    c.check(host_registered(bus), "the real StatusNotifierWatcher reports a registered host (%s)"
            % ("plasmashell system tray" if DESKTOP == "kde" else "AppIndicator extension"))
    proc, log = start_probe({}, "app")
    try:
        c.check(log.wait_for("PROBE window-ready", 30, since_mark=False), "the probe opened its window")
        if FLATPAK or SNAP:
            c.check(log.wait_for("sandbox=" + ("flatpak" if FLATPAK else "snap"), 5, since_mark=False),
                    "the probe runs inside the %s sandbox" % ("Flatpak" if FLATPAK else "snap"),
                    [l for l in log.text().splitlines() if l.startswith("PROBE platform")])
        if BACKEND in ("gtk", "gtk3"):
            needle = "PROBE platform Linux GTK3" if BACKEND == "gtk3" else "PROBE platform Linux GTK"
            c.check(log.wait_for(needle, 5, since_mark=False),
                    "the probe runs on the GTK host backend" + (" with GTK 3" if BACKEND == "gtk3" else ""),
                    [l for l in log.text().splitlines() if l.startswith("PROBE platform")])
        c.check(log.wait_for("PROBE tray created type=LinuxSniTrayIcon", 5, since_mark=False),
                "the probe created an SNI tray icon (watcher was present at startup)")
        items = []
        c.check(pump_until(lambda: bool(items.extend(watcher_items(bus)) or items), 10),
                "the real watcher lists the item", items)
        time.sleep(2)
        icon = locate_icon(c)
        screenshot("tray-icon")
        c.check(icon is not None, "the panel draws the icon (red pixels in the screenshot)", icon)
        # 窗口此时已显示（window-ready 早于映射）：X11 窗口在会话的 X 显示上，原生 Wayland 窗口不在
        want_x11 = SESSION == "x11" or BACKEND == "x11"
        on_x11 = pump_until(probe_window_on_x11, 5) if want_x11 else probe_window_on_x11()
        c.check(on_x11 == want_x11, "the probe window is a%s window" % (("n X11" if want_x11 else " native Wayland")))
        if icon is None:
            c.finish()

        log.mark()
        activate(icon)
        c.check(log.wait_for("PROBE tray-activate", 5), "clicking the panel icon calls Activate -> TrayIcon.Clicked")
        time.sleep(1)

        open_menu(icon)
        screenshot("tray-menu")
        log.mark()
        choose_menu_item(1)  # Ping
        c.check(log.wait_for("PROBE tray-menu ping", 5), "choosing 'Ping' in the panel's menu runs the item's handler")
        time.sleep(1)

        open_menu(icon)
        log.mark()
        choose_menu_item(2)  # Add item
        c.check(log.wait_for("PROBE tray-menu add-item Extra 1", 5), "choosing 'Add item' runs the handler")
        time.sleep(1)
        open_menu(icon)
        screenshot("tray-menu-updated")
        # Ping, Add item, Checked, (Disabled 跳过), Share mail, Extra 1
        log.mark()
        choose_menu_item(5)
        c.check(log.wait_for("PROBE tray-menu Extra 1", 5),
                "the item added at runtime is shown and chosen; keyboard navigation skips the disabled item")
        c.check("tray-menu disabled" not in log.text(), "the disabled item never ran its handler")
        xdotool("key", "Escape")
    finally:
        proc.terminate()
        proc.wait(10)
        keep_diag("app")
    c.finish()


def run_tray_context():
    """没有菜单、订阅了 ContextRequested 的图标（PROBE_TRAY_CONTEXT=1）。KDE：右键 → ContextRequested，运行中设置 / 清除菜单后
    面板跟着切换；GNOME AppIndicator 从不通知右键，只检查图标仍然显示（Menu 报 /NO_DBUSMENU 时扩展会隐藏它）。"""
    c = KnownChecks("tray ContextRequested via real host (%s/%s, %s backend)" % (DESKTOP, SESSION, BACKEND))
    proc, log = start_probe({"PROBE_TRAY_CONTEXT": "1"}, "app-context")

    def right_click(icon):
        xdotool("mousemove", icon[0], icon[1])
        time.sleep(0.3)
        log.mark()
        xdotool("click", 3)

    try:
        c.check(log.wait_for("PROBE tray created type=LinuxSniTrayIcon", 30, since_mark=False), "the probe created an SNI tray icon")
        time.sleep(3)
        icon = locate_icon(c)
        screenshot("tray-context-icon")
        c.check(icon is not None, "the panel draws an icon that has no menu", icon)
        if icon is not None and DESKTOP == "kde":
            # 先切换菜单再右键：Plasma 在 /NO_DBUSMENU 下的每次右键都留下一个等待菜单就绪的任务，之后设置 Menu 时
            # 它会立刻弹出菜单（Plasma 自身的行为），接下来的右键反而把菜单关掉
            log.mark()
            activate(icon)
            c.check(log.wait_for("PROBE tray-menu-set", 5), "Clicked sets a menu at runtime")
            time.sleep(2)
            open_menu(icon)
            screenshot("tray-context-menu-set")
            log.mark()
            choose_menu_item(1)  # Ping
            c.check(log.wait_for("PROBE tray-menu ping", 5), "the panel shows the native menu once Menu is set (NewMenu)")
            c.check("PROBE tray-context" not in log.text(), "ContextRequested is not raised while Menu is set")
            time.sleep(1)

            log.mark()
            activate(icon)
            c.check(log.wait_for("PROBE tray-menu-cleared", 5), "Clicked clears the menu")
            time.sleep(2)
            right_click(icon)
            c.check(log.wait_for("PROBE tray-context", 5), "right-clicking the panel icon without a menu raises TrayIcon.ContextRequested")
            time.sleep(1)
            c.check(log.text().count("PROBE tray-context") == 1, "one right click raises it once")
    finally:
        proc.terminate()
        proc.wait(10)
        keep_diag("app-context")
    c.finish()


# ------------------------------------------------------------------------------------------------ share
def compose_window(timeout):
    """经 AT-SPI 找邮件程序的撰写窗口，返回 (窗口名, 节点列表[(role, name, text)])。
    一般按标题里的主题找；KMail 26 起撰写窗口的标题是启动参数 -qwindowtitle 给的 "KMail"，改按主题输入框的内容找。"""
    app_name = MAILER  # AT-SPI 应用名：thunderbird / evolution / kmail（Fedora 的 KMail 26 为 kmail2）
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        desk = Atspi.get_desktop(0)
        for i in range(desk.get_child_count()):
            app = desk.get_child_at_index(i)
            if app is None or app_name not in (app.get_name() or "").lower():
                continue
            for j in range(app.get_child_count()):
                win = app.get_child_at_index(j)
                name = (win and win.get_name()) or ""
                if SUBJECT in name:
                    nodes = []
                    walk(win, nodes, 0)
                    return name, nodes
                if MAILER == "kmail" and win is not None:
                    nodes = []
                    walk(win, nodes, 0)
                    if any(role == "text" and n.startswith("Subject") and t == SUBJECT for role, n, t in nodes):
                        return name, nodes
        time.sleep(1)
    return None, []


def text_of(o):
    try:
        t = o.get_text_iface()
        if t is None:
            return ""
        n = Atspi.Text.get_character_count(t)
        return Atspi.Text.get_text(t, 0, n) if n > 0 else ""
    except GLib.Error:
        return ""


def walk(o, out, depth):
    if depth > 60:
        return
    try:
        out.append((o.get_role_name(), o.get_name() or "", text_of(o)))
        n = o.get_child_count()
    except GLib.Error:
        return
    for i in range(n):
        child = o.get_child_at_index(i)
        if child is not None:
            walk(child, out, depth + 1)


def run_share(no_portal):
    route = "xdg-email" if no_portal else "Email portal"
    c = KnownChecks("share via %s -> %s (%s/%s, %s backend, %s %s)" % (route, MAILER, DESKTOP, SESSION, BACKEND,
                    "portal-kde" if DESKTOP == "kde" else "portal-gtk", os.environ.get("AWAUI_PORTAL_BACKEND_VERSION", "?")))
    subprocess.run(["pkill", "thunderbird"], check=False)
    subprocess.run(["pkill", "-x", "evolution"], check=False)
    subprocess.run(["pkill", "-x", "kmail"], check=False)
    time.sleep(1)
    for _ in range(50):  # KMail 退出前还要写 autosave
        if subprocess.run(["pgrep", "-x", "kmail"], capture_output=True, check=False).returncode != 0:
            break
        time.sleep(0.2)
    # KMail 被结束时把打开的撰写窗口存进 autosave，下次启动时恢复（同一主题、没有附件），检查会读到恢复的旧窗口：先清掉
    subprocess.run(["sh", "-c", "rm -rf \"$HOME/.local/share/kmail2/autosave\""], check=False)
    name = "app-xdgemail" if no_portal else "app-portal"
    proc, log = start_probe({"AWAUI_NO_PORTAL": "1"} if no_portal else {}, name)
    try:
        c.check(log.wait_for("PROBE window-ready", 30, since_mark=False), "the probe opened its window")
        time.sleep(2)
        icon = locate_icon(c)
        c.check(icon is not None, "the tray icon is on the panel", icon)
        if icon is None:
            c.finish()
        open_menu(icon)
        log.mark()
        choose_menu_item(4)  # Ping, Add item, Checked, (Disabled), Share mail
        if FLATPAK or SNAP:
            c.check("sandbox=" + ("flatpak" if FLATPAK else "snap") in log.text(),
                    "the probe runs inside the %s sandbox" % ("Flatpak" if FLATPAK else "snap"))
        c.check(log.wait_for("PROBE share supported=true", 5), "Platform.Share.IsSupported is true")
        c.check(log.wait_for("PROBE share result=", 30), "ShareAsync completed")
        result = log.text()[log.offset:].split("PROBE share result=")[-1].split()[0] if "PROBE share result=" in log.text() else "?"
        diag_file = os.path.join(DIAG_DIR, name + "-awaui.log")
        diag = open(diag_file, encoding="utf-8", errors="replace").read() if os.path.exists(diag_file) else ""
        used_portal = "Email portal v" in diag
        used_xdg = "Using xdg-email" in diag
        c.check(used_xdg if no_portal else used_portal, "the share went through " + route,
                [l for l in diag.splitlines() if "[Share]" in l])
        if FLATPAK and no_portal and "Invalid byte sequence in conversion input" in log.text():
            # 运行时的 /usr/bin/xdg-email 是 flatpak-xdg-utils（把参数转发给 Email portal），它不调用 setlocale，
            # GOption 按 C 字符集转换参数，含非 ASCII 字符（这里的主题 "Grüße"）时直接以 1 退出
            c.known(False, "the runtime's xdg-email composed the mail",
                    "flatpak-xdg-utils' xdg-email rejects non-ASCII arguments ('Invalid byte sequence in conversion input') "
                    "and exits 1, so ShareAsync returns %s" % result)
            c.finish()

        if SNAP and no_portal and used_xdg and result == "False":
            # 快照里的 /usr/bin/xdg-email 来自基础快照 core24，是 "exec snapctl user-open \"$@\"" 的垫片：
            # 它不认 --subject / --body / --attach（只有单个 mailto: URI 能经 snapd 的 userd 打开），以 1 退出
            c.known(False, "core24's xdg-email composed the mail",
                    "the base snap's xdg-email is a 'snapctl user-open' shim that rejects xdg-email options and exits 1, "
                    "so ShareAsync returns %s" % result)
            c.finish()

        title, nodes = compose_window(40)
        # 撰写窗口出现后邮件程序可能还在异步添加附件（KMail 先显示窗口，再逐个加入附件）：最多再等 10 秒，直到两个附件都出现
        deadline = time.monotonic() + 10
        while title is not None and time.monotonic() < deadline and not all(
                any(a in t or a in n for _, n, t in nodes) for a in ATTACHMENTS):
            time.sleep(1)
            title, nodes = compose_window(5)
        screenshot("share-%s-%s" % ("xdgemail" if no_portal else "portal", MAILER))
        c.check(title is not None, "%s opened a compose window %s" % (
            MAILER, "with the subject" if MAILER == "kmail" else "titled with the subject"), title)
        texts = [t for _, _, t in nodes if t] + [n for _, n, _ in nodes if n]
        blob = "\n".join(texts)
        with open(os.path.join(LOG, "compose-%s-%s.txt" % ("xdgemail" if no_portal else "portal", MAILER)), "w") as f:
            for role, n, t in nodes:
                if n or t:
                    f.write("[%s] %r %r\n" % (role, n, t))
            if MAILER == "kmail":
                # 记下 KMail 收到的 mailto: 命令行，区分是 portal / xdg-email 的编码问题还是 KMail 的解析问题
                ps = subprocess.run(["pgrep", "-a", "kmail"], capture_output=True, text=True, check=False).stdout
                f.write("\n# kmail command line\n" + ps)
        c.check(any(t == SUBJECT for _, _, t in nodes) or SUBJECT in blob, "the subject reached the compose window", SUBJECT)
        body_missing = [line for line in BODY_LINES if line not in blob]
        link = BODY_LINES[-1]
        if MAILER == "kmail" and body_missing == [link] and link.split("&")[0] in blob:
            # 两条路线交给 KMail 的 mailto: 都正确编码了正文里的 & 与 =（%26 / %3D，见 compose 日志旁的 kmail 命令行），
            # 但 KMail 先对整个 URI 做百分号解码再拆查询参数，正文里的 "&b=2" 被当成新参数，链接在 & 处截断
            c.known(False, "the body (text + link on its own line) reached the compose window",
                    "KMail %s percent-decodes the whole mailto: URI before splitting its query, so the link is cut at '&': %r"
                    % (os.environ.get("AWAUI_MAILER_VERSION", "?"), link.split("&")[0]))
        else:
            c.check(not body_missing, "the body (text + link on its own line) reached the compose window", body_missing)
        missing = [a for a in ATTACHMENTS if a not in blob and a.replace(".", " .") not in blob]
        # Thunderbird 忽略 mailto: URI 里的附件参数（只认 -compose 的 attachment=）。两条路线会把附件放进 mailto:：
        # portal-gtk 总是这样启动邮件程序；KDE 上的 xdg-email 在没有 KDE 邮件配置（emaildefaults）时用 kde-open 打开 mailto:。
        # Flatpak 沙箱里的 xdg-email 是 flatpak-xdg-utils 的实现，也转发给 Email portal，所以按 portal 路线处理
        via_portal = not no_portal or FLATPAK
        if MAILER == "thunderbird" and via_portal and DESKTOP == "gnome":
            c.known(not missing, "both attachments reached the compose window",
                    "xdg-desktop-portal-gtk passes attachments as mailto 'attachment=' parameters, which Thunderbird ignores; "
                    "missing: %s" % missing)
        elif MAILER == "thunderbird" and not via_portal and DESKTOP == "kde":
            c.known(not missing, "both attachments reached the compose window",
                    "xdg-email on KDE without an emaildefaults profile runs kde-open on a mailto URI with 'attach=' "
                    "parameters, which Thunderbird ignores; missing: %s" % missing)
        else:
            c.check(not missing, "both attachments reached the compose window", missing)

        portal_kde_63 = DESKTOP == "kde" and portal_version() < (6, 4)
        if not no_portal and portal_kde_63 and result == "False" and title is not None:
            c.known(False, "ShareAsync returned true",
                    "xdg-desktop-portal-kde <= 6.3 answers ComposeEmail with response 1 (cancelled) on success; fixed in Plasma 6.4")
        else:
            c.check(result == "True", "ShareAsync returned true", result)
    finally:
        proc.terminate()
        proc.wait(10)
        keep_diag(name)
    c.finish()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=["tray", "tray-context", "share"])
    parser.add_argument("--no-portal", action="store_true")
    args = parser.parse_args()
    if args.mode == "tray":
        run_tray()
    elif args.mode == "tray-context":
        run_tray_context()
    else:
        run_share(args.no_portal)


if __name__ == "__main__":
    sys.exit(main())
