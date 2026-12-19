#!/usr/bin/env python3
"""从进程外用 libatspi（gi.repository.Atspi，与 Orca 相同的客户端库）检查探针应用的 AT-SPI 导出。

覆盖：应用出现在桌面上、整棵树遍历（父子一致）、按钮与文本框的角色 / 名称、Action（click）、
Component 范围、Text（GetText / CharacterCount / Caret / GetCharacterAtOffset、GetTextAtOffset /
GetStringAtOffset 的 char / word / sentence / line，偏移按 Unicode 码位，含 emoji）、
EditableText 插入 / 删除，以及 text-changed / text-caret-moved / focus 事件。
期望值直接用 Python str 下标计算（Python str 就是码位序列），与 AT-SPI 的偏移约定一致。
"""
import argparse
import time

import gi

gi.require_version("Atspi", "2.0")
from gi.repository import Atspi  # noqa: E402

from checklib import Checks, ProbeLog, pump, pump_until  # noqa: E402

INPUT_TEXT = "Grüße 👋🏽 from AwAUI"
AREA_TEXT = "Hello wörld. Ünïcode 🙂 test!\nSecond line here. End"


def safe(fn, default=None):
    try:
        return fn()
    except Exception as e:  # noqa: BLE001
        return default if default is not None else "<error %s>" % e


def find_app(timeout):
    deadline = time.monotonic() + timeout
    seen = []
    while time.monotonic() < deadline:
        desktop = Atspi.get_desktop(0)
        seen = []
        for i in range(desktop.get_child_count()):
            app = desktop.get_child_at_index(i)
            if app is None:
                continue
            toolkit = safe(app.get_toolkit_name, "")
            seen.append((safe(app.get_name, ""), toolkit))
            if toolkit == "AwAUI":
                return app, seen
        pump(0.25)
    return None, seen


def walk(node, depth=0, out=None, parent=None, index=None, max_depth=40):
    if out is None:
        out = []
    out.append((node, depth, parent, index))
    if depth >= max_depth:
        return out
    for i in range(safe(node.get_child_count, 0)):
        child = safe(lambda: node.get_child_at_index(i), None)
        if child is not None and not isinstance(child, str):
            walk(child, depth + 1, out, node, i, max_depth)
    return out


def describe(node):
    return "%s %r" % (safe(node.get_role_name, "?"), safe(node.get_name, "?"))


def find(nodes, role, name):
    for node, _, _, _ in nodes:
        if safe(node.get_role, None) == role and safe(node.get_name, "") == name:
            return node
    return None


def rng(r):
    return (r.content, r.start_offset, r.end_offset)


def text_checks(c, label, node, text):
    T = Atspi.Text
    c.check(safe(lambda: T.get_character_count(node), -1) == len(text),
            label + ": CharacterCount counts code points", safe(lambda: T.get_character_count(node)))
    c.check(safe(lambda: T.get_text(node, 0, -1)) == text, label + ": GetText(0, -1) returns the whole text",
            repr(safe(lambda: T.get_text(node, 0, -1))))
    caret = safe(lambda: T.get_caret_offset(node), -2)
    c.check(0 <= caret <= len(text), label + ": CaretOffset is inside the text", caret)


def expect_range(c, description, actual, text, start, end):
    expected = (text[start:end], start, end)
    c.check(actual == expected, description, "got %r, want %r" % (actual, expected))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--log", required=True)
    parser.add_argument("--backend", default="?")
    args = parser.parse_args()
    log = ProbeLog(args.log)
    c = Checks("AT-SPI (%s)" % args.backend)
    Atspi.init()

    # ---------------------------------------------------------------- 桌面与树
    app, seen = find_app(15)
    if not c.check(app is not None, "the AwAUI application is a child of the AT-SPI desktop", seen):
        c.finish()
    # 层次：桌面 → application（应用名）→ frame（窗口标题，活动时带 ACTIVE）→ 内容。Orca 以“父对象是 application”识别顶层窗口
    c.check(safe(app.get_role) == Atspi.Role.APPLICATION, "the desktop child has the application role", safe(app.get_role_name))
    c.check(safe(app.get_name, "") == "AwAUI.Linux.Runtime.Smoke", "the application is named after the executable", safe(app.get_name))
    frame = safe(lambda: app.get_child_at_index(0), None)
    c.check(safe(app.get_child_count, 0) == 1 and frame is not None and safe(frame.get_role) == Atspi.Role.FRAME,
            "the application's only child is the window frame", frame is not None and describe(frame))
    if frame is not None and not isinstance(frame, str):
        c.check(safe(frame.get_name, "") == "AwAUI runtime probe", "the window frame is named by the window title", safe(frame.get_name))
        c.check(safe(lambda: frame.get_parent().get_role()) == Atspi.Role.APPLICATION, "the frame's parent is the application")
        fstates = safe(lambda: frame.get_state_set().get_states(), [])
        c.check(Atspi.StateType.ACTIVE in fstates, "the frame of the focused window is ACTIVE",
                [s.value_nick for s in fstates] if isinstance(fstates, list) else fstates)
    print("  app: name=%r toolkit=%r version=%r pid=%r" % (safe(app.get_name), safe(app.get_toolkit_name),
          safe(app.get_toolkit_version), safe(app.get_process_id)), flush=True)

    nodes = walk(app)
    for node, depth, _, _ in nodes:
        print("    " + "  " * depth + describe(node), flush=True)
    c.check(len(nodes) >= 5, "the tree walk reaches the window content", "%d nodes" % len(nodes))

    consistent = 0
    bad = []
    for node, _, parent, index in nodes:
        if parent is None:
            continue
        p = safe(node.get_parent, None)
        i = safe(node.get_index_in_parent, -2)
        if p is not None and not isinstance(p, str) and p.path == parent.path and i == index:
            consistent += 1
        else:
            bad.append((describe(node), i, index))
    c.check(not bad, "every child reports its parent and index in parent", bad[:5] or "%d children" % consistent)

    button = find(nodes, Atspi.Role.PUSH_BUTTON, "Press me")
    entry = find(nodes, Atspi.Role.TEXT, "Probe input") or find(nodes, Atspi.Role.ENTRY, "Probe input")
    area = find(nodes, Atspi.Role.TEXT, "Probe area") or find(nodes, Atspi.Role.ENTRY, "Probe area")
    c.check(button is not None, "a push button named 'Press me' is exposed")
    c.check(entry is not None, "a text box named 'Probe input' is exposed")
    c.check(area is not None, "a multi-line text box named 'Probe area' is exposed")
    if button is None or entry is None or area is None:
        c.finish()

    ifaces = safe(button.get_interfaces, [])
    c.check("Action" in ifaces and "Component" in ifaces, "the button implements Action and Component", ifaces)
    eifaces = safe(entry.get_interfaces, [])
    c.check("Text" in eifaces and "EditableText" in eifaces, "the text box implements Text and EditableText", eifaces)
    states = safe(lambda: button.get_state_set().get_states(), [])
    c.check(Atspi.StateType.FOCUSABLE in states and Atspi.StateType.ENABLED in states,
            "the button is enabled and focusable", [s.value_nick for s in states] if isinstance(states, list) else states)
    ext = safe(lambda: Atspi.Component.get_extents(button, Atspi.CoordType.WINDOW), None)
    c.check(ext is not None and not isinstance(ext, str) and ext.width > 0 and ext.height > 0,
            "the button has non-empty window extents", ext and (ext.x, ext.y, ext.width, ext.height))

    # ---------------------------------------------------------------- 事件监听（在动作之前注册）
    events = []

    def on_event(event):
        try:
            data = event.any_data
        except Exception:  # noqa: BLE001
            data = None
        src = event.source
        events.append((event.type, src.path if src else None, event.detail1, event.detail2, data))

    listener = Atspi.EventListener.new(on_event)
    for kind in ("object:text-changed", "object:text-caret-moved", "object:state-changed:focused", "focus:",
                 "object:property-change:accessible-name", "object:children-changed"):
        listener.register(kind)
    pump(0.5)

    # ---------------------------------------------------------------- Action
    n = safe(lambda: Atspi.Action.get_n_actions(button), 0)
    names = [safe(lambda i=i: Atspi.Action.get_action_name(button, i), "") for i in range(n)]
    c.check("click" in names, "the button exposes the 'click' action", names)
    if "click" in names:
        log.mark()
        ok = safe(lambda: Atspi.Action.do_action(button, names.index("click")), False)
        c.check(ok is True, "DoAction(click) returns true", ok)
        c.check(log.wait_for("PROBE button-clicked 1"), "DoAction(click) invokes the button's OnClick")
        found = pump_until(lambda: find(walk(app), Atspi.Role.STATIC, "Clicks: 1") is not None
                           or any(safe(lambda: n_.get_name(), "") == "Clicks: 1" for n_, *_ in walk(app)), 3)
        c.check(found, "the re-rendered status text 'Clicks: 1' appears in the tree")

    # ---------------------------------------------------------------- Text：单行（emoji + 修饰符）
    T = Atspi.Text
    text_checks(c, "input", entry, INPUT_TEXT)
    wave = INPUT_TEXT.index("👋")
    c.check(safe(lambda: T.get_text(entry, wave, wave + 2)) == "👋🏽", "input: GetText slices by code point around an emoji",
            repr(safe(lambda: T.get_text(entry, wave, wave + 2))))
    c.check(safe(lambda: T.get_character_at_offset(entry, wave)) == ord("👋"),
            "input: GetCharacterAtOffset returns the whole non-BMP code point", safe(lambda: T.get_character_at_offset(entry, wave)))
    after = INPUT_TEXT.index("from")
    c.check(safe(lambda: T.get_character_at_offset(entry, after)) == ord("f"),
            "input: offsets after an emoji stay in code points", safe(lambda: T.get_character_at_offset(entry, after)))
    expect_range(c, "input: GetStringAtOffset(CHAR) returns the emoji + skin tone cluster",
                 safe(lambda: rng(T.get_string_at_offset(entry, wave, Atspi.TextGranularity.CHAR))), INPUT_TEXT, wave, wave + 2)
    expect_range(c, "input: GetStringAtOffset(WORD) inside 'Grüße'",
                 safe(lambda: rng(T.get_string_at_offset(entry, 1, Atspi.TextGranularity.WORD))), INPUT_TEXT, 0, 5)
    expect_range(c, "input: GetStringAtOffset(WORD) after the emoji",
                 safe(lambda: rng(T.get_string_at_offset(entry, after + 1, Atspi.TextGranularity.WORD))), INPUT_TEXT, after, after + 4)
    expect_range(c, "input: GetTextAtOffset(WORD_START) spans to the next word start",
                 safe(lambda: rng(T.get_text_at_offset(entry, 1, Atspi.TextBoundaryType.WORD_START))), INPUT_TEXT, 0, after)
    expect_range(c, "input: GetTextAtOffset(CHAR) at the emoji",
                 safe(lambda: rng(T.get_text_at_offset(entry, wave, Atspi.TextBoundaryType.CHAR))), INPUT_TEXT, wave, wave + 2)
    expect_range(c, "input: GetStringAtOffset(LINE) is the whole single line",
                 safe(lambda: rng(T.get_string_at_offset(entry, 3, Atspi.TextGranularity.LINE))), INPUT_TEXT, 0, len(INPUT_TEXT))

    # ---------------------------------------------------------------- Text：多行
    text_checks(c, "area", area, AREA_TEXT)
    nl = AREA_TEXT.index("\n")
    smile = AREA_TEXT.index("🙂")
    uni = AREA_TEXT.index("Ünïcode")
    world = AREA_TEXT.index("wörld")
    expect_range(c, "area: GetStringAtOffset(CHAR) at the emoji",
                 safe(lambda: rng(T.get_string_at_offset(area, smile, Atspi.TextGranularity.CHAR))), AREA_TEXT, smile, smile + 1)
    c.check(safe(lambda: T.get_character_at_offset(area, smile)) == ord("🙂"), "area: GetCharacterAtOffset at the emoji")
    expect_range(c, "area: GetStringAtOffset(WORD) inside 'wörld'",
                 safe(lambda: rng(T.get_string_at_offset(area, world + 2, Atspi.TextGranularity.WORD))), AREA_TEXT, world, world + 5)
    expect_range(c, "area: GetStringAtOffset(SENTENCE) first sentence",
                 safe(lambda: rng(T.get_string_at_offset(area, 2, Atspi.TextGranularity.SENTENCE))), AREA_TEXT, 0, world + 6)
    expect_range(c, "area: GetStringAtOffset(SENTENCE) sentence with emoji",
                 safe(lambda: rng(T.get_string_at_offset(area, uni + 1, Atspi.TextGranularity.SENTENCE))), AREA_TEXT, uni, nl)
    expect_range(c, "area: GetTextAtOffset(SENTENCE_START) includes trailing space",
                 safe(lambda: rng(T.get_text_at_offset(area, 2, Atspi.TextBoundaryType.SENTENCE_START))), AREA_TEXT, 0, uni)
    expect_range(c, "area: GetStringAtOffset(LINE) second line",
                 safe(lambda: rng(T.get_string_at_offset(area, nl + 3, Atspi.TextGranularity.LINE))), AREA_TEXT, nl + 1, len(AREA_TEXT))
    expect_range(c, "area: GetStringAtOffset(LINE) first line (no newline)",
                 safe(lambda: rng(T.get_string_at_offset(area, 3, Atspi.TextGranularity.LINE))), AREA_TEXT, 0, nl)
    expect_range(c, "area: GetTextAtOffset(LINE_START) first line includes the newline",
                 safe(lambda: rng(T.get_text_at_offset(area, 3, Atspi.TextBoundaryType.LINE_START))), AREA_TEXT, 0, nl + 1)
    expect_range(c, "area: GetTextAfterOffset(LINE_START) is the second line",
                 safe(lambda: rng(T.get_text_after_offset(area, 3, Atspi.TextBoundaryType.LINE_START))), AREA_TEXT, nl + 1, len(AREA_TEXT))
    expect_range(c, "area: GetTextBeforeOffset(LINE_START) from the second line is the first line",
                 safe(lambda: rng(T.get_text_before_offset(area, nl + 3, Atspi.TextBoundaryType.LINE_START))), AREA_TEXT, 0, nl + 1)

    # ---------------------------------------------------------------- 焦点
    del events[:]
    focused = safe(lambda: Atspi.Component.grab_focus(entry), False)
    c.check(focused is True, "Component.GrabFocus on the text box returns true", focused)
    got_focus = pump_until(lambda: any(e[0].startswith("object:state-changed:focused") and e[1] == entry.path and e[2] == 1
                                       for e in events), 3)
    c.check(got_focus, "focusing the text box emits object:state-changed:focused",
            [e[:3] for e in events][:6])
    c.check(Atspi.StateType.FOCUSED in safe(lambda: entry.get_state_set().get_states(), []),
            "the text box reports the FOCUSED state")

    # ---------------------------------------------------------------- EditableText + 事件
    E = Atspi.EditableText
    pos = wave + 2  # 紧跟 emoji + 修饰符之后（码位）
    expected = INPUT_TEXT[:pos] + "✓" + INPUT_TEXT[pos:]
    del events[:]
    log.mark()
    ok = safe(lambda: E.insert_text(entry, pos, "✓", 1), False)
    c.check(ok is True, "EditableText.InsertText after the emoji returns true", ok)
    c.check(log.wait_for("PROBE input-changed " + expected), "InsertText reaches the app's OnInput with the code-point position")
    c.check(pump_until(lambda: safe(lambda: T.get_text(entry, 0, -1)) == expected, 3),
            "GetText reflects the insertion", repr(safe(lambda: T.get_text(entry, 0, -1))))
    ins = lambda: [e for e in events if e[0] == "object:text-changed:insert" and e[1] == entry.path]  # noqa: E731
    pump_until(lambda: ins(), 3)
    c.check(any(e[2] == pos and e[3] == 1 and e[4] == "✓" for e in ins()),
            "text-changed:insert reports offset/length in code points and the inserted text",
            [e[:5] for e in events if "text" in e[0]][:6])
    caret_events = [e for e in events if e[0] == "object:text-caret-moved" and e[1] == entry.path]
    pump_until(lambda: [e for e in events if e[0] == "object:text-caret-moved"], 1.5)
    caret_events = [e for e in events if e[0] == "object:text-caret-moved" and e[1] == entry.path]
    caret_now = safe(lambda: T.get_caret_offset(entry), -1)
    c.check(not caret_events or caret_events[-1][2] == caret_now,
            "text-caret-moved (when sent) matches CaretOffset", "events=%s caret=%s" % ([e[2] for e in caret_events], caret_now))
    print("  info: caret events after insert: %s, caret now %s" % ([e[2] for e in caret_events], caret_now), flush=True)

    del events[:]
    log.mark()
    ok = safe(lambda: E.delete_text(entry, pos, pos + 1), False)
    c.check(ok is True, "EditableText.DeleteText returns true", ok)
    c.check(pump_until(lambda: safe(lambda: T.get_text(entry, 0, -1)) == INPUT_TEXT, 3),
            "GetText reflects the deletion", repr(safe(lambda: T.get_text(entry, 0, -1))))
    dels = lambda: [e for e in events if e[0] == "object:text-changed:delete" and e[1] == entry.path]  # noqa: E731
    pump_until(lambda: dels(), 3)
    c.check(any(e[2] == pos and e[3] == 1 and e[4] == "✓" for e in dels()),
            "text-changed:delete reports offset/length in code points and the removed text",
            [e[:5] for e in events if "text" in e[0]][:6])

    # 设置整段内容并检查光标事件（受控输入框在程序设置值后把光标放到末尾时会发 text-caret-moved）
    del events[:]
    new_text = "Neu 🚀 text"
    ok = safe(lambda: E.set_text_contents(entry, new_text), False)
    c.check(ok is True, "EditableText.SetTextContents returns true", ok)
    c.check(pump_until(lambda: safe(lambda: T.get_text(entry, 0, -1)) == new_text, 3), "GetText reflects SetTextContents")
    pump(0.5)
    caret_events = [e for e in events if e[0] == "object:text-caret-moved" and e[1] == entry.path]
    caret_now = safe(lambda: T.get_caret_offset(entry), -1)
    c.check(0 <= caret_now <= len(new_text), "CaretOffset stays within the new text (code points)", caret_now)
    print("  info: caret events after SetTextContents: %s, caret now %s" % ([e[2] for e in caret_events], caret_now), flush=True)
    c.check(all(0 <= e[2] <= len(new_text) for e in caret_events), "text-caret-moved offsets are code points within the text",
            [e[2] for e in caret_events])

    listener.deregister("object:text-changed")
    c.finish()


if __name__ == "__main__":
    main()
