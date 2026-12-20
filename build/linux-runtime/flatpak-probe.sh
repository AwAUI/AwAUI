#!/bin/sh
# desktop_check.py 的 PROBE（flatpak-run.sh 设置）：在 Flatpak 沙箱里运行探针。环境变量（AWAUI_*、PROBE_*）由 flatpak run 传入沙箱；
# 日志目录 /out 挂进沙箱只为写诊断日志（AWAUI_LINUX_LOG），附件仍在沙箱私有的 /tmp 里。
# 检查脚本结束探针时向本脚本发 SIGTERM：结束 flatpak run 不一定带走沙箱里的进程，这里用 flatpak kill 结束整个实例。
APP=io.github.awaui.RuntimeProbe
flatpak kill "$APP" 2>/dev/null
flatpak run --filesystem=/out "$APP" "$@" &
pid=$!
trap 'flatpak kill "$APP" 2>/dev/null; kill "$pid" 2>/dev/null; exit 143' TERM INT
wait "$pid"
