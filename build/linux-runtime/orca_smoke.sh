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
for _ in $(seq 100); do grep -q -i 'orca.*ready\|load_app_settings\|SPEECH OUTPUT' "$DEBUG" 2>/dev/null && break; sleep 0.2; done
sleep 3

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
for n in walk(app):
    if n.get_name() in targets:
        targets[n.get_name()] = n
for name, node in targets.items():
    ok = Atspi.Component.grab_focus(node) if node is not None else False
    print("  [%.2fs] focus %r -> %s" % (time.monotonic() - t0, name, ok), flush=True)
    pump(2.0)
EOF
sleep 2

speech=$(grep -a 'SPEECH OUTPUT' "$DEBUG" 2>/dev/null)
echo "$speech" | sed 's/^/    /'
rc=0
if echo "$speech" | grep -q "Press me"; then echo "  PASS Orca spoke the focused button"; else echo "  FAIL Orca did not speak the focused button"; rc=1; fi
if echo "$speech" | grep -q "Probe input"; then echo "  PASS Orca spoke the focused text box"; else echo "  FAIL Orca did not speak the focused text box"; rc=1; fi
exit $rc
