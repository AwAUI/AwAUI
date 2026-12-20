#!/usr/bin/env bash
# 把自包含发布的探针（/probe）打成一个最小的 Flatpak 应用并安装到容器的系统安装里（容器内运行，需要 flatpak 与已安装的运行时）。
#
#   flatpak-build.sh [运行时分支，默认 26.08]
#
# 不用 flatpak-builder：探针已经是自包含的 .NET 发布（不需要 SDK 编译），这里手写 metadata、复制文件，
# 再 build-finish → build-export 到本地仓库 → 从该仓库安装。应用 id 为 io.github.awaui.RuntimeProbe，运行时 org.freedesktop.Platform。
#
# 沙箱权限只给探针需要的：显示（X11 / Wayland / IPC / DRI）与托盘（只与 StatusNotifierWatcher 通话；默认不给 --own-name，
# 托盘申请不到 StatusNotifierItem-<pid>-<n>，以唯一连接名注册；FLATPAK_OWN_NAME=org.kde.* 可以加上这项权限对照）。
# 文件系统不开放，附件留在沙箱私有的 /tmp 里，分享必须经 Email portal 以 fd 传出。
# 检查脚本另外用 flatpak run --filesystem=/out 把日志目录挂进沙箱（只为写诊断日志）。
set -euo pipefail
BRANCH=${1:-26.08}
APP=io.github.awaui.RuntimeProbe
ARCH=$(flatpak --default-arch)
WORK=/tmp/flatpak-probe
rm -rf "$WORK"
mkdir -p "$WORK/build/files/bin" "$WORK/build/files/probe"
cp -a /probe/. "$WORK/build/files/probe/"
cat >"$WORK/build/files/bin/awaui-probe" <<'EOF'
#!/bin/sh
exec /app/probe/AwAUI.Linux.Runtime.Smoke "$@"
EOF
chmod +x "$WORK/build/files/bin/awaui-probe"
cat >"$WORK/build/metadata" <<EOF
[Application]
name=$APP
runtime=org.freedesktop.Platform/$ARCH/$BRANCH
sdk=org.freedesktop.Sdk/$ARCH/$BRANCH
command=awaui-probe
EOF
flatpak build-finish "$WORK/build" \
  --share=ipc --socket=x11 --socket=wayland --device=dri \
  --talk-name=org.kde.StatusNotifierWatcher ${FLATPAK_OWN_NAME:+--own-name=$FLATPAK_OWN_NAME} \
  >/dev/null
flatpak build-export --no-update-summary "$WORK/repo" "$WORK/build" >/dev/null
flatpak build-update-repo "$WORK/repo" >/dev/null
flatpak remote-delete --force awaui-local 2>/dev/null || true
flatpak remote-add --no-gpg-verify awaui-local "$WORK/repo"
flatpak install -y --noninteractive --reinstall awaui-local "$APP" >/dev/null
flatpak info "$APP" | sed -n '1,12p'
flatpak info --show-permissions "$APP"
