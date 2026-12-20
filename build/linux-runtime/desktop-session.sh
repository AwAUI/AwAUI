#!/usr/bin/env bash
# 在容器里启动一个真实的桌面会话（KDE Plasma 或 GNOME Shell + AppIndicator 扩展，X11 或 Wayland），
# 供 desktop_check.py 从进程外驱动：探针应用的托盘图标经真实面板显示，分享经真实 xdg-desktop-portal 打开真实邮件客户端。
#
#   desktop-session.sh start <kde|gnome> <x11|wayland> [thunderbird|evolution|kmail]
#                                                        启动会话，环境写到 /tmp/session.env，然后返回
#   desktop-session.sh stop                              结束会话里的所有进程
#
# 显示：Xvfb :99 始终存在。X11 会话直接在它上面运行窗口管理器与面板；Wayland 会话让合成器（kwin_wayland / gnome-shell）
# 以嵌套模式在 Xvfb 里开一个窗口，客户端（面板、探针、邮件程序）连它的 Wayland 套接字。这样两种会话都能用 xwd 截取整个屏幕，
# 用 xdotool 产生真实的指针与键盘输入（嵌套合成器把它们当作自己座位上的输入转发给 Wayland 客户端）。
# /tmp/session.env 里 DISPLAY 是会话客户端用的显示（Wayland 会话里是嵌套合成器的 Xwayland），HOST_DISPLAY 是 Xvfb（截图与输入用）。
#
# 邮件：Thunderbird（默认）或 Evolution 是 mailto 的默认处理程序（mimeapps.list）。Thunderbird 预置一个离线账户的配置文件，
# 避免首次运行的账户向导挡住撰写窗口；Evolution 没有账户时也直接打开撰写窗口（发件人为空）。
# KMail（Dockerfile.desktop-kmail 镜像）：Akonadi 改用 SQLite，预置一个只有地址的身份并标记为非首次启动（不弹账户向导），
# Akonadi 由 KMail 启动时自己拉起（akonadi_control → akonadiserver）。
# AT-SPI 总线打开（org.a11y.Status.IsEnabled），检查脚本可以经 AT-SPI 读撰写窗口的主题、正文与附件。
set -u

OUT=${OUT:-/out}
ENV_FILE=/tmp/session.env
W=1280
H=1024

# 子 shell：读入旧会话的环境（总线 PID 等）不影响调用方的 DESKTOP / SESSION
stop_session() (
  [ -f "$ENV_FILE" ] && . "$ENV_FILE"
  # 按进程名（comm，至多 15 个字符）或锚定的完整路径匹配，不会误杀命令行里恰好提到这些名字的 shell
  pkill thunderbird 2>/dev/null; pkill -x evolution 2>/dev/null; pkill -x kmail 2>/dev/null; pkill AwAUI.Linux 2>/dev/null
  pkill -f '^/usr/bin/akonadi' 2>/dev/null
  pkill -x plasmashell 2>/dev/null; pkill -x kwin_x11 2>/dev/null; pkill -x kwin_wayland 2>/dev/null
  pkill -x kded6 2>/dev/null; pkill -x gnome-shell 2>/dev/null
  pkill -f '^/usr/(lib/[^ ]*/)?libexec/xdg-desktop-portal' 2>/dev/null; pkill -f '^/usr/libexec/at-spi' 2>/dev/null
  pkill -x Xvfb 2>/dev/null; pkill -x Xwayland 2>/dev/null; pkill -x dbus-monitor 2>/dev/null
  [ -n "${DBUS_SESSION_BUS_PID:-}" ] && kill "$DBUS_SESSION_BUS_PID" 2>/dev/null
  # 用户总线（AWAUI_USER_BUS=1）不随会话结束：重启它，像 dbus-launch 那样每个会话一条干净的总线。否则上一个会话结束时
  # 正在进行的激活（例如邮件程序在被结束前请求的 portal）留在总线上，120 秒内同名服务的请求都超时
  if [ "${AWAUI_USER_BUS:-}" = "1" ]; then
    XDG_RUNTIME_DIR=/run/user/$(id -u) systemctl --user restart dbus.service 2>/dev/null
  fi
  sleep 1
  rm -f "$ENV_FILE" /tmp/.X*-lock /tmp/.X11-unix/X*
  exit 0
)

if [ "${1:-}" = "stop" ]; then stop_session; exit 0; fi
[ "${1:-}" = "start" ] || { echo "usage: $0 start <kde|gnome> <x11|wayland> | stop" >&2; exit 2; }
DESKTOP=$2
SESSION=$3
MAILER=${4:-thunderbird}
# PROBE_BACKEND=gtk：探针改用 GTK 宿主后端，日志目录加 -gtk 后缀，与 X11 / Wayland 后端的结果分开
# PROBE_BACKEND=gtk3：同样是 GTK 宿主后端，但只让探针进程用 GTK 3（见下面的 AWAUI_GTK3_MASK），日志目录加 -gtk3 后缀
# DESKTOP_TAG：日志目录用的名字（例如 Fedora 镜像的 kde-fedora），默认同 DESKTOP
PROBE_BACKEND=${PROBE_BACKEND:-}
LOG=$OUT/${DESKTOP_TAG:-$DESKTOP}-$SESSION${PROBE_BACKEND:+-$PROBE_BACKEND}
mkdir -p "$LOG"
stop_session

# GTK 宿主后端按 dlopen("libgtk-4.so.1") → dlopen("libgtk-3.so.0") 的顺序选版本（GtkNative.EnsureLoaded），没有环境变量可选。
# 只对探针进程屏蔽 GTK 4：在一个目录里放一个名为 libgtk-4.so.1 的非 ELF 文件，探针以 LD_LIBRARY_PATH 指向它启动；
# 动态链接器先在 LD_LIBRARY_PATH 里找到它，加载失败（file too short / invalid ELF header）后 dlopen 返回 NULL，不再找系统路径，
# 探针于是加载 libgtk-3.so.0。桌面本身（GNOME Shell 48 依赖 GTK 4）不受影响。
AWAUI_GTK3_MASK=
if [ "$PROBE_BACKEND" = "gtk3" ]; then
  AWAUI_GTK3_MASK=/opt/awaui-gtk3-only
  mkdir -p "$AWAUI_GTK3_MASK"
  echo "AwAUI runtime checks: hides GTK 4 from the probe so the GTK host backend loads GTK 3" >"$AWAUI_GTK3_MASK/libgtk-4.so.1"
fi

fail() { echo "SETUP FAIL ($DESKTOP/$SESSION): $*"; exit 1; }
wait_for() { # wait_for <秒> <命令...>
  local n=$(( $1 * 10 )); shift
  for _ in $(seq "$n"); do "$@" >/dev/null 2>&1 && return 0; sleep 0.1; done
  return 1
}

export HOME=/root
# AWAUI_USER_BUS=1（snap-run.sh，容器以 systemd 为 PID 1）：用 user@0.service 的用户总线（/run/user/0/bus）作会话总线，
# 运行时目录也用 /run/user/0。snap 沙箱有私有的 /tmp，看不到 /tmp 下的总线与 Wayland 套接字；snap run 经用户 systemd
# 为应用建立 snap.*.scope，xdg-desktop-portal 据此把它识别为 snap 应用。总线由 systemd 管理，会话结束时不结束它
if [ "${AWAUI_USER_BUS:-}" = "1" ]; then
  export XDG_RUNTIME_DIR=/run/user/$(id -u)
  [ -S "$XDG_RUNTIME_DIR/bus" ] || fail "no user bus at $XDG_RUNTIME_DIR/bus (systemctl start user@$(id -u).service)"
  rm -f "$XDG_RUNTIME_DIR"/wayland-awaui*
else
  export XDG_RUNTIME_DIR=/tmp/xdg-runtime
  rm -rf "$XDG_RUNTIME_DIR"; mkdir -p -m 0700 "$XDG_RUNTIME_DIR"
fi
export XDG_CONFIG_HOME=$HOME/.config XDG_DATA_HOME=$HOME/.local/share XDG_CACHE_HOME=$HOME/.cache
mkdir -p "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_CACHE_HOME"
export NO_AT_BRIDGE=0
export LIBGL_ALWAYS_SOFTWARE=1
# Evolution 的 WebKitGTK 用 bubblewrap 沙箱，容器里不能创建用户命名空间
export WEBKIT_DISABLE_SANDBOX_THIS_IS_DANGEROUS=1

# ------------------------------------------------------------ 系统总线与会话总线
# 容器里没有 systemd：系统总线只为让 Shell / Plasma 的系统服务代理能建立（服务本身不存在，调用失败时它们按无服务处理）；
# 去掉 /run/systemd/seats（来自 systemd 包），GNOME Shell 才用 LoginManagerDummy 而不是连接不存在的 logind 会话。
rm -rf /run/systemd/seats
if [ ! -S /run/dbus/system_bus_socket ]; then
  mkdir -p /run/dbus && rm -f /run/dbus/pid && dbus-daemon --system --fork
fi
if [ "${AWAUI_USER_BUS:-}" = "1" ]; then
  export DBUS_SESSION_BUS_ADDRESS=unix:path=$XDG_RUNTIME_DIR/bus
  unset DBUS_SESSION_BUS_PID
else
  eval "$(dbus-launch --sh-syntax)"
  [ -n "${DBUS_SESSION_BUS_ADDRESS:-}" ] || fail "dbus-launch failed"
fi
# 把环境交给总线激活的服务；用户 systemd 管理的总线还要交给 systemd（它启动 portal 等服务）
update_activation_env() {
  if [ "${AWAUI_USER_BUS:-}" = "1" ]; then dbus-update-activation-environment --systemd --all; else dbus-update-activation-environment --all; fi
}

# ------------------------------------------------------------ Xvfb（X11 会话的显示 / 嵌套合成器的宿主）
Xvfb :99 -screen 0 ${W}x${H}x24 -nolisten tcp +extension GLX +extension RANDR >"$LOG/xvfb.log" 2>&1 &
export DISPLAY=:99 HOST_DISPLAY=:99
wait_for 10 test -S /tmp/.X11-unix/X99 || fail "Xvfb did not start"

# ------------------------------------------------------------ 桌面环境变量
if [ "$DESKTOP" = "kde" ]; then
  # XDG_MENU_PREFIX 与 startplasma 一致：没有它 kbuildsycoca6 找不到菜单，KService 查不到任何 mailto 处理程序
  export XDG_CURRENT_DESKTOP=KDE XDG_SESSION_DESKTOP=KDE DESKTOP_SESSION=plasma KDE_FULL_SESSION=true KDE_SESSION_VERSION=6 XDG_MENU_PREFIX=plasma-
else
  export XDG_CURRENT_DESKTOP=GNOME XDG_SESSION_DESKTOP=gnome DESKTOP_SESSION=gnome
fi
export XDG_SESSION_TYPE=$SESSION
# Thunderbird：不按安装路径另建专属配置文件，使用下面预置的配置文件
export MOZ_LEGACY_PROFILES=1 MOZ_CRASHREPORTER_DISABLE=1

# ------------------------------------------------------------ 默认邮件程序与 Thunderbird 配置文件
case "$MAILER" in
  # Debian 的 deb 包是 thunderbird.desktop，Fedora 的 rpm 包是 net.thunderbird.Thunderbird.desktop
  thunderbird) MAILER_DESKTOP=thunderbird.desktop
               [ -f /usr/share/applications/$MAILER_DESKTOP ] || MAILER_DESKTOP=net.thunderbird.Thunderbird.desktop ;;
  evolution) MAILER_DESKTOP=org.gnome.Evolution.desktop ;;
  kmail) MAILER_DESKTOP=org.kde.kmail2.desktop
         [ -f /usr/share/applications/$MAILER_DESKTOP ] || fail "KMail is not installed (use Dockerfile.desktop-kmail)" ;;
  *) fail "unknown mail client $MAILER" ;;
esac
if [ "$MAILER" = "kmail" ]; then
  rm -rf "$XDG_DATA_HOME/kmail2/autosave"  # 上一次会话里被结束的撰写窗口，KMail 启动时会恢复
  mkdir -p "$XDG_CONFIG_HOME/akonadi"
  printf '[%%General]\nDriver=QSQLITE\n' >"$XDG_CONFIG_HOME/akonadi/akonadiserverrc"
  cat >"$XDG_CONFIG_HOME/emailidentities" <<'EOF'
[General]
Default Identity=1000

[Identity #0]
Email Address=awaui-probe@example.com
Identity=AwAUI probe
Name=AwAUI Probe
uoid=1000
EOF
  # first-start=false：不弹账户向导；启动时不收信
  printf '[General]\nfirst-start=false\ncheck-mail-on-start=false\n' >"$XDG_CONFIG_HOME/kmail2rc"
fi
# 直接写 mimeapps.list：KDE 下的 xdg-mime 需要 qtpaths（Qt 开发工具包），镜像里没有
printf '[Default Applications]\nx-scheme-handler/mailto=%s\n' "$MAILER_DESKTOP" >"$XDG_CONFIG_HOME/mimeapps.list"
TB=$HOME/.thunderbird
if [ ! -f "$TB/profiles.ini" ]; then
  mkdir -p "$TB/awaui.default"
  cat >"$TB/profiles.ini" <<'EOF'
[General]
StartWithLastProfile=1
Version=2

[Profile0]
Name=default
IsRelative=1
Path=awaui.default
Default=1
EOF
  cp /checks/thunderbird-user.js "$TB/awaui.default/user.js"
fi

# ------------------------------------------------------------ AT-SPI（邮件程序撰写窗口的内容经 AT-SPI 读取）
gdbus call --session -d org.a11y.Bus -o /org/a11y/bus -m org.freedesktop.DBus.Properties.Set \
  org.a11y.Status IsEnabled '<true>' >/dev/null 2>&1 || echo "warning: could not enable AT-SPI"
export GNOME_ACCESSIBILITY=1 QT_LINUX_ACCESSIBILITY_ALWAYS_ON=1
# 合成器可能在启动时就经总线激活 xdg-desktop-portal：激活环境里先要有 XDG_CURRENT_DESKTOP，
# 否则 portal 前端按“未知桌面”选后端，不导出 Email 接口（Wayland 会话里 DISPLAY 稍后再更新一次）
update_activation_env

# Wayland 会话：客户端的 DISPLAY 换成嵌套合成器启动的 Xwayland（/tmp/.X11-unix 里除 X99 外新出现的套接字），
# 再把环境交给总线激活的服务（portal 与它拉起的邮件程序）
use_nested_xwayland() {
  local sock=""
  for _ in $(seq 100); do
    sock=$(ls /tmp/.X11-unix 2>/dev/null | grep -v '^X99$' | head -1)
    [ -n "$sock" ] && break; sleep 0.1
  done
  if [ -n "$sock" ]; then export DISPLAY=":${sock#X}"; else unset DISPLAY; echo "warning: no nested Xwayland display"; fi
  update_activation_env
  # 合成器启动时可能已经激活了 portal：它们保留激活时的环境（DISPLAY=Xvfb、没有 WAYLAND_DISPLAY），由它们启动的邮件程序
  # 会显示在没有窗口管理器的 Xvfb 上而不是嵌套会话里。结束它们，下次调用时按更新后的环境重新激活。
  # 先等激活全部完成（前端导出了 Email 接口，说明它激活的后端也已就绪）：经 systemd 激活时，总线在名字出现前一直等
  # 这次激活（120 秒超时），前端或后端在激活中途被结束的话，这段时间里所有 portal 请求都超时
  if pgrep -f '^/usr/(lib/[^ ]*/)?libexec/xdg-desktop-portal' >/dev/null; then
    wait_for 60 portal_ready || echo "warning: xdg-desktop-portal did not finish starting"
    pkill -f '^/usr/(lib/[^ ]*/)?libexec/xdg-desktop-portal' 2>/dev/null
  fi
}
portal_ready() {
  gdbus call --session --timeout 5 -d org.freedesktop.portal.Desktop -o /org/freedesktop/portal/desktop \
    -m org.freedesktop.DBus.Properties.Get org.freedesktop.portal.Email version >/dev/null 2>&1
}

# ------------------------------------------------------------ 桌面
if [ "$DESKTOP" = "kde" ]; then
  export QT_QUICK_BACKEND=software
  if [ "$SESSION" = "x11" ]; then
    # kwin_x11 只有 OpenGL 合成（llvmpipe）或不合成，没有 QPainter 后端
    export QT_QPA_PLATFORM=xcb
    unset WAYLAND_DISPLAY
    update_activation_env
    kwin_x11 >"$LOG/kwin.log" 2>&1 &
    sleep 2
  else
    # 嵌套 kwin_wayland：在 Xvfb 里开一个 W×H 的窗口；--xwayland 让 X11 客户端（例如 xdg-email 拉起的程序）也能显示
    KWIN_COMPOSE=Q kwin_wayland --x11-display :99 --width $W --height $H --socket wayland-awaui --xwayland --no-lockscreen \
      >"$LOG/kwin.log" 2>&1 &
    export WAYLAND_DISPLAY=wayland-awaui QT_QPA_PLATFORM=wayland
    wait_for 30 test -S "$XDG_RUNTIME_DIR/wayland-awaui" || fail "kwin_wayland did not start (see kwin.log)"
    use_nested_xwayland
  fi
  kded6 >"$LOG/kded.log" 2>&1 &
  plasmashell >"$LOG/plasmashell.log" 2>&1 &
  wait_for 60 gdbus call --session -d org.kde.StatusNotifierWatcher -o /StatusNotifierWatcher \
    -m org.freedesktop.DBus.Properties.Get org.kde.StatusNotifierWatcher IsStatusNotifierHostRegistered \
    || echo "warning: no StatusNotifierWatcher with a registered host after 60 s"
else
  # AppIndicator 扩展（系统扩展；Debian 包的 uuid 是 ubuntu-appindicators@ubuntu.com，上游是 appindicatorsupport@rgcjonas.gmail.com）
  UUID=$(basename "$(ls -d /usr/share/gnome-shell/extensions/*appindicator* | head -1)")
  gsettings set org.gnome.shell enabled-extensions "['$UUID']"
  gsettings set org.gnome.shell disable-user-extensions false
  gsettings set org.gnome.shell welcome-dialog-last-shown-version '999'
  gsettings set org.gnome.desktop.interface toolkit-accessibility true
  if [ "$SESSION" = "x11" ]; then
    unset WAYLAND_DISPLAY
    update_activation_env
    gnome-shell --x11 --replace >"$LOG/gnome-shell.log" 2>&1 &
  else
    # 嵌套 mutter：在 Xvfb 里开一个窗口作为显示器
    MUTTER_DEBUG_DUMMY_MODE_SPECS=${W}x${H} gnome-shell --nested --wayland --wayland-display wayland-awaui \
      >"$LOG/gnome-shell.log" 2>&1 &
    export WAYLAND_DISPLAY=wayland-awaui GDK_BACKEND=wayland
    wait_for 30 test -S "$XDG_RUNTIME_DIR/wayland-awaui" || fail "gnome-shell --nested did not start (see gnome-shell.log)"
    use_nested_xwayland
  fi
  wait_for 60 gdbus call --session -d org.kde.StatusNotifierWatcher -o /StatusNotifierWatcher \
    -m org.freedesktop.DBus.Properties.Get org.kde.StatusNotifierWatcher IsStatusNotifierHostRegistered \
    || echo "warning: the AppIndicator extension did not provide a StatusNotifierWatcher after 60 s"
fi
sleep 3

env | grep -E '^(DBUS_SESSION_BUS_ADDRESS|DBUS_SESSION_BUS_PID|DISPLAY|WAYLAND_DISPLAY|XDG_[A-Z_]+|KDE_[A-Z_]+|DESKTOP_SESSION|QT_QPA_PLATFORM|QT_QUICK_BACKEND|GDK_BACKEND|MOZ_[A-Z_]+|GNOME_ACCESSIBILITY|QT_LINUX_ACCESSIBILITY_ALWAYS_ON|HOME|LIBGL_ALWAYS_SOFTWARE|HOST_DISPLAY|WEBKIT_DISABLE_SANDBOX_THIS_IS_DANGEROUS)=' \
  | sed -E "s/^([^=]+)=(.*)$/export \1='\2'/" >"$ENV_FILE"
# portal 后端的版本（检查脚本按版本区分已知的第三方行为）：Debian 用 dpkg，Fedora 用 rpm；去掉 epoch 与发行号
portal_version() {
  { dpkg-query -W -f '${Version}' "$1" 2>/dev/null || rpm -q --qf '%{VERSION}' "$1" 2>/dev/null; } | sed -E 's/^[0-9]+://; s/[-+~].*//'
}
if [ "$DESKTOP" = "kde" ]; then PORTAL_BACKEND=xdg-desktop-portal-kde; else PORTAL_BACKEND=xdg-desktop-portal-gtk; fi
echo "export AWAUI_PORTAL_BACKEND_VERSION='$(portal_version $PORTAL_BACKEND)'" >>"$ENV_FILE"
echo "export AWAUI_MAILER_VERSION='$(portal_version $MAILER)'" >>"$ENV_FILE"
# 带 AWAUI_ 前缀：xdg-email 会把环境变量 MAILER 当作邮件程序命令，绕过桌面的默认程序与它对 Thunderbird 的特殊处理
echo "export AWAUI_DESKTOP='$DESKTOP' AWAUI_SESSION='$SESSION' AWAUI_MAILER='$MAILER' AWAUI_LOG='$LOG' AWAUI_PROBE_BACKEND='${PROBE_BACKEND:-$SESSION}' AWAUI_GTK3_MASK='$AWAUI_GTK3_MASK'" >>"$ENV_FILE"
echo "session $DESKTOP/$SESSION up (env: $ENV_FILE)"
