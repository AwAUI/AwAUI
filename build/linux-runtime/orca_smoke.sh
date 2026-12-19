#!/usr/bin/env bash
# 可选的 Orca 冒烟（信息性）：启动真实的 Orca 屏幕阅读器（调试日志写文件，语音走 speech-dispatcher，
# 没有语音合成器时 Orca 仍会把要说的话写进调试日志），用 AT-SPI 把焦点依次移到按钮和文本框，
# 再在日志里找 Orca 生成的语音文本。由 container-run.sh 在 X11 会话里调用；需要 LOG 目录。
set -u
LOG=${LOG:?}
DEBUG=$LOG/orca-debug.txt
echo "== Orca smoke"
orca --replace --debug-file="$DEBUG" >"$LOG/orca-stdout.txt" 2>&1 &
ORCA=$!
trap 'kill $ORCA 2>/dev/null; wait $ORCA 2>/dev/null' EXIT
# Orca 向 registry 注册焦点事件监听之后才会处理焦点；更早移动焦点会被它错过（冷启动可能要十几秒）。
# 调试文件是缓冲写入的，不能拿来判断就绪，改为轮询 registry 的已注册事件（registry 以 D-Bus 形式记录事件名）
A11Y=$(gdbus call --session --dest org.a11y.Bus --object-path /org/a11y/bus --method org.a11y.Bus.GetAddress \
  | sed -n "s/^('\(.*\)',)$/\1/p")
ready=0
for _ in $(seq 150); do
  gdbus call --address "$A11Y" --dest org.a11y.atspi.Registry --object-path /org/a11y/atspi/registry \
    --method org.a11y.atspi.Registry.GetRegisteredEvents 2>/dev/null | grep -q -i 'Object:StateChanged:Focused\|object:state-changed:focused' && { ready=1; break; }
  sleep 0.2
done
[ $ready -eq 1 ] || echo "  warning: Orca did not register its focus listener within 30s"
sleep 2

python3 - <<'EOF'
import gi, time
gi.require_version("Atspi", "2.0")
from gi.repository import Atspi
from checklib import pump
Atspi.init()
t0 = time.monotonic()
desktop = Atspi.get_desktop(0)
app = None
for i in range(desktop.get_child_count()):
    a = desktop.get_child_at_index(i)
    print("  [%.2fs] desktop child %d: %r" % (time.monotonic() - t0, i, a and a.get_name()), flush=True)
    if a is not None and a.get_toolkit_name() == "AwAUI":
        app = a
def walk(n):
    yield n
    for i in range(n.get_child_count()):
        c = n.get_child_at_index(i)
        if c is not None:
            yield from walk(c)
targets = {"Press me": None, "Probe input": None}
# Orca 启动时会先朗读窗口和当前焦点；只统计第一次移动焦点之后的语音，按 Orca 调试日志的时间戳过滤
import datetime, os
with open(os.path.join(os.environ["LOG"], "orca-focus-start"), "w") as f:
    f.write(datetime.datetime.now().strftime("%H:%M:%S.%f"))
for n in walk(app):
    if n.get_name() in targets:
        targets[n.get_name()] = n
for name, node in targets.items():
    ok = Atspi.Component.grab_focus(node) if node is not None else False
    print("  [%.2fs] focus %r -> %s" % (time.monotonic() - t0, name, ok), flush=True)
    pump(2.0)
EOF
sleep 2
# Orca 的调试文件是缓冲写入的，进程退出时才完整落盘：先停掉 Orca 再读
kill $ORCA 2>/dev/null; wait $ORCA 2>/dev/null; trap - EXIT

start=$(cat "$LOG/orca-focus-start" 2>/dev/null || echo 00)
speech=$(grep -a 'SPEECH OUTPUT' "$DEBUG" 2>/dev/null | awk -v s="$start" '$1 >= s')
echo "$speech" | sed 's/^/    /'
rc=0
if echo "$speech" | grep -q "Press me"; then echo "  PASS Orca spoke the focused button"; else echo "  FAIL Orca did not speak the focused button"; rc=1; fi
if echo "$speech" | grep -q "Probe input"; then echo "  PASS Orca spoke the focused text box"; else echo "  FAIL Orca did not speak the focused text box"; rc=1; fi
# Orca 只把“父对象是 application 的对象”当顶层窗口；找不到时它会把焦点控件当活动窗口
if grep -a -q 'could not find top-level object' "$DEBUG"; then
  echo "  FAIL Orca could not find the top-level window of a focused control"; rc=1
else
  echo "  PASS Orca found the top-level window for every focused control"
fi
exit $rc
