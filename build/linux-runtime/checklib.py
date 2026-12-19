"""检查脚本共用的小工具：PASS / FAIL 计数、等待探针日志里的 PROBE 行、驱动 GLib 主循环。"""
import os
import sys
import time

from gi.repository import GLib


class Checks:
    def __init__(self, title):
        self.title = title
        self.passed = 0
        self.failures = []
        print("== " + title, flush=True)

    def check(self, condition, description, detail=None):
        suffix = "" if detail is None else "  (" + str(detail) + ")"
        if condition:
            self.passed += 1
            print("  PASS " + description + suffix, flush=True)
        else:
            self.failures.append(description + suffix)
            print("  FAIL " + description + suffix, flush=True)
        return bool(condition)

    def finish(self):
        print("== %s: %d passed, %d failed" % (self.title, self.passed, len(self.failures)), flush=True)
        for f in self.failures:
            print("   - " + f, flush=True)
        sys.exit(0 if not self.failures else 1)


class ProbeLog:
    """探针应用的标准输出文件；只看本对象创建之后新增的内容时用 mark()。"""

    def __init__(self, path):
        self.path = path
        self.offset = 0

    def text(self):
        try:
            with open(self.path, encoding="utf-8", errors="replace") as f:
                return f.read()
        except OSError:
            return ""

    def mark(self):
        self.offset = len(self.text())

    def wait_for(self, needle, timeout=5.0, since_mark=True):
        deadline = time.monotonic() + timeout
        while True:
            body = self.text()
            if since_mark:
                body = body[self.offset:]
            if needle in body:
                return True
            if time.monotonic() >= deadline:
                return False
            pump(0.05)


def pump(seconds):
    """处理 GLib 默认上下文的事件（D-Bus 信号、Atspi 事件）至少 seconds 秒。"""
    ctx = GLib.MainContext.default()
    deadline = time.monotonic() + seconds
    while True:
        while ctx.pending():
            ctx.iteration(False)
        if time.monotonic() >= deadline:
            return
        time.sleep(0.01)


def pump_until(predicate, timeout):
    deadline = time.monotonic() + timeout
    while not predicate():
        if time.monotonic() >= deadline:
            return False
        pump(0.05)
    return True


def env_flag(name):
    return os.environ.get(name, "") not in ("", "0", "false", "no")
