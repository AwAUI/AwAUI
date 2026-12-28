#!/bin/sh
set -eu
cd /tmp
cycles=$1
limit=$2
test "$cycles" -ge 1 && test "$cycles" -le 1024 || exit 2
cg=/sys/fs/cgroup
# cgroup v2 stores the hard limit in whole host pages (also on 16/64 KiB hosts).
page=$(getconf PAGESIZE)
actual=$(cat "$cg/memory.max")
test "$actual" = "$((limit * 1024 / page * page))"
test "$(cat "$cg/memory.swap.max")" = 0
echo "cgroup limit=$((actual / 1024)) KiB swap=0 page=$page"

# Docker's /proc/meminfo describes the host. Replay the board's readings separately.
printf 'MemTotal: 62212 kB\nMemAvailable: 16384 kB\n' > normal
printf 'MemTotal: 62212 kB\nMemAvailable: 12288 kB\n' > boundary
printf 'MemTotal: 62212 kB\nMemAvailable: 7270 kB\n' > pressure
export AWAUI_LINUX_BACKEND=fbdev AWAUI_FRAMEBUFFER_DEVICE=/tmp/fb0
export AWAUI_TOUCH_DEVICE=/tmp/event0 AWAUI_MOUSE_DEVICE=none
export AWAUI_TOUCH_CYCLES="$cycles"
touch event0
replay() {
    : > fb0
    echo "Touch protocol: $1"
    timeout -k 2 65 qemu-arm-static -L /usr/arm-linux-gnueabihf -cpu cortex-a7 /out/simulator --simulate "$cycles"
}
unset LEGACY_TOUCH
replay Type-B
export LEGACY_TOUCH=1
replay legacy
if test -r "$cg/memory.peak"; then
    echo "cgroup peak=$(cat "$cg/memory.peak") bytes"
fi
