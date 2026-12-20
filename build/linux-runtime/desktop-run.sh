#!/usr/bin/env bash
# 容器内驱动（真实桌面宿主）：对每种会话启动真实桌面（desktop-session.sh），依次运行
#   1. desktop_check.py tray            面板上的图标、Activate、面板绘制的菜单（经 xdotool 的真实输入）
#   2. tray_check.py                    经真实 watcher 注册后的协议级检查（属性、GetLayout、Event、LayoutUpdated）
#   3. desktop_check.py share           Email portal → Thunderbird
#   4. desktop_check.py share --no-portal  xdg-email → Thunderbird
#   5. desktop_check.py share           Email portal → Evolution（重新启动会话，mailto 默认程序换成 Evolution）
#
# 用法（容器内）：desktop-run.sh <kde|gnome|kde-fedora> [x11] [wayland]
# 约定的挂载同 container-run.sh：/probe、/checks、/out（日志与截图写到 /out/<desktop>-<session>/）。
# 环境变量 PROBE_BACKEND=gtk：探针用 GTK 宿主后端（AwAUI.Linux.Gtk），日志写到 /out/<desktop>-<session>-gtk/。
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
  ( cd "$CHECKS" && "$@" ) 2>&1 | grep -v DeprecationWarning | tee "$AWAUI_LOG/$name.txt"
  [ "${PIPESTATUS[0]}" -eq 0 ] || overall=1
}

for s in "${sessions[@]}"; do
  echo
  echo "################ $DESKTOP / $s"
  if ! bash "$CHECKS/desktop-session.sh" start "$DESKTOP" "$s" thunderbird; then overall=1; continue; fi
  # shellcheck disable=SC1091
  . /tmp/session.env

  run tray-host python3 -u desktop_check.py tray

  # 协议级检查：另起一个探针实例，tray_check.py 从真实 watcher 的 RegisteredStatusNotifierItems 找到它
  env AWAUI_LINUX_BACKEND="$AWAUI_PROBE_BACKEND" /probe/AwAUI.Linux.Runtime.Smoke --timeout 300 >"$AWAUI_LOG/app-protocol.log" 2>&1 &
  app=$!
  for _ in $(seq 150); do grep -q 'PROBE window-ready' "$AWAUI_LOG/app-protocol.log" 2>/dev/null && break; sleep 0.1; done
  sleep 2
  run tray-protocol python3 -u tray_check.py --log "$AWAUI_LOG/app-protocol.log" --backend "$DESKTOP/$s/$AWAUI_PROBE_BACKEND"
  kill "$app" 2>/dev/null; wait "$app" 2>/dev/null

  run share-portal-thunderbird python3 -u desktop_check.py share
  run share-xdgemail-thunderbird python3 -u desktop_check.py share --no-portal

  bash "$CHECKS/desktop-session.sh" start "$DESKTOP" "$s" evolution >/dev/null || { overall=1; continue; }
  . /tmp/session.env
  run share-portal-evolution python3 -u desktop_check.py share
  bash "$CHECKS/desktop-session.sh" stop
done
exit $overall
