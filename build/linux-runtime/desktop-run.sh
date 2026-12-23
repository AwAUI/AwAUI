#!/usr/bin/env bash
# 容器内驱动（真实桌面宿主）：对每种会话启动真实桌面（desktop-session.sh），依次运行
#   1. desktop_check.py tray            面板上的图标、Activate、面板绘制的菜单（经 xdotool 的真实输入）
#      desktop_check.py tray-context    没有菜单的图标：右键 → ContextRequested，运行中切换菜单
#   2. tray_check.py                    经真实 watcher 注册后的协议级检查（属性、GetLayout、Event、LayoutUpdated）
#   3. desktop_check.py share           Email portal → Thunderbird
#   4. desktop_check.py share --no-portal  xdg-email → Thunderbird
#   5. desktop_check.py share           Email portal → Evolution（重新启动会话，mailto 默认程序换成 Evolution）
#
# 环境变量 MAILERS 选择检查分享的邮件程序（默认 "thunderbird evolution"）；kmail（Dockerfile.desktop-kmail 镜像）与 Thunderbird 一样
# 检查 Email portal 与 xdg-email 两条路线。托盘检查只在第一个邮件程序的会话里运行一次。
#
# 用法（容器内）：desktop-run.sh <kde|gnome|kde-fedora> [x11] [wayland]
# 约定的挂载同 container-run.sh：/probe、/checks、/out（日志与截图写到 /out/<desktop>-<session>/）。
# 环境变量 PROBE_BACKEND=gtk：探针用 GTK 宿主后端（AwAUI.Linux.Gtk），日志写到 /out/<desktop>-<session>-gtk/；
# PROBE_BACKEND=gtk3：同样是 GTK 宿主后端，但只对探针进程屏蔽 GTK 4（桌面照常用 GTK 4），日志写到 /out/<desktop>-<session>-gtk3/。
set -u
# 桌面名可以带发行版后缀（kde-fedora）：会话按前半部分启动，日志目录用全名
export DESKTOP_TAG=$1
DESKTOP=${1%%-*}; shift
sessions=("$@")
[ ${#sessions[@]} -gt 0 ] || sessions=(x11 wayland)
CHECKS=/checks
overall=0

run() { # run <名字> <命令...>：输出同时写到日志，失败计入总结果
  local name=$1; shift
  ( cd "$CHECKS" && "$@" ) 2>&1 | grep -v -e DeprecationWarning -e 'convert command is deprecated' | tee "$AWAUI_LOG/$name.txt"
  [ "${PIPESTATUS[0]}" -eq 0 ] || overall=1
}

MAILERS=${MAILERS:-thunderbird evolution}
for s in "${sessions[@]}"; do
  echo
  echo "################ $DESKTOP / $s"
  first=1
  for mailer in $MAILERS; do
    if ! bash "$CHECKS/desktop-session.sh" start "$DESKTOP" "$s" "$mailer"; then overall=1; continue; fi
    # shellcheck disable=SC1091
    . /tmp/session.env

    if [ $first -eq 1 ]; then
      first=0
      run tray-host python3 -u desktop_check.py tray
      run tray-context python3 -u desktop_check.py tray-context

      # 协议级检查：另起一个探针实例，tray_check.py 从真实 watcher 的 RegisteredStatusNotifierItems 找到它
      # gtk3：GTK 宿主后端，LD_LIBRARY_PATH 指向屏蔽 GTK 4 的目录（见 desktop-session.sh 的 AWAUI_GTK3_MASK）
      if [ "$AWAUI_PROBE_BACKEND" = "gtk3" ]; then
        env AWAUI_LINUX_BACKEND=gtk LD_LIBRARY_PATH="$AWAUI_GTK3_MASK${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" \
          /probe/AwAUI.Linux.Runtime.Smoke --timeout 300 >"$AWAUI_LOG/app-protocol.log" 2>&1 &
      else
        env AWAUI_LINUX_BACKEND="$AWAUI_PROBE_BACKEND" /probe/AwAUI.Linux.Runtime.Smoke --timeout 300 >"$AWAUI_LOG/app-protocol.log" 2>&1 &
      fi
      app=$!
      for _ in $(seq 150); do grep -q 'PROBE window-ready' "$AWAUI_LOG/app-protocol.log" 2>/dev/null && break; sleep 0.1; done
      sleep 2
      run tray-protocol python3 -u tray_check.py --log "$AWAUI_LOG/app-protocol.log" --backend "$DESKTOP/$s/$AWAUI_PROBE_BACKEND"
      kill "$app" 2>/dev/null; wait "$app" 2>/dev/null
    fi

    run share-portal-$mailer python3 -u desktop_check.py share
    # Evolution 只检查 portal 路线（xdg-email 在 GNOME / KDE 上都经同一个 mailto 默认程序，Thunderbird 与 KMail 已覆盖）
    [ "$mailer" = "evolution" ] || run share-xdgemail-$mailer python3 -u desktop_check.py share --no-portal
  done
  bash "$CHECKS/desktop-session.sh" stop
done
exit $overall
