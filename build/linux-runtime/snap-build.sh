#!/usr/bin/env bash
# 把自包含发布的探针（/probe）打成一个最小的严格约束 snap 并安装（容器内运行，需要 snapd 已就绪，见 Dockerfile.desktop-snap）。
#
#   snap-build.sh
#
# 不用 snapcraft：探针已经是自包含的 .NET 发布，这里手写 meta/snap.yaml 与 meta/gui 下的桌面文件、复制文件，
# 再 snap pack → snap install --dangerous。
# 快照名 awaui-probe，基础快照 core24（从商店安装），confinement: strict。plugs 只给探针需要的：desktop / desktop-legacy、
# x11 / wayland、unity7（托盘的 StatusNotifierItem 名字与 DBusMenu）、opengl；这些接口对任何快照都自动连接。
# core24 没有的库（X11 / Wayland 客户端库、xkbcommon 与布局数据、ICU）取自镜像里的 /opt/awaui-snap-libs（Ubuntu 24.04 的 deb）。
# 包装脚本做 snapcraft 的 desktop-launch 对 Wayland 做的事：快照的 XDG_RUNTIME_DIR 是 /run/user/<uid>/snap.<名字>，
# 合成器的套接字在上一级目录，在快照目录里建一个指向它的符号链接。
set -euo pipefail
NAME=awaui-probe
WORK=/tmp/awaui-snap
snap wait system seed.loaded
snap list core24 >/dev/null 2>&1 || snap install core24
rm -rf "$WORK"
mkdir -p "$WORK/root/meta" "$WORK/root/bin" "$WORK/root/probe"
cp -a /probe/. "$WORK/root/probe/"
cp -a /opt/awaui-snap-libs/. "$WORK/root/"
case "$(uname -m)" in aarch64) ARCH=arm64 TRIPLET=aarch64-linux-gnu ;; x86_64) ARCH=amd64 TRIPLET=x86_64-linux-gnu ;; esac
cat >"$WORK/root/bin/awaui-probe" <<WRAP
#!/bin/sh
export LD_LIBRARY_PATH="\$SNAP/usr/lib/$TRIPLET\${LD_LIBRARY_PATH:+:\$LD_LIBRARY_PATH}"
export XKB_CONFIG_ROOT="\$SNAP/usr/share/X11/xkb" XLOCALEDIR="\$SNAP/usr/share/X11/locale"
if [ -n "\${WAYLAND_DISPLAY:-}" ] && [ "\${WAYLAND_DISPLAY#/}" = "\$WAYLAND_DISPLAY" ] && [ ! -e "\$XDG_RUNTIME_DIR/\$WAYLAND_DISPLAY" ] \\
   && [ -e "\$XDG_RUNTIME_DIR/../\$WAYLAND_DISPLAY" ]; then
  mkdir -p "\$XDG_RUNTIME_DIR" && ln -sf "../\$WAYLAND_DISPLAY" "\$XDG_RUNTIME_DIR/\$WAYLAND_DISPLAY"
fi
exec "\$SNAP/probe/AwAUI.Linux.Runtime.Smoke" "\$@"
WRAP
chmod +x "$WORK/root/bin/awaui-probe"
cat >"$WORK/root/meta/snap.yaml" <<YAML
name: $NAME
version: '0.1'
summary: AwAUI Linux runtime probe
description: The AwAUI runtime probe (tray icon, share) packaged as a strictly confined snap for the build/linux-runtime checks.
base: core24
confinement: strict
grade: devel
architectures: [$ARCH]
apps:
  $NAME:
    command: bin/awaui-probe
    plugs: [desktop, desktop-legacy, x11, wayland, unity7, opengl]
YAML
# 桌面文件（meta/gui/<应用>.desktop）：xdg-desktop-portal 经 snap routine portal-info 取应用的 DesktopFile，
# 快照没有桌面文件时 portal 以 AccessDenied（"Key file does not have key “DesktopFile” in group “Snap Info”"）拒绝一切请求
mkdir -p "$WORK/root/meta/gui"
cat >"$WORK/root/meta/gui/$NAME.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=AwAUI runtime probe
Exec=$NAME
DESKTOP
snap pack "$WORK/root" "$WORK" >/dev/null
snap remove --purge "$NAME" >/dev/null 2>&1 || true
snap install --dangerous "$WORK"/${NAME}_0.1_$ARCH.snap
snap info --verbose "$WORK"/${NAME}_0.1_$ARCH.snap 2>/dev/null | grep -E '^(name|confinement|base)' || true
snap list "$NAME"
snap connections "$NAME"
