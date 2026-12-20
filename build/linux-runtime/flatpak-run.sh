#!/usr/bin/env bash
# 容器内驱动（Flatpak 沙箱）：把探针打成 Flatpak（flatpak-build.sh），在真实桌面会话里从沙箱内运行
#   1. desktop_check.py tray                 面板上的图标、Activate、菜单（沙箱没有 --own-name，托盘以唯一连接名注册）
#   2. desktop_check.py share                Email portal → Thunderbird（附件以 fd 经 attachment_fds 传出沙箱）
#   3. desktop_check.py share --no-portal    AWAUI_NO_PORTAL=1：运行时里的 xdg-email（flatpak-xdg-utils，本身也转发给 Email portal）
#   4. desktop_check.py share                Email portal → Evolution
#
# 用法（容器内，bwrap 要创建命名空间，容器的放宽选项见 run.sh --flatpak）：flatpak-run.sh <kde|gnome|kde-fedora> [x11] [wayland]
# 日志与截图写到 /out/<desktop>-flatpak-<session>/。
set -u
# 桌面名可以带发行版后缀（kde-fedora）：会话按前半部分启动，日志目录用全名
DESKTOP_NAME=$1
DESKTOP=${1%%-*}; shift
sessions=("$@")
[ ${#sessions[@]} -gt 0 ] || sessions=(x11 wayland)
CHECKS=/checks
export DESKTOP_TAG=$DESKTOP_NAME-flatpak PROBE=$CHECKS/flatpak-probe.sh AWAUI_FLATPAK=1
overall=0

bash "$CHECKS/flatpak-build.sh" || exit 1

run() { # run <名字> <命令...>
  local name=$1; shift
  ( cd "$CHECKS" && "$@" ) 2>&1 | grep -v -e DeprecationWarning -e 'convert command is deprecated' | tee "$AWAUI_LOG/$name.txt"
  [ "${PIPESTATUS[0]}" -eq 0 ] || overall=1
}

for s in "${sessions[@]}"; do
  echo
  echo "################ $DESKTOP / $s (Flatpak)"
  if ! bash "$CHECKS/desktop-session.sh" start "$DESKTOP" "$s" thunderbird; then overall=1; continue; fi
  # shellcheck disable=SC1091
  . /tmp/session.env
  run tray-host python3 -u desktop_check.py tray
  run share-portal-thunderbird python3 -u desktop_check.py share
  run share-xdgemail-thunderbird python3 -u desktop_check.py share --no-portal
  bash "$CHECKS/desktop-session.sh" start "$DESKTOP" "$s" evolution >/dev/null || { overall=1; continue; }
  . /tmp/session.env
  run share-portal-evolution python3 -u desktop_check.py share
  bash "$CHECKS/desktop-session.sh" stop
done
exit $overall
