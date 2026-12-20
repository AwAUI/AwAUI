#!/usr/bin/env bash
# 容器内驱动（snap 沙箱）：把探针打成严格约束的 snap（snap-build.sh），在真实桌面会话里从 snap 内运行
#   1. desktop_check.py tray                 面板上的图标、Activate、菜单
#   2. desktop_check.py share                Email portal → Thunderbird（附件以 fd 经 attachment_fds 传出沙箱）
#   3. desktop_check.py share --no-portal    AWAUI_NO_PORTAL=1：core24 里的 xdg-email
#   4. desktop_check.py share                Email portal → Evolution
#
# 用法（容器内，容器以 systemd 为 PID 1 启动，见 run.sh --snap）：snap-run.sh <gnome|kde> [x11] [wayland]
# 日志与截图写到 /out/<desktop>-snap-<session>/。会话总线用 user@0.service 的用户总线（AWAUI_USER_BUS=1，见 desktop-session.sh）。
set -u
DESKTOP_NAME=$1
DESKTOP=${1%%-*}; shift
sessions=("$@")
[ ${#sessions[@]} -gt 0 ] || sessions=(x11 wayland)
CHECKS=/checks
export DESKTOP_TAG=$DESKTOP_NAME-snap PROBE=/snap/bin/awaui-probe AWAUI_SNAP=1 AWAUI_USER_BUS=1
# 快照的 $SNAP_USER_COMMON（root 运行时宿主路径相同）：探针的诊断日志写在这里，检查脚本读完复制到日志目录
export AWAUI_DIAG_DIR=/root/snap/awaui-probe/common
overall=0

for _ in $(seq 120); do systemctl is-system-running 2>/dev/null | grep -q -E 'running|degraded' && break; sleep 1; done
bash "$CHECKS/snap-build.sh" || exit 1
mkdir -p "$AWAUI_DIAG_DIR"
# 没有登录会话时 logind 会回收 user@<uid>.service：开启 linger 让用户 systemd 与它的总线一直运行
loginctl enable-linger "$(id -un)" && systemctl start "user@$(id -u).service" || exit 1
for _ in $(seq 50); do [ -S "/run/user/$(id -u)/bus" ] && break; sleep 0.2; done
# 快照的挂载命名空间在第一次运行时建立并保留；容器里的挂载不向它传播（Docker 的挂载不是 shared），
# 之前建立的命名空间里看不到后来挂上的 /run/user/<uid>。丢弃它，下次运行时按当前的挂载重建
/usr/lib/snapd/snap-discard-ns awaui-probe
# 宿主侧 /tmp 下不能有同名附件：snap 的 /tmp 是私有的，探针在其中创建附件；宿主上若有同一路径的文件，portal 会错把它当成附件
rm -rf /tmp/awaui-share

run() { # run <名字> <命令...>
  local name=$1; shift
  ( cd "$CHECKS" && "$@" ) 2>&1 | grep -v -e DeprecationWarning -e 'convert command is deprecated' | tee "$AWAUI_LOG/$name.txt"
  [ "${PIPESTATUS[0]}" -eq 0 ] || overall=1
}

for s in "${sessions[@]}"; do
  echo
  echo "################ $DESKTOP / $s (snap)"
  if ! bash "$CHECKS/desktop-session.sh" start "$DESKTOP" "$s" thunderbird; then overall=1; continue; fi
  # shellcheck disable=SC1091
  . /tmp/session.env
  { snap version; snap debug confinement; snap info --verbose awaui-probe | grep -E '^ *confinement'; snap connections awaui-probe; } \
    >"$AWAUI_LOG/snap-info.txt" 2>&1
  run tray-host python3 -u desktop_check.py tray
  run share-portal-thunderbird python3 -u desktop_check.py share
  run share-xdgemail-thunderbird python3 -u desktop_check.py share --no-portal
  bash "$CHECKS/desktop-session.sh" start "$DESKTOP" "$s" evolution >/dev/null || { overall=1; continue; }
  . /tmp/session.env
  run share-portal-evolution python3 -u desktop_check.py share
  bash "$CHECKS/desktop-session.sh" stop
done
exit $overall
