#!/usr/bin/env bash
# 容器内驱动：对每个后端起一条独立的会话总线（dbus-run-session），在其中启动
# 显示服务（Xvfb 或无头 Weston）、AT-SPI 总线与注册表、StatusNotifierWatcher 和探针应用，
# 然后运行 atspi_check.py / tray_check.py，以及 watcher 重启后的重新注册检查与可选的 Orca 冒烟。
#
# 用法（容器内）：container-run.sh [x11] [wayland]
# 约定的挂载：/probe 探针发布目录（含 AwAUI.Linux.Runtime.Smoke 可执行文件），/checks 本目录，/out 日志输出。
# 环境变量：RUN_ORCA=0 跳过 Orca 冒烟；PROBE_EXTRA_ENV 追加给探针的环境变量（空格分隔的 K=V）。
set -u

CHECKS=${CHECKS:-/checks}
PROBE=${PROBE:-/probe/AwAUI.Linux.Runtime.Smoke}
OUT=${OUT:-/out}

if [ "${1:-}" = "__session" ]; then
  shift
  BACKEND=$1
  LOG=$OUT/$BACKEND
  mkdir -p "$LOG"
  pids=()
  cleanup() { for p in "${pids[@]}"; do kill "$p" 2>/dev/null; done; wait 2>/dev/null; }
  trap cleanup EXIT
  status=0
  fail() { echo "SETUP FAIL ($BACKEND): $*"; status=1; }

  export XDG_RUNTIME_DIR=/tmp/xdg-$BACKEND
  mkdir -p -m 0700 "$XDG_RUNTIME_DIR"
  export NO_AT_BRIDGE=1   # Python 客户端（GTK 不参与）不需要 atk-bridge

  # ------------------------------------------------------------ 显示
  if [ "$BACKEND" = "x11" ]; then
    Xvfb :99 -screen 0 1280x1024x24 -nolisten tcp >"$LOG/xvfb.log" 2>&1 &
    pids+=($!)
    export DISPLAY=:99
    unset WAYLAND_DISPLAY
    for _ in $(seq 50); do [ -S /tmp/.X11-unix/X99 ] && break; sleep 0.1; done
    [ -S /tmp/.X11-unix/X99 ] || fail "Xvfb did not start"
  else
    unset DISPLAY
    if command -v sway >/dev/null; then
      # wlroots 无头后端：sway 给新窗口键盘焦点（xdg_toplevel activated），与真实桌面一致；weston 无头后端没有座位焦点
      WLR_BACKENDS=headless WLR_LIBINPUT_NO_DEVICES=1 WLR_RENDERER=pixman sway -c /dev/null >"$LOG/sway.log" 2>&1 &
      pids+=($!)
      for _ in $(seq 100); do ls "$XDG_RUNTIME_DIR"/wayland-[0-9] >/dev/null 2>&1 && break; sleep 0.1; done
      sock=$(ls "$XDG_RUNTIME_DIR"/wayland-[0-9] 2>/dev/null | head -1)
      [ -n "$sock" ] || fail "sway did not start (see sway.log)"
      export WAYLAND_DISPLAY=$(basename "${sock:-wayland-1}")
    else
      weston --backend=headless --socket=wayland-awaui --idle-time=0 --width=1280 --height=1024 \
        >"$LOG/weston.log" 2>&1 &
      pids+=($!)
      export WAYLAND_DISPLAY=wayland-awaui
      for _ in $(seq 100); do [ -S "$XDG_RUNTIME_DIR/wayland-awaui" ] && break; sleep 0.1; done
      [ -S "$XDG_RUNTIME_DIR/wayland-awaui" ] || fail "weston did not start (see weston.log)"
    fi
  fi

  # ------------------------------------------------------------ AT-SPI 总线与注册表
  # org.a11y.Bus 由会话总线按需激活 at-spi-bus-launcher；先打开 IsEnabled 并取地址，再激活注册表，
  # 这样应用 Embed 时注册表已经在线（应用的 Embed 不等回复）。
  gdbus call --session -d org.a11y.Bus -o /org/a11y/bus -m org.freedesktop.DBus.Properties.Set \
    org.a11y.Status IsEnabled '<true>' >/dev/null 2>&1
  A11Y=$(gdbus call --session -d org.a11y.Bus -o /org/a11y/bus -m org.a11y.Bus.GetAddress 2>/dev/null \
    | sed -E "s/^\('(.*)',\)$/\1/")
  [ -n "$A11Y" ] || fail "org.a11y.Bus.GetAddress failed"
  echo "a11y bus: $A11Y" >"$LOG/a11y-bus.txt"
  gdbus call --address "$A11Y" -d org.a11y.atspi.Registry -o /org/a11y/atspi/registry \
    -m org.freedesktop.DBus.Peer.Ping >/dev/null 2>&1 || fail "AT-SPI registry did not start"

  # ------------------------------------------------------------ StatusNotifierWatcher
  : >"$LOG/watcher-items.txt"
  python3 -u "$CHECKS/sni_watcher.py" --items-file "$LOG/watcher-items.txt" >"$LOG/watcher.log" 2>&1 &
  WATCHER=$!
  pids+=($WATCHER)
  for _ in $(seq 50); do grep -q 'owns' "$LOG/watcher.log" 2>/dev/null && break; sleep 0.1; done

  # ------------------------------------------------------------ 探针应用
  # shellcheck disable=SC2086
  env AWAUI_LINUX_BACKEND="$BACKEND" ${PROBE_EXTRA_ENV:-} "$PROBE" --timeout 600 >"$LOG/app.log" 2>&1 &
  APP=$!
  pids+=($APP)
  for _ in $(seq 150); do grep -q 'PROBE window-ready' "$LOG/app.log" 2>/dev/null && break; sleep 0.1; done
  grep -q 'PROBE window-ready' "$LOG/app.log" || fail "probe app did not open its window (see app.log)"
  # 没有窗口管理器时 X11 窗口不会获得输入焦点：像用户点击窗口一样把焦点交给它（窗口因此成为活动窗口）
  if [ "$BACKEND" = "x11" ] && command -v xdotool >/dev/null; then
    # window-ready 时窗口可能还没映射（对未映射窗口设焦点会 BadMatch），所以重试到焦点真的落在它上面
    focused=0
    for _ in $(seq 20); do
      win=$(xdotool search --name '^AwAUI runtime probe$' 2>/dev/null | head -1)
      if [ -n "$win" ] && timeout 2 xdotool windowfocus --sync "$win" >/dev/null 2>&1 \
         && [ "$(xdotool getwindowfocus 2>/dev/null)" = "$win" ]; then focused=1; break; fi
      sleep 0.5
    done
    [ $focused -eq 1 ] || echo "warning: xdotool could not focus the probe window"
  fi
  sleep 1
  echo "--- app.log (startup)"; cat "$LOG/app.log"

  if [ $status -eq 0 ]; then
    (cd "$CHECKS" && python3 -u atspi_check.py --log "$LOG/app.log" --backend "$BACKEND") 2>&1 | tee "$LOG/atspi-check.txt"
    [ "${PIPESTATUS[0]}" -eq 0 ] || status=1
    # libatspi 把应用协议错误打成 g_warning（例如 Cache.GetItems 失败），检查脚本自身看不到，这里从输出里找
    if grep -q 'AT-SPI: Error' "$LOG/atspi-check.txt"; then
      echo "  FAIL libatspi reported protocol errors from the app:"; grep 'AT-SPI: Error' "$LOG/atspi-check.txt" | sed 's/^/    /'
      status=1
    else
      echo "  PASS libatspi reported no protocol errors from the app"
    fi
    (cd "$CHECKS" && python3 -u tray_check.py --log "$LOG/app.log" --backend "$BACKEND") 2>&1 | tee "$LOG/tray-check.txt"
    [ "${PIPESTATUS[0]}" -eq 0 ] || status=1

    # watcher 重启：托盘图标必须在新的 watcher 获得名字后重新注册（NameOwnerChanged）
    echo "== watcher restart ($BACKEND)"
    kill "$WATCHER"; wait "$WATCHER" 2>/dev/null
    before=$(wc -l <"$LOG/watcher-items.txt")
    python3 -u "$CHECKS/sni_watcher.py" --items-file "$LOG/watcher-items.txt" >>"$LOG/watcher.log" 2>&1 &
    pids+=($!)
    for _ in $(seq 50); do [ "$(wc -l <"$LOG/watcher-items.txt")" -gt "$before" ] && break; sleep 0.1; done
    if [ "$(wc -l <"$LOG/watcher-items.txt")" -gt "$before" ]; then
      echo "  PASS the tray item re-registered with a restarted watcher ($(tail -1 "$LOG/watcher-items.txt"))"
    else
      echo "  FAIL the tray item did not re-register with a restarted watcher"; status=1
    fi

    # Orca（可选，信息性）：移动焦点后检查调试日志里的语音输出。Orca 只走 AT-SPI，两个后端都能跑
    if [ "${RUN_ORCA:-1}" != "0" ] && command -v orca >/dev/null; then
      (cd "$CHECKS" && LOG="$LOG" bash orca_smoke.sh) 2>&1 | tee "$LOG/orca-check.txt"
      [ "${PIPESTATUS[0]}" -eq 0 ] || echo "  (Orca smoke is informational; not counted as failure)"
    fi
  fi

  echo "--- app.log (tail)"; tail -n 30 "$LOG/app.log"
  exit $status
fi

backends=("$@")
[ ${#backends[@]} -gt 0 ] || backends=(x11 wayland)
overall=0
for b in "${backends[@]}"; do
  echo
  echo "################ backend: $b"
  dbus-run-session -- bash "$0" __session "$b"
  rc=$?
  echo "################ backend $b exit $rc"
  [ $rc -eq 0 ] || overall=1
done
exit $overall
